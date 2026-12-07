import SwiftUI
import AppKit

@main
struct ZamriApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var appDelegate
    @ObservedObject private var model = ZamriModel.shared

    var body: some Scene {
        MenuBarExtra {
            MenuView()
                .environmentObject(model)
                .environmentObject(Updater.shared)
        } label: {
            Image(systemName: model.statusSymbol)
        }
        .menuBarExtraStyle(.window)
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)
        let model = ZamriModel.shared

        // Приложение запущено прямо из «Загрузок» после скачивания через браузер —
        // macOS запускает его из временной папки, и после перезагрузки защита не найдётся.
        if Bundle.main.bundlePath.contains("/AppTranslocation/") {
            NSApp.activate(ignoringOtherApps: true)
            let alert = NSAlert()
            alert.messageText = "Переместите Zamri в «Программы»"
            alert.informativeText = "Перетащите Zamri в папку «Программы» и откройте его оттуда. Иначе защита перестанет работать после перезагрузки."
            alert.addButton(withTitle: "Понятно")
            alert.runModal()
        }

        model.ensureAgent()
        model.restartAgentIfUpdated()
        model.registerLoginItem()
        _ = Updater.shared   // запускает проверку обновлений
        if model.isFirstRun {
            model.markWelcomed()
            model.openAppsWindow(welcome: true)
        }
    }
}

/// Простые окна на AppKit: открываются и закрываются предсказуемо в приложении из строки меню.
enum WindowManager {
    private static var windows: [String: NSWindow] = [:]

    static func show<V: View>(_ id: String, title: String, @ViewBuilder content: () -> V) {
        if let window = windows[id] {
            window.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }
        let host = NSHostingController(rootView: content().environmentObject(ZamriModel.shared))
        let window = NSWindow(contentViewController: host)
        window.title = title
        window.styleMask = [.titled, .closable]
        window.isReleasedWhenClosed = false
        window.center()
        windows[id] = window
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    static func close(_ id: String) {
        windows[id]?.close()
    }
}
