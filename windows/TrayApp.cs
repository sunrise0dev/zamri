using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Zamri
{
    /// <summary>Значок в трее, меню и вся логика работы приложения.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly NotifyIcon tray;
        private readonly ContextMenuStrip menu;
        private readonly Timer timer;
        private readonly Timer updateTimer;
        private readonly Protector protector = new Protector();

        private readonly Icon iconNormal = LoadIcon("zamri.ico");
        private readonly Icon iconFrozen = LoadIcon("frozen.ico");
        private readonly Icon iconPaused = LoadIcon("paused.ico");
        private readonly Icon iconWarning = LoadIcon("warning.ico");

        private IpInfo ip;
        private string ipError;
        private bool ipLoading;
        private DateTime ipUpdated = DateTime.MinValue;
        private bool lastVpnUp;

        private Updater.Available update;
        private bool updating;

        private AppsForm appsForm;
        private LeakForm leakForm;
        private bool shutDown;

        public TrayApp()
        {
            menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true, Font = new Font("Segoe UI", 9.5f) };
            menu.Opening += (s, e) => { BuildMenu(); if ((DateTime.Now - ipUpdated).TotalSeconds > 30) RefreshIp(); };

            tray = new NotifyIcon { Icon = iconNormal, Visible = true, ContextMenuStrip = menu, Text = "Zamri" };
            tray.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    // Открыть меню и по левому клику
                    typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(tray, null);
                }
            };

            timer = new Timer { Interval = 1000 };
            timer.Tick += (s, e) => Tick();
            timer.Start();

            // Реакция сразу на смену сети, не дожидаясь таймера
            var ui = System.Threading.SynchronizationContext.Current;
            NetworkChange.NetworkAddressChanged += (s, e) => ui?.Post(_ => Tick(), null);

            updateTimer = new Timer { Interval = 6 * 60 * 60 * 1000 };
            updateTimer.Tick += (s, e) => CheckUpdate(false);
            updateTimer.Start();
            DelayedCheckUpdate();

            SystemEvents.SessionEnding += (s, e) => protector.ResumeAll();

            if (Config.FirstRun)
            {
                Config.MarkWelcomed();
                Config.Autostart = true;
                ShowApps(true);
            }
            else
            {
                Config.RefreshAutostartPath();
            }

            Tick();
            RefreshIp();
        }

        private static Icon LoadIcon(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Zamri.Assets." + name))
                return stream != null ? new Icon(stream) : SystemIcons.Shield;
        }

        // ---------- Основной цикл ----------

        private void Tick()
        {
            if (shutDown) return;
            var apps = Config.Apps;
            bool changed = protector.Tick(Config.Enabled, apps);

            if (changed)
            {
                if (protector.Frozen)
                    Notify("VPN пропал — приложения на паузе", ToolTipIcon.Warning);
                else
                    Notify(protector.VpnUp ? "VPN вернулся — приложения работают дальше" : "Защита на паузе — приложения разморожены", ToolTipIcon.Info);
            }

            if (protector.VpnUp != lastVpnUp)
            {
                lastVpnUp = protector.VpnUp;
                RefreshIp();   // при смене VPN меняется внешний IP
            }

            UpdateTray(apps.Count);
        }

        private (string text, Icon icon) Status(int appCount)
        {
            if (!Config.Enabled) return ("⏸ Защита на паузе", iconPaused);
            if (appCount == 0) return ("⚠️ Приложения не выбраны", iconWarning);
            if (protector.Frozen) return ("❄️ VPN пропал — приложения заморожены", iconFrozen);
            if (protector.VpnUp) return ("🔒 Всё под защитой", iconNormal);
            return ("⚠️ VPN не подключён", iconWarning);
        }

        private void UpdateTray(int appCount)
        {
            var (text, icon) = Status(appCount);
            if (tray.Icon != icon) tray.Icon = icon;
            string tip = "Zamri — " + text.Substring(text.IndexOf(' ') + 1);
            if (ip != null) tip += "\nIP " + ip.Ip;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;   // ограничение Windows
        }

        private void Notify(string text, ToolTipIcon icon)
        {
            tray.ShowBalloonTip(3000, "Zamri", text, icon);
        }

        // ---------- IP ----------

        private async void RefreshIp()
        {
            if (ipLoading) return;
            ipLoading = true;
            try
            {
                ip = await Net.MyIp();
                ipError = ip == null ? "Не удалось определить IP" : null;
            }
            catch
            {
                ip = null;
                ipError = "Нет соединения с интернетом";
            }
            ipLoading = false;
            ipUpdated = DateTime.Now;
            UpdateTray(Config.Apps.Count);
            if (menu.Visible) BuildMenu();
        }

        // ---------- Меню ----------

        private void BuildMenu()
        {
            menu.SuspendLayout();
            menu.Items.Clear();
            var apps = Config.Apps;
            var (statusText, _) = Status(apps.Count);

            var title = new ToolStripMenuItem("Zamri") { Enabled = false, Font = new Font(menu.Font, FontStyle.Bold) };
            menu.Items.Add(title);
            menu.Items.Add(new ToolStripMenuItem(statusText) { Enabled = false });
            if (protector.VpnUp) menu.Items.Add(new ToolStripMenuItem("VPN: " + protector.Interface) { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());

            // IP
            if (ip != null)
            {
                var ipItem = new ToolStripMenuItem("IP: " + ip.Ip + "   (нажмите, чтобы скопировать)") { Font = new Font("Consolas", 10f, FontStyle.Bold) };
                ipItem.Click += (s, e) => { try { Clipboard.SetText(ip.Ip); Notify("IP скопирован", ToolTipIcon.Info); } catch { } };
                menu.Items.Add(ipItem);
                if (!string.IsNullOrEmpty(ip.Place)) menu.Items.Add(new ToolStripMenuItem("📍 " + ip.Place) { Enabled = false });
                if (!string.IsNullOrEmpty(ip.Org)) menu.Items.Add(new ToolStripMenuItem("🏢 " + ip.Org) { Enabled = false });
            }
            else
            {
                menu.Items.Add(new ToolStripMenuItem(ipLoading ? "IP: определяю…" : "IP: " + (ipError ?? "—")) { Enabled = false });
            }
            menu.Items.Add("Обновить IP", null, (s, e) => RefreshIp());
            menu.Items.Add(new ToolStripSeparator());

            // Защита
            var protect = new ToolStripMenuItem("Защита включена") { Checked = Config.Enabled, CheckOnClick = true };
            protect.Click += (s, e) => { Config.Enabled = protect.Checked; Tick(); };
            menu.Items.Add(protect);
            menu.Items.Add("Приложения под защитой (" + apps.Count + ")…", null, (s, e) => ShowApps(false));
            menu.Items.Add("Проверить IP и DNS…", null, (s, e) => ShowLeak());
            menu.Items.Add(new ToolStripSeparator());

            // Обновления
            if (update != null)
            {
                var up = new ToolStripMenuItem(updating ? "Обновляю…" : "⬇ Установить версию " + update.Version)
                {
                    Font = new Font(menu.Font, FontStyle.Bold),
                    Enabled = !updating
                };
                up.Click += (s, e) => InstallUpdate();
                menu.Items.Add(up);
            }
            menu.Items.Add("Проверить обновления", null, (s, e) => CheckUpdate(true));
            var autostart = new ToolStripMenuItem("Запускать вместе с Windows") { Checked = Config.Autostart, CheckOnClick = true };
            autostart.Click += (s, e) => Config.Autostart = autostart.Checked;
            menu.Items.Add(autostart);
            menu.Items.Add("О Zamri (версия " + Program.Version + ")", null,
                (s, e) => Process.Start("https://github.com/" + Updater.Repo));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выйти (защита выключится)", null, (s, e) => ExitApp());
            menu.ResumeLayout();
        }

        // ---------- Окна ----------

        private void ShowApps(bool welcome)
        {
            if (appsForm != null && !appsForm.IsDisposed) { appsForm.Activate(); return; }
            appsForm = new AppsForm(welcome);
            appsForm.Saved += () => Tick();
            appsForm.Show();
            appsForm.Activate();
        }

        private void ShowLeak()
        {
            if (leakForm != null && !leakForm.IsDisposed) { leakForm.Activate(); return; }
            leakForm = new LeakForm(protector);
            leakForm.Show();
            leakForm.Activate();
        }

        // ---------- Обновления ----------

        private async void DelayedCheckUpdate()
        {
            await Task.Delay(10000);
            CheckUpdate(false);
        }

        private async void CheckUpdate(bool userInitiated)
        {
            try
            {
                update = await Updater.Check();
                if (update != null)
                {
                    tray.BalloonTipClicked -= OnUpdateBalloon;
                    tray.BalloonTipClicked += OnUpdateBalloon;
                    tray.ShowBalloonTip(5000, "Zamri", "Доступна версия " + update.Version + ". Нажмите, чтобы обновить.", ToolTipIcon.Info);
                }
                else if (userInitiated)
                {
                    Notify("У вас последняя версия " + Program.Version, ToolTipIcon.Info);
                }
            }
            catch
            {
                if (userInitiated) Notify("Не удалось проверить обновления", ToolTipIcon.Warning);
            }
        }

        private void OnUpdateBalloon(object sender, EventArgs e)
        {
            tray.BalloonTipClicked -= OnUpdateBalloon;
            InstallUpdate();
        }

        private async void InstallUpdate()
        {
            if (update == null || updating) return;
            updating = true;
            Notify("Скачиваю обновление " + update.Version + "…", ToolTipIcon.Info);
            try
            {
                await Updater.Install(update);
                Shutdown();
                Application.Exit();
            }
            catch (Exception ex)
            {
                updating = false;
                MessageBox.Show("Не удалось обновить Zamri.\n\n" + ex.Message, "Zamri", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // ---------- Выход ----------

        private void ExitApp()
        {
            var answer = MessageBox.Show(
                "Если закрыть Zamri, защита выключится и приложения не будут вставать на паузу при обрыве VPN.\n\nЗакрыть?",
                "Zamri", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            Shutdown();
            Application.Exit();
        }

        /// <summary>Снять паузу со всех приложений и убрать значок. Безопасно вызывать несколько раз.</summary>
        public void Shutdown()
        {
            if (shutDown) return;
            shutDown = true;
            try { timer.Stop(); } catch { }
            try { protector.ResumeAll(); } catch { }
            try { tray.Visible = false; } catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Shutdown();
                tray.Dispose();
                menu.Dispose();
                timer.Dispose();
                updateTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
