import SwiftUI
import AppKit

// MARK: - Общий стиль карточек

struct Card: ViewModifier {
    func body(content: Content) -> some View {
        content
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(
                RoundedRectangle(cornerRadius: 12, style: .continuous)
                    .fill(Color.primary.opacity(0.06))
            )
    }
}

extension View {
    func card() -> some View { modifier(Card()) }
}

// MARK: - Панель в строке меню

struct MenuView: View {
    @EnvironmentObject var model: ZamriModel
    @EnvironmentObject var updater: Updater

    private struct Status {
        let icon: String
        let color: Color
        let title: String
        let subtitle: String
    }

    private var status: Status {
        if !model.agentAlive {
            return Status(icon: "exclamationmark.triangle.fill", color: .red,
                          title: "Фоновая защита не работает", subtitle: "Перезапускаю…")
        }
        if !model.enabled {
            return Status(icon: "pause.circle.fill", color: .gray,
                          title: "Защита на паузе", subtitle: "Приложения работают и без VPN")
        }
        if model.apps.isEmpty {
            return Status(icon: "shield", color: .orange,
                          title: "Приложения не выбраны", subtitle: "Нажмите «Изменить» ниже")
        }
        if model.frozen {
            return Status(icon: "snowflake", color: .blue,
                          title: "Приложения заморожены", subtitle: "VPN пропал — ждём, когда вернётся")
        }
        if model.vpnUp {
            return Status(icon: "checkmark.shield.fill", color: .green,
                          title: "Всё под защитой", subtitle: "VPN подключён · \(model.vpnIface)")
        }
        return Status(icon: "exclamationmark.shield.fill", color: .orange,
                      title: "VPN не подключён", subtitle: "Приложения встанут на паузу")
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            header
            if updater.available != nil || updater.lastError != nil || updater.upToDateShown {
                updateCard
            }
            statusCard
            ipCard
            protectionCard
            footer
        }
        .padding(16)
        .frame(width: 330)
        .onAppear { model.refreshIP() }
    }

    private var header: some View {
        HStack(spacing: 10) {
            Image(nsImage: NSApp.applicationIconImage)
                .resizable()
                .frame(width: 28, height: 28)
            Text("Zamri")
                .font(.system(size: 17, weight: .semibold))
            Spacer()
        }
    }

    private var updateCard: some View {
        HStack(spacing: 10) {
            if let update = updater.available {
                Image(systemName: "arrow.down.circle.fill")
                    .font(.system(size: 22))
                    .foregroundColor(.accentColor)
                VStack(alignment: .leading, spacing: 2) {
                    Text("Доступна версия \(update.version)").font(.system(size: 13, weight: .semibold))
                    Text("У вас \(updater.currentVersion)").font(.caption).foregroundColor(.secondary)
                }
                Spacer(minLength: 0)
                if updater.installing {
                    ProgressView().controlSize(.small)
                } else {
                    Button("Обновить") { updater.install() }
                }
            } else if let error = updater.lastError {
                Image(systemName: "exclamationmark.circle").foregroundColor(.orange)
                Text(error).font(.caption)
                Spacer(minLength: 0)
            } else {
                Image(systemName: "checkmark.circle").foregroundColor(.green)
                Text("У вас последняя версия \(updater.currentVersion)").font(.caption)
                Spacer(minLength: 0)
            }
        }
        .card()
    }

    private var statusCard: some View {
        let s = status
        return HStack(spacing: 12) {
            Image(systemName: s.icon)
                .font(.system(size: 26))
                .foregroundColor(s.color)
                .frame(width: 34)
            VStack(alignment: .leading, spacing: 2) {
                Text(s.title).font(.system(size: 14, weight: .semibold))
                Text(s.subtitle).font(.caption).foregroundColor(.secondary)
            }
            Spacer(minLength: 0)
        }
        .card()
    }

    private var ipCard: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text("ВАШ IP")
                    .font(.caption2.weight(.semibold))
                    .foregroundColor(.secondary)
                Spacer()
                Button {
                    model.refreshIP()
                } label: {
                    if model.ipLoading {
                        ProgressView().controlSize(.small)
                    } else {
                        Image(systemName: "arrow.clockwise")
                    }
                }
                .buttonStyle(.borderless)
                .help("Обновить")
            }

            if let info = model.ipInfo {
                HStack(spacing: 6) {
                    Text(info.ip)
                        .font(.system(size: 20, weight: .semibold, design: .monospaced))
                        .textSelection(.enabled)
                        .lineLimit(1)
                        .minimumScaleFactor(0.6)
                    Button {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(info.ip, forType: .string)
                    } label: {
                        Image(systemName: "doc.on.doc")
                    }
                    .buttonStyle(.borderless)
                    .help("Скопировать IP")
                }
                Text("\(info.flag)  \(info.place)")
                    .font(.callout)
                if let org = info.org {
                    Text(org)
                        .font(.caption)
                        .foregroundColor(.secondary)
                        .lineLimit(1)
                }
            } else if let error = model.ipError {
                Text(error).foregroundColor(.secondary)
            } else {
                Text("Определяю…").foregroundColor(.secondary)
            }
        }
        .card()
    }

    private var protectionCard: some View {
        VStack(alignment: .leading, spacing: 10) {
            Toggle(isOn: Binding(get: { model.enabled }, set: { model.setEnabled($0) })) {
                Text("Защита").font(.system(size: 14, weight: .semibold))
            }
            .toggleStyle(.switch)

            HStack(spacing: 6) {
                if model.apps.isEmpty {
                    Text("Ничего не выбрано")
                        .font(.callout)
                        .foregroundColor(.secondary)
                } else {
                    ForEach(model.apps.prefix(6), id: \.self) { path in
                        Image(nsImage: NSWorkspace.shared.icon(forFile: path))
                            .resizable()
                            .frame(width: 24, height: 24)
                            .help((path as NSString).lastPathComponent.replacingOccurrences(of: ".app", with: ""))
                    }
                    if model.apps.count > 6 {
                        Text("+\(model.apps.count - 6)")
                            .font(.caption)
                            .foregroundColor(.secondary)
                    }
                }
                Spacer()
                Button("Изменить") { model.openAppsWindow(welcome: false) }
            }
        }
        .card()
    }

    private var footer: some View {
        HStack {
            Button {
                model.openLeakWindow()
            } label: {
                Label("Проверить утечки", systemImage: "checkmark.shield")
            }
            Spacer()
            Menu {
                Button(updater.checking ? "Проверяю обновления…" : "Проверить обновления") {
                    updater.upToDateShown = false
                    updater.check(userInitiated: true)
                }
                .disabled(updater.checking)
                Text("Версия \(updater.currentVersion)")
                Divider()
                Button("Удалить Zamri…") { model.confirmUninstall() }
                Divider()
                Button("Выйти (защита продолжит работать)") { NSApp.terminate(nil) }
            } label: {
                Image(systemName: "ellipsis.circle")
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
        }
    }
}

// MARK: - Выбор приложений

struct AppsView: View {
    @EnvironmentObject var model: ZamriModel
    let welcome: Bool

    @State private var all: [InstalledApp] = []
    @State private var selected: Set<String> = []
    @State private var query = ""

    private var filtered: [InstalledApp] {
        query.isEmpty ? all : all.filter { $0.name.localizedCaseInsensitiveContains(query) }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if welcome {
                Text("Zamri ставит выбранные приложения на паузу, как только пропадает VPN, и снимает с паузы, когда VPN возвращается. Окна и несохранённые данные остаются на месте.")
                    .fixedSize(horizontal: false, vertical: true)
                Text("VPN должен работать в режиме туннеля (TUN, «весь трафик»).")
                    .font(.callout)
                    .foregroundColor(.secondary)
            } else {
                Text("Отмеченные приложения встанут на паузу, как только пропадёт VPN.")
                    .foregroundColor(.secondary)
            }

            TextField("Поиск приложений", text: $query)
                .textFieldStyle(.roundedBorder)

            List(filtered) { app in
                Toggle(isOn: Binding(
                    get: { selected.contains(app.path) },
                    set: { on in
                        if on { selected.insert(app.path) } else { selected.remove(app.path) }
                    }
                )) {
                    HStack(spacing: 8) {
                        Image(nsImage: NSWorkspace.shared.icon(forFile: app.path))
                            .resizable()
                            .frame(width: 22, height: 22)
                        Text(app.name)
                    }
                }
                .toggleStyle(.checkbox)
            }
            .frame(minHeight: 320)

            Label("Не отмечайте сам VPN-клиент — иначе он не сможет переподключиться.",
                  systemImage: "exclamationmark.triangle")
                .font(.callout)
                .foregroundColor(.orange)

            HStack {
                Text("Выбрано: \(selected.count)")
                    .foregroundColor(.secondary)
                Spacer()
                Button("Отмена") { WindowManager.close("apps") }
                    .keyboardShortcut(.cancelAction)
                Button(welcome ? "Включить защиту" : "Сохранить") {
                    model.saveApps(Array(selected))
                    if welcome && !selected.isEmpty { model.setEnabled(true) }
                    WindowManager.close("apps")
                }
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 480, height: welcome ? 640 : 600)
        .onAppear {
            all = ZamriModel.installedApps()
            selected = Set(model.apps)
        }
    }
}

// MARK: - Проверка IP и DNS

struct LeakView: View {
    @EnvironmentObject var model: ZamriModel

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("Какой IP и DNS видят сайты")
                    .font(.title3.weight(.semibold))
                Spacer()
                if model.leakRunning {
                    ProgressView().controlSize(.small)
                }
            }

            ScrollView {
                Text(model.leakReport ?? "Проверяю… Это займёт несколько секунд.")
                    .font(.system(.body, design: .monospaced))
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            .padding(12)
            .background(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .fill(Color.primary.opacity(0.05))
            )

            HStack {
                Button("Сайты для проверки…") { model.openSites() }
                Spacer()
                Button("Повторить") { model.runLeakCheck() }
                    .disabled(model.leakRunning)
                Button("Готово") { WindowManager.close("leak") }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 580, height: 500)
    }
}
