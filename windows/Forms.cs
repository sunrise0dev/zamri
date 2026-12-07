using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Zamri
{
    /// <summary>Общий вид окон: шрифт Segoe UI, светлый фон, отступы.</summary>
    internal class ZamriForm : Form
    {
        protected static readonly Color Accent = Color.FromArgb(40, 90, 200);

        public ZamriForm()
        {
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.White;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            ShowInTaskbar = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            using (var stream = typeof(ZamriForm).Assembly.GetManifestResourceStream("Zamri.Assets.zamri.ico"))
                if (stream != null) Icon = new Icon(stream);
        }

        protected static Button MakeButton(string text, bool primary = false)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                Padding = new Padding(12, 4, 12, 4),
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                Margin = new Padding(8, 0, 0, 0)
            };
            b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(200, 200, 200);
            if (primary)
            {
                b.BackColor = Accent;
                b.ForeColor = Color.White;
            }
            return b;
        }

        protected static Label MakeLabel(string text, float size = 10f, FontStyle style = FontStyle.Regular, Color? color = null)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(560, 0),
                Font = new Font("Segoe UI", size, style),
                ForeColor = color ?? Color.FromArgb(30, 30, 30),
                Margin = new Padding(0, 0, 0, 8)
            };
        }
    }

    /// <summary>Выбор программ, которые встают на паузу при обрыве VPN.</summary>
    internal sealed class AppsForm : ZamriForm
    {
        public event Action Saved;

        private readonly bool welcome;
        private readonly ListView list;
        private readonly TextBox search;
        private readonly ImageList icons = new ImageList { ImageSize = new Size(20, 20), ColorDepth = ColorDepth.Depth32Bit };
        private readonly Dictionary<string, bool> checkedState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private List<string> candidates = new List<string>();
        private readonly Label counter;

        public AppsForm(bool welcome)
        {
            this.welcome = welcome;
            Text = welcome ? "Добро пожаловать в Zamri" : "Приложения под защитой";
            ClientSize = new Size(600, 620);
            MinimumSize = new Size(520, 480);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 6 };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            root.Controls.Add(MakeLabel(welcome ? "Добро пожаловать в Zamri" : "Приложения под защитой", 15f, FontStyle.Bold));
            root.Controls.Add(MakeLabel(welcome
                ? "Zamri ставит выбранные программы на паузу, как только пропадает VPN, и снимает с паузы, когда VPN возвращается. Окна и несохранённые данные остаются на месте.\nVPN должен работать в режиме туннеля (TUN, «весь трафик»)."
                : "Отмеченные программы встанут на паузу, как только пропадёт VPN.", 10f, FontStyle.Regular, Color.FromArgb(90, 90, 90)));

            search = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 8) };
            SetCue(search, "Поиск программ");
            search.TextChanged += (s, e) => Fill();
            root.Controls.Add(search);

            list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                HeaderStyle = ColumnHeaderStyle.None,
                SmallImageList = icons,
                BorderStyle = BorderStyle.FixedSingle
            };
            list.Columns.Add("Программа", 200);
            list.Columns.Add("Путь", 340);
            list.ItemChecked += (s, e) => { checkedState[(string)e.Item.Tag] = e.Item.Checked; UpdateCounter(); };
            root.Controls.Add(list);

            var warn = MakeLabel("⚠️ Не отмечайте сам VPN-клиент — иначе он не сможет переподключиться.\nВ списке — запущенные сейчас программы. Нужной нет? Нажмите «Добавить программу…».",
                9.5f, FontStyle.Regular, Color.FromArgb(190, 100, 0));
            warn.Margin = new Padding(0, 10, 0, 10);
            root.Controls.Add(warn);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var save = MakeButton(welcome ? "Включить защиту" : "Сохранить", true);
            save.Click += (s, e) => Save();
            var cancel = MakeButton("Отмена");
            cancel.Click += (s, e) => Close();
            var add = MakeButton("Добавить программу…");
            add.Click += (s, e) => AddExe();
            counter = new Label { AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(0, 8, 0, 0) };
            buttons.Controls.Add(save);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(add);
            buttons.Controls.Add(counter);
            root.Controls.Add(buttons);

            AcceptButton = save;
            CancelButton = cancel;
            Resize += (s, e) => list.Columns[1].Width = Math.Max(150, list.ClientSize.Width - list.Columns[0].Width - 4);

            LoadApps();
        }

        private static void SetCue(TextBox box, string cue)
        {
            box.HandleCreated += (s, e) => SendMessage(box.Handle, 0x1501, (IntPtr)1, cue);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private static string WindowsDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        private void LoadApps()
        {
            var saved = Config.Apps;
            foreach (var path in saved) checkedState[path] = true;

            // Программы с окнами, запущенные сейчас
            var running = new List<string>();
            var paths = Native.Snapshot().Where(p => p.Path != null).GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First().Path);
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.MainWindowHandle != IntPtr.Zero && paths.TryGetValue(proc.Id, out string path)) running.Add(path);
                }
                catch { }
                finally { proc.Dispose(); }
            }

            candidates = saved.Concat(running)
                .Where(p => !p.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase))
                .Where(p => !string.Equals(p, Program.ExePath, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            Fill();
        }

        private static string DisplayName(string path)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
            }
            catch { }
            return Path.GetFileNameWithoutExtension(path);
        }

        private void Fill()
        {
            string q = search.Text.Trim();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var path in candidates)
            {
                string name = DisplayName(path);
                if (q.Length > 0 && name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0
                                 && path.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!icons.Images.ContainsKey(path))
                {
                    try { icons.Images.Add(path, Icon.ExtractAssociatedIcon(path)); } catch { }
                }
                var item = new ListViewItem(name) { Tag = path, ImageKey = path, Checked = checkedState.TryGetValue(path, out bool c) && c };
                item.SubItems.Add(path);
                item.SubItems[1].ForeColor = Color.Gray;
                list.Items.Add(item);
            }
            list.EndUpdate();
            UpdateCounter();
        }

        private void UpdateCounter()
        {
            counter.Text = "Выбрано: " + checkedState.Count(kv => kv.Value);
        }

        private void AddExe()
        {
            using (var dialog = new OpenFileDialog { Filter = "Программы (*.exe)|*.exe", Title = "Выберите программу" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string path = Path.GetFullPath(dialog.FileName);
                if (path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "Системные программы Windows защищать нельзя: их заморозка может остановить работу компьютера.",
                        "Zamri", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (!candidates.Contains(path, StringComparer.OrdinalIgnoreCase)) candidates.Add(path);
                checkedState[path] = true;
                Fill();
            }
        }

        private void Save()
        {
            var selected = checkedState.Where(kv => kv.Value).Select(kv => kv.Key).ToList();
            Config.Apps = selected;
            if (welcome && selected.Count > 0) Config.Enabled = true;
            Saved?.Invoke();
            Close();
        }
    }

    /// <summary>Проверка: какой IP и DNS видят сайты.</summary>
    internal sealed class LeakForm : ZamriForm
    {
        private readonly Protector protector;
        private readonly TextBox output;
        private readonly Button again;

        public LeakForm(Protector protector)
        {
            this.protector = protector;
            Text = "Проверка IP и DNS";
            ClientSize = new Size(680, 520);
            MinimumSize = new Size(520, 400);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 3 };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            root.Controls.Add(MakeLabel("Какой IP и DNS видят сайты", 15f, FontStyle.Bold));

            output = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 10.5f),
                BackColor = Color.FromArgb(246, 247, 249),
                BorderStyle = BorderStyle.None,
                Margin = new Padding(0, 4, 0, 12)
            };
            root.Controls.Add(output);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var done = MakeButton("Готово", true);
            done.Click += (s, e) => Close();
            again = MakeButton("Повторить");
            again.Click += (s, e) => Run();
            var sites = MakeButton("Сайты для проверки…");
            sites.Click += (s, e) => Process.Start("notepad.exe", "\"" + Config.SitesFile + "\"");
            buttons.Controls.Add(done);
            buttons.Controls.Add(again);
            buttons.Controls.Add(sites);
            root.Controls.Add(buttons);

            AcceptButton = done;
            Shown += (s, e) => Run();
        }

        private async void Run()
        {
            again.Enabled = false;
            output.Text = "Проверяю… Это займёт несколько секунд.";
            try
            {
                output.Text = await Net.LeakReport(protector);
            }
            catch (Exception ex)
            {
                output.Text = "Не удалось выполнить проверку: " + ex.Message;
            }
            output.SelectionLength = 0;
            again.Enabled = true;
        }
    }
}
