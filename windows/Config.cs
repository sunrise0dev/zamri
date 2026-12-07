using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Zamri
{
    /// <summary>Настройки в %APPDATA%\Zamri.</summary>
    internal static class Config
    {
        public static readonly string Dir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Zamri");

        private static string AppsFile => Path.Combine(Dir, "apps.txt");
        private static string EnabledFile => Path.Combine(Dir, "enabled");
        private static string WelcomedFile => Path.Combine(Dir, "welcomed");
        public static string SuspendedFile => Path.Combine(Dir, "suspended.txt");
        public static string SitesFile => Path.Combine(Dir, "sites.txt");

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static void Init()
        {
            Directory.CreateDirectory(Dir);
            if (!File.Exists(SitesFile))
            {
                File.WriteAllText(SitesFile,
                    "# Сервисы, которые показывают, с какого IP вы пришли.\r\n" +
                    "# Одна ссылка на строку, только https://. Строки с # не учитываются.\r\n" +
                    "https://api.ipify.org\r\nhttps://ifconfig.me/ip\r\nhttps://icanhazip.com\r\n" +
                    "https://ipinfo.io/ip\r\nhttps://checkip.amazonaws.com\r\n");
            }
        }

        public static List<string> Apps
        {
            get
            {
                if (!File.Exists(AppsFile)) return new List<string>();
                return File.ReadAllLines(AppsFile)
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith("#"))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            set => File.WriteAllLines(AppsFile, value.OrderBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase));
        }

        public static bool Enabled
        {
            get => File.Exists(EnabledFile);
            set { if (value) File.WriteAllText(EnabledFile, ""); else if (File.Exists(EnabledFile)) File.Delete(EnabledFile); }
        }

        public static bool FirstRun => !File.Exists(WelcomedFile);
        public static void MarkWelcomed() => File.WriteAllText(WelcomedFile, "");

        public static bool Autostart
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key?.GetValue("Zamri") is string;
            }
            set
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue("Zamri", "\"" + Program.ExePath + "\"");
                    else key.DeleteValue("Zamri", false);
                }
            }
        }

        /// <summary>Обновить путь автозапуска, если приложение переехало.</summary>
        public static void RefreshAutostartPath()
        {
            if (Autostart) Autostart = true;
        }
    }
}
