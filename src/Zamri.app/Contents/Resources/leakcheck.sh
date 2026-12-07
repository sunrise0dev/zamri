#!/bin/bash
# Zamri — проверка: какой IP видят сайты, через какой DNS идут запросы, идёт ли трафик через VPN.
RES="$(cd "$(dirname "$0")" && pwd)"
DIR="$HOME/Library/Application Support/Zamri"
SITES="$DIR/sites.txt"
[ -f "$SITES" ] || { mkdir -p "$DIR"; cp "$RES/sites-default.txt" "$SITES"; }

IP_RE='([0-9]{1,3}\.){3}[0-9]{1,3}|([0-9a-fA-F]{0,4}:){2,7}[0-9a-fA-F]{1,4}'

lookup() {   # IP -> "страна|организация"
  local j c o
  grep -Eqx "$IP_RE" <<<"$1" || { echo "?|неизвестно"; return; }   # только настоящий IP
  j=$(curl -s --proto '=https' --max-time 5 "https://ipinfo.io/$1/json")
  c=$(sed -n 's/.*"country": *"\([^"]*\)".*/\1/p' <<<"$j" | head -1)
  o=$(sed -n 's/.*"org": *"\([^"]*\)".*/\1/p' <<<"$j" | head -1)
  echo "${c:-?}|${o:-неизвестно}"
}
asn() { awk '{print $1}' <<<"$1"; }   # "AS13335 Cloudflare" -> "AS13335"

# 1. Идёт ли трафик через VPN-туннель
ifc=$(route -n get 1.1.1.1 2>/dev/null | awk '/interface:/{print $2}')
case "$ifc" in
  utun*|ipsec*|ppp*|tun*|tap*|wg*) vpn="✅ трафик идёт через VPN ($ifc)"; vpn_ok=1 ;;
  "") vpn="❌ нет сети"; vpn_ok=0 ;;
  *)  vpn="⚠️ трафик идёт МИМО VPN ($ifc)"; vpn_ok=0 ;;
esac

# 2. Какой IP видят сайты
ip_lines=""; ips=""
while IFS= read -r url || [ -n "$url" ]; do
  url=$(xargs <<<"$url"); [ -z "$url" ] && continue; case "$url" in \#*) continue ;; esac
  case "$url" in https://*) ;; *) ip_lines+="   • $url — пропущен: разрешены только адреса https://\n"; continue ;; esac
  host=$(sed -E 's#^https?://([^/]+).*#\1#' <<<"$url")
  ip=$(curl -s --proto '=https' --max-time 5 --max-filesize 65536 "$url" | grep -Eo "$IP_RE" | head -1)
  ip_lines+="   • $host — ${ip:-нет ответа}\n"
  [ -n "$ip" ] && ips+="$ip"$'\n'
done < "$SITES"
uniq_ips=$(sort -u <<<"$ips" | sed '/^$/d')
n_ips=$(grep -c . <<<"$uniq_ips")

# 3. Какой DNS-сервер обрабатывает запросы
dns=$(
  { dscacheutil -q host -a name whoami.akamai.net 2>/dev/null | awk '/ip_address/{print $2}'
    dig +short +time=3 +tries=1 TXT o-o.myaddr.l.google.com 2>/dev/null | tr -d '"' | grep -Eo "$IP_RE"
  } | sort -u | sed '/^$/d'
)

# 4. Страна и провайдер
ip_org=""; ip_block=""
for ip in $uniq_ips; do
  IFS='|' read -r c o <<<"$(lookup "$ip")"; ip_org="$o"
  ip_block+="   • $ip — $c, $o\n"
done
dns_block=""; other_orgs=""
for d in $dns; do
  IFS='|' read -r c o <<<"$(lookup "$d")"
  dns_block+="   • $d — $c, $o\n"
  [ -n "$ip_org" ] && [ "$(asn "$o")" != "$(asn "$ip_org")" ] && other_orgs+="$o; "
done

# 5. Итог
if [ "$n_ips" -eq 0 ]; then
  verdict="❌ Ни один сервис не ответил. Проверьте подключение к интернету."
elif [ "$n_ips" -gt 1 ]; then
  verdict="⚠️ Сервисы видят РАЗНЫЕ IP. Похоже, часть трафика идёт мимо VPN."
elif [ "$vpn_ok" -eq 0 ]; then
  verdict="⚠️ VPN-туннель не найден: сайты видят ваш настоящий IP. Если VPN включён в режиме прокси, переключите его в режим TUN («весь трафик»)."
elif [ -z "$dns" ]; then
  verdict="⚠️ IP в порядке, но DNS-сервер определить не удалось."
elif [ -z "$other_orgs" ]; then
  verdict="✅ Всё через VPN: IP и DNS принадлежат одной сети."
else
  verdict="⚠️ DNS-запросы обрабатывает другая компания: ${other_orgs%; }.
Если это ваш домашний провайдер — это утечка DNS. Если это ваш VPN-сервис или публичный DNS (Cloudflare, Google, Quad9) — всё в порядке."
fi

printf "%b" "VPN: $vpn\n\nIP, который видят сайты:\n$ip_lines\nВаш внешний IP:\n${ip_block:-   • не определён\n}\nDNS-серверы:\n${dns_block:-   • не определены\n}\n$verdict\n"
