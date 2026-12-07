import Foundation
import AppKit
import CryptoKit

/// Обновление через GitHub Releases: проверяет последнюю стабильную версию,
/// скачивает архив, сверяет SHA-256, заменяет приложение и перезапускает его.
final class Updater: ObservableObject {
    static let shared = Updater()
    static let repo = "sunrise0dev/zamri"

    struct Available {
        let version: String
        let zipURL: URL
        let shaURL: URL
        let pageURL: URL
    }

    @Published var available: Available?
    @Published var checking = false
    @Published var installing = false
    @Published var lastError: String?
    @Published var upToDateShown = false

    var currentVersion: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0"
    }

    private var timer: Timer?

    private init() {
        let t = Timer(timeInterval: 6 * 3600, repeats: true) { [weak self] _ in self?.check() }
        RunLoop.main.add(t, forMode: .common)
        timer = t
        DispatchQueue.main.asyncAfter(deadline: .now() + 10) { [weak self] in self?.check() }
    }

    // MARK: - Проверка

    private struct Release: Decodable {
        struct Asset: Decodable {
            let name: String
            let browser_download_url: String
        }
        let tag_name: String
        let html_url: String
        let prerelease: Bool
        let draft: Bool
        let assets: [Asset]
    }

    func check(userInitiated: Bool = false) {
        if checking || installing { return }
        checking = true
        lastError = nil
        var request = URLRequest(url: URL(string: "https://api.github.com/repos/\(Updater.repo)/releases/latest")!)
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        request.setValue("Zamri/\(currentVersion)", forHTTPHeaderField: "User-Agent")
        request.timeoutInterval = 15
        URLSession(configuration: .ephemeral).dataTask(with: request) { data, _, _ in
            let release = data.flatMap { try? JSONDecoder().decode(Release.self, from: $0) }
            DispatchQueue.main.async {
                self.checking = false
                guard let r = release, !r.prerelease, !r.draft else {
                    if userInitiated { self.lastError = "Не удалось проверить обновления" }
                    return
                }
                let version = r.tag_name.hasPrefix("v") ? String(r.tag_name.dropFirst()) : r.tag_name
                guard Updater.isNewer(version, than: self.currentVersion),
                      let zip = r.assets.first(where: { $0.name == "Zamri-macos.zip" }),
                      let sha = r.assets.first(where: { $0.name == "Zamri-macos.sha256.txt" }),
                      let zipURL = URL(string: zip.browser_download_url),
                      let shaURL = URL(string: sha.browser_download_url),
                      let page = URL(string: r.html_url)
                else {
                    self.available = nil
                    if userInitiated { self.upToDateShown = true }
                    return
                }
                self.available = Available(version: version, zipURL: zipURL, shaURL: shaURL, pageURL: page)
            }
        }.resume()
    }

    /// Сравнение версий вида 1.2.3 (суффиксы вроде -beta не считаются новее стабильной)
    static func isNewer(_ a: String, than b: String) -> Bool {
        func parts(_ v: String) -> [Int] {
            let core = v.split(separator: "-").first.map(String.init) ?? v
            return core.split(separator: ".").map { Int($0) ?? 0 }
        }
        let x = parts(a), y = parts(b)
        for i in 0..<max(x.count, y.count) {
            let l = i < x.count ? x[i] : 0
            let r = i < y.count ? y[i] : 0
            if l != r { return l > r }
        }
        return false
    }

    // MARK: - Установка

    func install() {
        guard let update = available, !installing else { return }
        installing = true
        lastError = nil

        DispatchQueue.global(qos: .userInitiated).async {
            do {
                let tmp = FileManager.default.temporaryDirectory.appendingPathComponent("zamri-update-\(UUID().uuidString)")
                try FileManager.default.createDirectory(at: tmp, withIntermediateDirectories: true)

                let zipData = try Data(contentsOf: update.zipURL)
                let shaText = try String(contentsOf: update.shaURL, encoding: .utf8)

                // Контрольная сумма — первое слово в файле .sha256.txt
                let expected = shaText.split(whereSeparator: { $0 == " " || $0 == "\n" }).first.map(String.init)?.lowercased() ?? ""
                let actual = SHA256.hash(data: zipData).map { String(format: "%02x", $0) }.joined()
                guard !expected.isEmpty, expected == actual else {
                    throw UpdateError.message("Архив обновления не прошёл проверку контрольной суммы")
                }

                let zipPath = tmp.appendingPathComponent("Zamri-macos.zip")
                try zipData.write(to: zipPath)
                let unzip = Process()
                unzip.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
                unzip.arguments = ["-x", "-k", zipPath.path, tmp.path]
                try unzip.run()
                unzip.waitUntilExit()

                let newApp = tmp.appendingPathComponent("Zamri.app")
                guard unzip.terminationStatus == 0,
                      FileManager.default.fileExists(atPath: newApp.appendingPathComponent("Contents/MacOS/Zamri").path)
                else {
                    throw UpdateError.message("Не удалось распаковать обновление")
                }

                try self.launchReplacer(newApp: newApp.path, tmp: tmp.path)
                DispatchQueue.main.async { NSApp.terminate(nil) }
            } catch {
                DispatchQueue.main.async {
                    self.installing = false
                    if case UpdateError.message(let text) = error {
                        self.lastError = text
                    } else {
                        self.lastError = "Не удалось скачать обновление"
                    }
                }
            }
        }
    }

    /// Скрипт ждёт закрытия Zamri, подменяет приложение (с откатом при ошибке) и запускает новую версию.
    private func launchReplacer(newApp: String, tmp: String) throws {
        let dest = Bundle.main.bundlePath
        let script = """
        #!/bin/bash
        PID=\(ProcessInfo.processInfo.processIdentifier)
        DEST=\(shellQuote(dest))
        NEW=\(shellQuote(newApp))
        TMP=\(shellQuote(tmp))
        for i in $(seq 1 100); do kill -0 "$PID" 2>/dev/null || break; sleep 0.2; done
        rm -rf "$DEST.old"
        if mv "$DEST" "$DEST.old"; then
          if mv "$NEW" "$DEST"; then
            rm -rf "$DEST.old"
          else
            mv "$DEST.old" "$DEST"
          fi
        fi
        open "$DEST"
        rm -rf "$TMP"
        """
        let scriptPath = (tmp as NSString).appendingPathComponent("replace.sh")
        try script.write(toFile: scriptPath, atomically: true, encoding: .utf8)
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/bash")
        p.arguments = [scriptPath]
        p.standardOutput = FileHandle.nullDevice
        p.standardError = FileHandle.nullDevice
        try p.run()
    }

    private func shellQuote(_ s: String) -> String {
        "'" + s.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }

    private enum UpdateError: Error { case message(String) }
}
