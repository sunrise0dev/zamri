#!/bin/bash
# Собирает архив для GitHub Releases: dist/Zamri-macos.zip
set -euo pipefail
cd "$(dirname "$0")/.."

chmod 755 src/Zamri.app/Contents/MacOS/Zamri src/Zamri.app/Contents/Resources/*.sh
mkdir -p dist
rm -f dist/Zamri-macos.zip dist/Zamri-macos.zip.sha256

if command -v ditto >/dev/null; then
  ditto -c -k --keepParent src/Zamri.app dist/Zamri-macos.zip   # macOS
else
  (cd src && zip -qry ../dist/Zamri-macos.zip Zamri.app)          # Linux
fi
# Контрольная сумма: загрузите её в релиз рядом с архивом
(cd dist && { shasum -a 256 Zamri-macos.zip 2>/dev/null || sha256sum Zamri-macos.zip; } > Zamri-macos.zip.sha256)
echo "Готово: dist/Zamri-macos.zip и dist/Zamri-macos.zip.sha256"
cat dist/Zamri-macos.zip.sha256
