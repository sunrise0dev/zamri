#!/bin/bash
# Zamri — фоновый агент.
# Следит за VPN и ставит выбранные приложения на паузу (SIGSTOP), когда VPN пропадает,
# и снимает с паузы (SIGCONT), когда VPN возвращается. Работает с правами пользователя.
# Совместимо с системным bash 3.2 в macOS.

DIR="$HOME/Library/Application Support/Zamri"
APPS="$DIR/apps.txt"        # пути к выбранным .app, по одному на строку
ENABLED="$DIR/enabled"      # если файл есть — защита включена
STATE="$DIR/state"          # текущее состояние для окна приложения
mkdir -p "$DIR"

frozen=0
last_stop=-1

vpn_iface() { route -n get 1.1.1.1 2>/dev/null | awk '/interface:/{print $2}'; }

is_tunnel() {
  case "$1" in
    utun*|ipsec*|ppp*|tun*|tap*|wg*) return 0 ;;
    *) return 1 ;;
  esac
}

# PID всех процессов выбранных приложений и всех их потомков
# (helper-процессы, терминалы, git, curl и т.д., запущенные приложением)
target_pids() {
  [ -s "$APPS" ] || return 0
  ps -A -o pid=,ppid=,command= | awk -v list="$APPS" -v self="$$" '
    BEGIN {
      while ((getline l < list) > 0) if (l != "" && l !~ /^#/) apps[++n] = l "/"
    }
    {
      pid = $1; ppid = $2; $1 = ""; $2 = ""; cmd = substr($0, 3)
      parent[pid] = ppid
      # только процессы, запущенные из самого .app: команда начинается с его пути
      # или это интерпретатор (bash, python…), которому передан скрипт из .app
      for (i = 1; i <= n; i++) {
        pos = index(cmd, " " apps[i])
        if (index(cmd, apps[i]) == 1 || (pos > 0 && substr(cmd, 1, pos - 1) !~ / /)) { mark[pid] = 1; break }
      }
    }
    END {
      changed = 1
      while (changed) {
        changed = 0
        for (p in parent) if (!(p in mark) && (parent[p] in mark)) { mark[p] = 1; changed = 1 }
      }
      for (p in mark) if (p != self) print p
    }'
}

signal_apps() {   # STOP или CONT
  local pids
  pids=$(target_pids)
  [ -n "$pids" ] && kill -"$1" $pids 2>/dev/null
  return 0
}

notify() {
  osascript -e "display notification \"$1\" with title \"Zamri\"" >/dev/null 2>&1 &
}

write_state() {
  printf 'vpn=%s\nifc=%s\nfrozen=%s\nupdated=%s\n' "$1" "$2" "$frozen" "$(date +%s)" > "$STATE.tmp" \
    && mv "$STATE.tmp" "$STATE"
}

# При остановке агента (выход, удаление) — обязательно разморозить
trap 'signal_apps CONT; frozen=0; write_state stopped ""; exit 0' INT TERM HUP

tick() {
  local ifc vpn
  ifc=$(vpn_iface)
  if is_tunnel "$ifc"; then vpn=up; else vpn=down; fi

  if [ -f "$ENABLED" ] && [ "$vpn" = down ]; then
    # Раз в секунду повторяем паузу: ловим процессы, запущенные уже после обрыва
    if [ "$frozen" -eq 0 ] || [ "$SECONDS" -ne "$last_stop" ]; then
      signal_apps STOP
      last_stop=$SECONDS
    fi
    if [ "$frozen" -eq 0 ]; then
      frozen=1
      notify "VPN пропал — приложения на паузе"
    fi
  elif [ "$frozen" -eq 1 ]; then
    signal_apps CONT
    frozen=0
    if [ "$vpn" = up ]; then
      notify "VPN вернулся — приложения работают дальше"
    else
      notify "Защита на паузе — приложения разморожены"
    fi
  fi
  write_state "$vpn" "$ifc"
}

# При старте снимаем паузу со всего: если агент перезапустился, пока приложения
# были заморожены, они не должны остаться замороженными навсегда. Дальше tick решит сам.
signal_apps CONT

# Проверяем сразу при любом изменении маршрутов (route monitor) и раз в секунду на всякий случай
while true; do
  tick
  read -r -t 1 _ <&3
  rc=$?
  if [ $rc -ne 0 ] && [ $rc -le 128 ]; then
    # монитор маршрутов завершился — перезапускаем его
    exec 3<&-
    exec 3< <(route -n monitor 2>/dev/null)
    sleep 1
  fi
done 3< <(route -n monitor 2>/dev/null)
