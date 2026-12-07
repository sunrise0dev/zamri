using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Zamri
{
    /// <summary>Обновление через GitHub Releases: проверка, скачивание, сверка SHA-256, замена exe и перезапуск.</summary>
    internal static class Updater
    {
        public const string Repo = "sunrise0dev/zamri";

        public sealed class Available
        {
            public string Version, ZipUrl, ShaUrl, PageUrl;
        }

        public static async Task<Available> Check()
        {
            string json = await Net.Client.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases/latest").ConfigureAwait(false);

            string tag = Field(json, "tag_name");
            if (tag == null) return null;
            if (Regex.IsMatch(json, "\"prerelease\"\\s*:\\s*true") || Regex.IsMatch(json, "\"draft\"\\s*:\\s*true")) return null;

            string version = tag.TrimStart('v');
            if (!IsNewer(version, Program.Version)) return null;

            var urls = Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\"").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            string zip = urls.FirstOrDefault(u => u.EndsWith("/Zamri-windows.zip", StringComparison.Ordinal));
            string sha = urls.FirstOrDefault(u => u.EndsWith("/Zamri-windows.sha256.txt", StringComparison.Ordinal));
            if (zip == null || sha == null) return null;

            return new Available { Version = version, ZipUrl = zip, ShaUrl = sha, PageUrl = Field(json, "html_url") };
        }

        private static string Field(string json, string name)
        {
            var m = Regex.Match(json, "\"" + name + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>Сравнение версий 1.2.3 (суффикс вроде -beta не делает версию новее стабильной).</summary>
        public static bool IsNewer(string a, string b)
        {
            int[] Parts(string v) => v.Split('-')[0].Split('.').Select(x => int.TryParse(x, out int n) ? n : 0).ToArray();
            var x1 = Parts(a);
            var y1 = Parts(b);
            for (int i = 0; i < Math.Max(x1.Length, y1.Length); i++)
            {
                int l = i < x1.Length ? x1[i] : 0, r = i < y1.Length ? y1[i] : 0;
                if (l != r) return l > r;
            }
            return false;
        }

        /// <summary>Скачивает и проверяет обновление, затем запускает замену. После вызова приложение нужно закрыть.</summary>
        public static async Task Install(Available update)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "zamri-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);

            byte[] zip = await Net.Client.GetByteArrayAsync(update.ZipUrl).ConfigureAwait(false);
            string shaText = await Net.Client.GetStringAsync(update.ShaUrl).ConfigureAwait(false);

            string expected = shaText.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();
            string actual;
            using (var sha = SHA256.Create())
                actual = string.Concat(sha.ComputeHash(zip).Select(b => b.ToString("x2")));
            if (string.IsNullOrEmpty(expected) || expected != actual)
                throw new InvalidOperationException("Архив обновления не прошёл проверку контрольной суммы.");

            string zipPath = Path.Combine(tmp, "Zamri-windows.zip");
            File.WriteAllBytes(zipPath, zip);
            ZipFile.ExtractToDirectory(zipPath, tmp);
            string newExe = Directory.GetFiles(tmp, "Zamri.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (newExe == null) throw new InvalidOperationException("В архиве обновления нет Zamri.exe.");

            // Скрипт ждёт закрытия Zamri, подменяет exe (старый сохраняется как .old на случай ошибки) и запускает новую версию
            string exe = Program.ExePath;
            int pid = Process.GetCurrentProcess().Id;
            string script = Path.Combine(tmp, "update.cmd");
            File.WriteAllText(script,
                "@echo off\r\n" +
                "chcp 65001 >nul\r\n" +
                ":wait\r\n" +
                "tasklist /FI \"PID eq " + pid + "\" 2>nul | find \"" + pid + "\" >nul && (timeout /t 1 /nobreak >nul & goto wait)\r\n" +
                "move /Y \"" + exe + "\" \"" + exe + ".old\" >nul\r\n" +
                "copy /Y \"" + newExe + "\" \"" + exe + "\" >nul || move /Y \"" + exe + ".old\" \"" + exe + "\" >nul\r\n" +
                "del /F /Q \"" + exe + ".old\" >nul 2>&1\r\n" +
                "start \"\" \"" + exe + "\"\r\n" +
                "rd /S /Q \"" + tmp + "\" >nul 2>&1\r\n",
                new System.Text.UTF8Encoding(false));

            Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + script + "\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
    }
}
