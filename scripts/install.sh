#!/bin/sh
# Установка Zamri одной командой:
#   curl -fsSL https://raw.githubusercontent.com/sunrise0dev/zamri/main/scripts/install.sh | sh
# Скачивает последнюю версию из GitHub Releases, кладёт в «Программы» и запускает.

set -e

REPO="${ZAMRI_REPO:-sunrise0dev/zamri}"
URL="https://github.com/$REPO/releases/latest/download/Zamri-macos.zip"
CURL="curl -fsSL --proto =https --tlsv1.2"

if [ "$(uname)" != "Darwin" ]; then
  echo "Zamri работает только на macOS." >&2
  exit 1
fi

TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT

echo "Скачиваю Zamri…"
$CURL "$URL" -o "$TMP/Zamri-macos.zip"
$CURL "${URL%.zip}.sha256.txt" -o "$TMP/Zamri-macos.sha256.txt"

echo "Проверяю контрольную сумму…"
(cd "$TMP" && shasum -a 256 -c Zamri-macos.sha256.txt) || {
  echo "Ошибка: архив повреждён или подменён. Установка отменена." >&2
  exit 1
}
ditto -x -k "$TMP/Zamri-macos.zip" "$TMP"

DEST="/Applications"
[ -w "$DEST" ] || DEST="$HOME/Applications"
mkdir -p "$DEST"

if [ -d "$DEST/Zamri.app" ]; then
  echo "Обновляю установленную версию…"
  rm -rf "$DEST/Zamri.app"
fi
mv "$TMP/Zamri.app" "$DEST/"

echo "Готово: $DEST/Zamri.app"
open "$DEST/Zamri.app"
