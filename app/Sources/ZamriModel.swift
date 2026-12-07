import Foundation
import AppKit
import ServiceManagement

struct IPInfo: Decodable {
    let ip: String
    let city: String?
    let country: String?
    let org: String?

    var flag: String {
        guard let code = country?.uppercased(), code.count == 2 else { return "🌐" }
        var result = ""
        for scalar in code.unicodeScalars {
            if let flagScalar = UnicodeScalar(127397 + scalar.value) {
                result.unicodeScalars.append(flagScalar)
            }
        }
        return result
    }

    var place: String {
        let countryName = country.flatMap { Locale(identifier: "ru_RU").localizedString(forRegionCode: $0) }
        return [city, countryName].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: ", ")
    }
}

struct InstalledApp: Identifiable, Hashable {
    let path: String
    var id: String { path }
    var name: String { (path as NSString).lastPathComponent.replacingOccurrences(of: ".app", with: "") }
}

/// Состояние приложения. Сама защита работает в фоновом агенте (zamri-agent.sh);
/// здесь мы читаем его состояние и меняем настройки.
final class ZamriModel: ObservableObject {
    static let shared = ZamriModel()

    @Published var vpnUp = false
    @Published var vpnIface = ""
    @Published var frozen = false
    @Published var enabled = false
    @Published var agentAlive = true
    @Published var apps: [String] = []

    @Published var ipInfo: IPInfo?
    @Published var ipLoading = false
    @Published var ipError: String?

    @Published var leakReport: String?
    @Published var leakRunning = false

    let label = "app.zamri.agent"
    private let fm = FileManager.default
    private var timer: Timer?
    private var lastAgentFix = Date.distantPast

    var dir: URL { fm.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/Zamri") }
    var appsURL: URL { dir.appendingPathComponent("apps.txt") }
    var enabledURL: URL { dir.appendingPathComponent("enabled") }
    var stateURL: URL { dir.appendingPathComponent("state") }
    var sitesURL: URL { dir.appendingPathComponent("sites.txt") }
    var welcomedURL: URL { dir.appendingPathComponent("welcomed") }
    var plistURL: URL { fm.homeDirectoryForCurrentUser.appendingPathComponent("Library/LaunchAgents/\(label).plist") }
    var resources: String { Bundle.main.resourcePath ?? "" }

    var isFirstRun: Bool { !fm.fileExists(atPath: welcomedURL.path) }

    private init() {
        try? fm.createDirectory(at: dir, withIntermediateDirectories: true)
        if !fm.fileExists(atPath: sitesURL.path) {
            try? fm.copyItem(atPath: resources + "/sites-default.txt", toPath: sitesURL.path)
        }
        loadApps()
        refreshState()
        let t = Timer(timeInterval: 1, repeats: true) { [weak self] _ in self?.refreshState() }
        RunLoop.main.add(t, forMode: .common)
        timer = t
    }

    // MARK: - Статус для значка в строке меню

    var statusSymbol: String {
        if !agentAlive { return "exclamationmark.triangle" }
        if !enabled { return "pause.circle" }
        if frozen { return "snowflake" }
        if apps.isEmpty { return "shield" }
        return vpnUp ? "lock.shield" : "exclamationmark.shield"
    }

    // MARK: - Состояние агента

    func refreshState() {
        let text = (try? String(contentsOf: stateURL, encoding: .utf8)) ?? ""
        var values: [String: String] = [:]
        for line in text.split(separator: "\n") {
            let parts = line.split(separator: "=", maxSplits: 1)
            if parts.count == 2 { values[String(parts[0])] = String(parts[1]) }
        }

        let newUp = values["vpn"] == "up"
        if newUp != vpnUp {
            vpnUp = newUp
            refreshIP()   // при смене VPN меняется и внешний IP
        }
        let iface = values["ifc"] ?? ""
        if iface != vpnIface { vpnIface = iface }
        let isFrozen = values["frozen"] == "1"
        if isFrozen != frozen { frozen = isFrozen }
        let isEnabled = fm.fileExists(atPath: enabledURL.path)
        if isEnabled != enabled { enabled = isEnabled }

        let updated = Double(values["updated"] ?? "") ?? 0
        let alive = Date().timeIntervalSince1970 - updated < 10
        if alive != agentAlive { agentAlive = alive }
        if !alive && Date().timeIntervalSince(lastAgentFix) > 30 {
            lastAgentFix = Date()
            ensureAgent()
        }
    }

    func setEnabled(_ on: Bool) {
        if on {
            fm.createFile(atPath: enabledURL.path, contents: nil)
        } else {
            try? fm.removeItem(at: enabledURL)
        }
        enabled = on
    }

    // MARK: - Приложения под защитой

    func loadApps() {
        let text = (try? String(contentsOf: appsURL, encoding: .utf8)) ?? ""
        apps = text.split(separator: "\n").map(String.init).filter { !$0.isEmpty && !$0.hasPrefix("#") }
    }

    func saveApps(_ paths: [String]) {
        let sorted = paths.sorted { ($0 as NSString).lastPathComponent.localizedCaseInsensitiveCompare(($1 as NSString).lastPathComponent) == .orderedAscending }
        try? (sorted.joined(separator: "\n") + "\n").write(to: appsURL, atomically: true, encoding: .utf8)
        apps = sorted
    }

    static func installedApps() -> [InstalledApp] {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        let folders = ["/Applications", "/Applications/Utilities", "/System/Applications", "/System/Applications/Utilities", home + "/Applications"]
        var seen = Set<String>()
        var result: [InstalledApp] = []
        for folder in folders {
            let items = (try? FileManager.default.contentsOfDirectory(atPath: folder)) ?? []
            for item in items where item.hasSuffix(".app") && item != "Zamri.app" {
                let app = InstalledApp(path: folder + "/" + item)
                if seen.insert(app.name.lowercased()).inserted { result.append(app) }
            }
        }
        return result.sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }

    // MARK: - Внешний IP

    func refreshIP() {
        if ipLoading { return }
        ipLoading = true
        ipError = nil
        var request = URLRequest(url: URL(string: "https://ipinfo.io/json")!)
        request.timeoutInterval = 6
        let session = URLSession(configuration: .ephemeral)
        session.dataTask(with: request) { data, _, _ in
            let info = data.flatMap { try? JSONDecoder().decode(IPInfo.self, from: $0) }
            DispatchQueue.main.async {
                self.ipLoading = false
                if let info = info {
                    self.ipInfo = info
                } else {
                    self.ipInfo = nil
                    self.ipError = "Нет соединения с интернетом"
                }
            }
        }.resume()
    }

    // MARK: - Проверка утечек

    func runLeakCheck() {
        if leakRunning { return }
        leakRunning = true
        leakReport = nil
        let script = resources + "/leakcheck.sh"
        DispatchQueue.global(qos: .userInitiated).async {
            let process = Process()
            process.executableURL = URL(fileURLWithPath: "/bin/bash")
            process.arguments = [script]
            let pipe = Pipe()
            process.standardOutput = pipe
            process.standardError = FileHandle.nullDevice
            var output = "Не удалось запустить проверку."
            do {
                try process.run()
                let data = pipe.fileHandleForReading.readDataToEndOfFile()
                process.waitUntilExit()
                output = String(data: data, encoding: .utf8) ?? output
            } catch {}
            DispatchQueue.main.async {
                self.leakReport = output
                self.leakRunning = false
            }
        }
    }

    func openSites() {
        run("/usr/bin/open", ["-e", sitesURL.path])
    }

    // MARK: - Окна

    func openAppsWindow(welcome: Bool) {
        WindowManager.show("apps", title: welcome ? "Добро пожаловать в Zamri" : "Приложения под защитой") {
            AppsView(welcome: welcome)
        }
    }

    func openLeakWindow() {
        WindowManager.show("leak", title: "Проверка IP и DNS") {
            LeakView()
        }
        runLeakCheck()
    }

    func markWelcomed() {
        fm.createFile(atPath: welcomedURL.path, contents: nil)
    }

    // MARK: - Фоновый агент и автозапуск

    func ensureAgent() {
        let agent = resources + "/zamri-agent.sh"
        let uid = getuid()
        let existing = (try? String(contentsOf: plistURL, encoding: .utf8)) ?? ""
        if !existing.contains("<string>\(xmlEscape(agent))</string>") {
            try? fm.createDirectory(at: plistURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            let plist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key><string>\(label)</string>
              <key>ProgramArguments</key>
              <array>
                <string>/bin/bash</string>
                <string>\(xmlEscape(agent))</string>
              </array>
              <key>RunAtLoad</key><true/>
              <key>KeepAlive</key><true/>
              <key>ProcessType</key><string>Interactive</string>
              <key>StandardErrorPath</key><string>\(xmlEscape(dir.path))/agent.log</string>
            </dict>
            </plist>
            """
            try? plist.write(to: plistURL, atomically: true, encoding: .utf8)
            run("/bin/launchctl", ["bootout", "gui/\(uid)/\(label)"])
            run("/bin/launchctl", ["bootstrap", "gui/\(uid)", plistURL.path])
        } else if run("/bin/launchctl", ["print", "gui/\(uid)/\(label)"]) != 0 {
            run("/bin/launchctl", ["bootstrap", "gui/\(uid)", plistURL.path])
        } else if !agentAlive {
            run("/bin/launchctl", ["kickstart", "-k", "gui/\(uid)/\(label)"])
        }
    }

    /// После обновления приложения перезапускаем фоновый агент, чтобы он взял новую версию скрипта.
    func restartAgentIfUpdated() {
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
        let versionURL = dir.appendingPathComponent("app-version")
        let previous = (try? String(contentsOf: versionURL, encoding: .utf8)) ?? ""
        if previous != version {
            if !previous.isEmpty {
                run("/bin/launchctl", ["kickstart", "-k", "gui/\(getuid())/\(label)"])
            }
            try? version.write(to: versionURL, atomically: true, encoding: .utf8)
        }
    }

    func registerLoginItem() {
        try? SMAppService.mainApp.register()
    }

    // MARK: - Удаление

    func confirmUninstall() {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "Удалить Zamri?"
        alert.informativeText = "Приложения будут разморожены, фоновая защита и настройки удалены, а Zamri переместится в Корзину."
        alert.alertStyle = .warning
        alert.addButton(withTitle: "Удалить")
        alert.addButton(withTitle: "Отмена")
        guard alert.runModal() == .alertFirstButtonReturn else { return }

        try? fm.removeItem(at: enabledURL)
        run("/bin/launchctl", ["bootout", "gui/\(getuid())/\(label)"])   // агент сам разморозит приложения
        Thread.sleep(forTimeInterval: 1)
        try? fm.removeItem(at: plistURL)
        try? fm.removeItem(at: dir)
        try? SMAppService.mainApp.unregister()
        NSWorkspace.shared.recycle([Bundle.main.bundleURL]) { _, _ in
            DispatchQueue.main.async { NSApp.terminate(nil) }
        }
    }

    // MARK: - Вспомогательное

    @discardableResult
    func run(_ path: String, _ args: [String]) -> Int32 {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: path)
        process.arguments = args
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        do {
            try process.run()
            process.waitUntilExit()
            return process.terminationStatus
        } catch {
            return -1
        }
    }

    private func xmlEscape(_ s: String) -> String {
        s.replacingOccurrences(of: "&", with: "&amp;")
         .replacingOccurrences(of: "<", with: "&lt;")
         .replacingOccurrences(of: ">", with: "&gt;")
    }
}
