using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;

namespace Zamri
{
    /// <summary>
    /// Сердце Zamri для Windows: определяет, идёт ли трафик через VPN, и ставит выбранные
    /// программы (вместе с их дочерними процессами) на паузу или снимает с паузы.
    /// </summary>
    internal sealed class Protector
    {
        public bool VpnUp { get; private set; }
        public string Interface { get; private set; } = "";
        public bool Frozen { get; private set; }

        // PID -> время запуска. Пауза в Windows накапливается, поэтому каждый процесс ставим на паузу ровно один раз.
        private readonly Dictionary<int, long> suspended = new Dictionary<int, long>();
        private readonly int selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;

        private static readonly string[] TunnelWords =
        {
            "vpn", "tap", "tun", "wireguard", "wintun", "openvpn", "tunnel", "wg", "nordlynx", "proton",
            "mullvad", "outline", "amnezia", "hiddify", "sing-box", "singbox", "v2ray", "xray", "clash",
            "nekoray", "happ", "zerotier", "tailscale", "fortinet", "cisco anyconnect", "globalprotect", "ppp"
        };

        // ---------- VPN ----------

        public void DetectVpn()
        {
            int index = Native.BestInterfaceIndex();
            NetworkInterface ni = null;
            if (index >= 0)
            {
                foreach (var candidate in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        var v4 = candidate.GetIPProperties().GetIPv4Properties();
                        if (v4 != null && v4.Index == index) { ni = candidate; break; }
                    }
                    catch { /* у интерфейса нет IPv4 */ }
                }
            }

            if (ni == null)
            {
                VpnUp = false;
                Interface = "";
                return;
            }

            Interface = ni.Name;
            string text = (ni.Name + " " + ni.Description).ToLowerInvariant();
            VpnUp = ni.NetworkInterfaceType == NetworkInterfaceType.Ppp
                 || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel
                 || TunnelWords.Any(w => ContainsWord(text, w));
        }

        private static bool ContainsWord(string text, string word)
        {
            int i = text.IndexOf(word, StringComparison.Ordinal);
            while (i >= 0)
            {
                bool startOk = i == 0 || !char.IsLetter(text[i - 1]);
                int end = i + word.Length;
                bool endOk = end >= text.Length || !char.IsLetter(text[end]);
                if (startOk && endOk) return true;
                i = text.IndexOf(word, i + 1, StringComparison.Ordinal);
            }
            return false;
        }

        // ---------- Пауза ----------

        /// <summary>Один шаг: проверить VPN и привести паузу в нужное состояние. Возвращает true, если состояние сменилось.</summary>
        public bool Tick(bool enabled, List<string> apps)
        {
            bool wasFrozen = Frozen;
            DetectVpn();

            bool shouldFreeze = enabled && !VpnUp && apps.Count > 0;
            if (shouldFreeze)
            {
                var rules = apps.Select(Rule.From).ToList();
                foreach (var p in TargetProcesses(rules))
                {
                    if (suspended.ContainsKey(p.Pid)) continue;
                    if (Native.Suspend(p.Pid)) suspended[p.Pid] = p.Created;
                }
                Save();
            }
            else if (suspended.Count > 0)
            {
                ResumeAll();
            }

            Frozen = shouldFreeze;
            return Frozen != wasFrozen;
        }

        public void ResumeAll()
        {
            foreach (var kv in suspended.ToList())
            {
                // Снимаем паузу, только если это всё ещё тот же процесс (PID мог достаться другому)
                if (Native.CreationTime(kv.Key) == kv.Value) Native.Resume(kv.Key);
            }
            suspended.Clear();
            Save();
        }

        /// <summary>Если Zamri в прошлый раз завершился аварийно, снять паузу со всего, что осталось.</summary>
        public static void RecoverAfterCrash()
        {
            try
            {
                if (!File.Exists(Config.SuspendedFile)) return;
                foreach (var line in File.ReadAllLines(Config.SuspendedFile))
                {
                    var parts = line.Split(':');
                    if (parts.Length == 2 && int.TryParse(parts[0], out int pid) && long.TryParse(parts[1], out long created)
                        && Native.CreationTime(pid) == created)
                    {
                        Native.Resume(pid);
                    }
                }
                File.Delete(Config.SuspendedFile);
            }
            catch { }
        }

        private void Save()
        {
            try
            {
                if (suspended.Count == 0)
                {
                    if (File.Exists(Config.SuspendedFile)) File.Delete(Config.SuspendedFile);
                }
                else
                {
                    File.WriteAllLines(Config.SuspendedFile, suspended.Select(kv => kv.Key + ":" + kv.Value));
                }
            }
            catch { }
        }

        /// <summary>Процессы выбранных программ и все процессы, которые они запустили.</summary>
        private IEnumerable<Native.ProcInfo> TargetProcesses(List<Rule> rules)
        {
            var all = Native.Snapshot();
            var byPid = all.ToDictionary(p => p.Pid);
            var marked = new HashSet<int>();

            foreach (var p in all)
            {
                if (p.Pid == selfPid || p.Path == null) continue;
                if (rules.Any(r => r.Matches(p.Path))) marked.Add(p.Pid);
            }

            // Потомки: дочерний процесс должен быть запущен позже родителя (иначе PID родителя чужой)
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var p in all)
                {
                    if (marked.Contains(p.Pid) || p.Pid == selfPid) continue;
                    if (marked.Contains(p.ParentPid) && byPid.TryGetValue(p.ParentPid, out var parent)
                        && p.Created >= parent.Created)
                    {
                        marked.Add(p.Pid);
                        changed = true;
                    }
                }
            }
            return all.Where(p => marked.Contains(p.Pid));
        }

        /// <summary>
        /// Правило для выбранной программы: все процессы из её папки (так ловятся помощники браузеров и мессенджеров).
        /// Для общих папок (Windows, Program Files, профиль) — только сам этот .exe, чтобы не заморозить лишнее.
        /// </summary>
        private sealed class Rule
        {
            private string folder;   // с завершающим \
            private string exe;

            public static Rule From(string exePath)
            {
                string full = Path.GetFullPath(exePath);
                string dir = Path.GetDirectoryName(full) ?? "";
                return IsSharedFolder(dir) ? new Rule { exe = full } : new Rule { folder = dir.TrimEnd('\\') + "\\" };
            }

            public bool Matches(string path) =>
                folder != null
                    ? path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(path, exe, StringComparison.OrdinalIgnoreCase);

            private static bool IsSharedFolder(string dir)
            {
                string d = dir.TrimEnd('\\');
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
                if (d.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) return true;
                if (Path.GetPathRoot(dir)?.TrimEnd('\\').Equals(d, StringComparison.OrdinalIgnoreCase) == true) return true;

                var shared = new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                };
                return shared.Any(s => !string.IsNullOrEmpty(s) && s.TrimEnd('\\').Equals(d, StringComparison.OrdinalIgnoreCase));
            }
        }
    }
}
