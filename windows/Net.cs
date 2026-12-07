using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Zamri
{
    internal sealed class IpInfo
    {
        public string Ip, City, Country, Org;

        public string Place
        {
            get
            {
                string countryName = null;
                try { if (!string.IsNullOrEmpty(Country)) countryName = new RegionInfo(Country).DisplayName; } catch { countryName = Country; }
                return string.Join(", ", new[] { City, countryName }.Where(s => !string.IsNullOrEmpty(s)));
            }
        }
    }

    /// <summary>Сетевые запросы: внешний IP, проверка утечек, GitHub.</summary>
    internal static class Net
    {
        private static readonly HttpClient Http;
        private static readonly Regex IpRegex = new Regex(@"(\d{1,3}\.){3}\d{1,3}|([0-9a-fA-F]{0,4}:){2,7}[0-9a-fA-F]{1,4}");

        static Net()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; // TLS 1.2 и 1.3
            Http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("Zamri/" + Program.Version);
        }

        public static HttpClient Client => Http;

        private static string JsonField(string json, string name)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? Regex.Unescape(m.Groups[1].Value) : null;
        }

        public static async Task<IpInfo> MyIp()
        {
            string json = await Http.GetStringAsync("https://ipinfo.io/json").ConfigureAwait(false);
            string ip = JsonField(json, "ip");
            if (string.IsNullOrEmpty(ip)) return null;
            return new IpInfo { Ip = ip, City = JsonField(json, "city"), Country = JsonField(json, "country"), Org = JsonField(json, "org") };
        }

        private static async Task<IpInfo> Lookup(string ip)
        {
            if (!IpRegex.IsMatch(ip) || IpRegex.Match(ip).Value != ip) return new IpInfo { Ip = ip };
            try
            {
                string json = await Http.GetStringAsync("https://ipinfo.io/" + ip + "/json").ConfigureAwait(false);
                return new IpInfo { Ip = ip, City = JsonField(json, "city"), Country = JsonField(json, "country"), Org = JsonField(json, "org") };
            }
            catch { return new IpInfo { Ip = ip }; }
        }

        private static string Asn(string org) => (org ?? "").Split(' ').FirstOrDefault() ?? "";

        /// <summary>Отчёт: какой IP видят сайты, какой DNS-сервер обрабатывает запросы, итог.</summary>
        public static async Task<string> LeakReport(Protector protector)
        {
            var sb = new StringBuilder();
            protector.DetectVpn();
            if (protector.VpnUp) sb.AppendLine("VPN: ✅ трафик идёт через VPN (" + protector.Interface + ")");
            else if (string.IsNullOrEmpty(protector.Interface)) sb.AppendLine("VPN: ❌ нет сети");
            else sb.AppendLine("VPN: ⚠️ трафик идёт МИМО VPN (" + protector.Interface + ")");
            sb.AppendLine();

            // 1. IP с разных сервисов
            sb.AppendLine("IP, который видят сайты:");
            var sites = File.Exists(Config.SitesFile)
                ? File.ReadAllLines(Config.SitesFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")).ToList()
                : new List<string>();
            var ips = new List<string>();
            foreach (var url in sites)
            {
                if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("   • " + url + " — пропущен: разрешены только адреса https://");
                    continue;
                }
                string host = new Uri(url).Host;
                try
                {
                    string body = await Http.GetStringAsync(url).ConfigureAwait(false);
                    var m = IpRegex.Match(body);
                    sb.AppendLine("   • " + host + " — " + (m.Success ? m.Value : "нет ответа"));
                    if (m.Success) ips.Add(m.Value);
                }
                catch { sb.AppendLine("   • " + host + " — нет ответа"); }
            }
            var uniqueIps = ips.Distinct().ToList();

            // 2. DNS-сервер: whoami.akamai.net возвращает адрес сервера, который обработал запрос
            var dns = new List<string>();
            try
            {
                var addrs = await Dns.GetHostAddressesAsync("whoami.akamai.net").ConfigureAwait(false);
                dns.AddRange(addrs.Select(a => a.ToString()).Distinct());
            }
            catch { }

            // 3. Страна и провайдер
            sb.AppendLine();
            sb.AppendLine("Ваш внешний IP:");
            string ipOrg = null;
            if (uniqueIps.Count == 0) sb.AppendLine("   • не определён");
            foreach (var ip in uniqueIps)
            {
                var info = await Lookup(ip).ConfigureAwait(false);
                ipOrg = info.Org;
                sb.AppendLine("   • " + ip + " — " + Describe(info));
            }

            sb.AppendLine();
            sb.AppendLine("DNS-серверы:");
            var otherOrgs = new List<string>();
            if (dns.Count == 0) sb.AppendLine("   • не определены");
            foreach (var d in dns)
            {
                var info = await Lookup(d).ConfigureAwait(false);
                sb.AppendLine("   • " + d + " — " + Describe(info));
                if (ipOrg != null && Asn(info.Org) != Asn(ipOrg)) otherOrgs.Add(info.Org ?? d);
            }

            // 4. Итог
            sb.AppendLine();
            if (uniqueIps.Count == 0)
                sb.AppendLine("❌ Ни один сервис не ответил. Проверьте подключение к интернету.");
            else if (uniqueIps.Count > 1)
                sb.AppendLine("⚠️ Сервисы видят РАЗНЫЕ IP. Похоже, часть трафика идёт мимо VPN.");
            else if (!protector.VpnUp)
                sb.AppendLine("⚠️ VPN-туннель не найден: сайты видят ваш настоящий IP. Если VPN включён в режиме прокси, переключите его в режим TUN («весь трафик»).");
            else if (dns.Count == 0)
                sb.AppendLine("⚠️ IP в порядке, но DNS-сервер определить не удалось.");
            else if (otherOrgs.Count == 0)
                sb.AppendLine("✅ Всё через VPN: IP и DNS принадлежат одной сети.");
            else
                sb.AppendLine("⚠️ DNS-запросы обрабатывает другая компания: " + string.Join("; ", otherOrgs.Distinct()) +
                              ".\r\nЕсли это ваш домашний провайдер — это утечка DNS. Если это ваш VPN-сервис или публичный DNS (Cloudflare, Google, Quad9) — всё в порядке.");

            return sb.ToString().Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
        }

        private static string Describe(IpInfo info)
        {
            string place = info.Place;
            string org = info.Org;
            if (string.IsNullOrEmpty(place) && string.IsNullOrEmpty(org)) return "нет данных";
            return string.Join(", ", new[] { place, org }.Where(s => !string.IsNullOrEmpty(s)));
        }
    }
}
