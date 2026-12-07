#!/bin/bash
# Сборка Zamri на macOS (нужны Xcode или Command Line Tools: xcode-select --install).
# Результат: dist/Zamri-macos.zip и dist/Zamri-macos.sha256.txt
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION="$(cat VERSION)"
OUT="dist"
APP="$OUT/Zamri.app"
SDK="$(xcrun --sdk macosx --show-sdk-path)"

rm -rf "$APP" "$OUT/Zamri-macos.zip" "$OUT/Zamri-macos.sha256.txt" "$OUT/bin"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" "$OUT/bin"

# Универсальное приложение: Apple Silicon + Intel
for ARCH in arm64 x86_64; do
  echo "Компилирую для ${ARCH}…"
  xcrun swiftc -O -parse-as-library \
    -sdk "$SDK" -target "$ARCH-apple-macos13.0" \
    app/Sources/*.swift \
    -o "$OUT/bin/Zamri-$ARCH"
done
lipo -create "$OUT/bin/Zamri-arm64" "$OUT/bin/Zamri-x86_64" -output "$APP/Contents/MacOS/Zamri"
rm -rf "$OUT/bin"

sed "s/__VERSION__/$VERSION/g" app/Info.plist > "$APP/Contents/Info.plist"
cp resources/* "$APP/Contents/Resources/"
chmod 755 "$APP/Contents/MacOS/Zamri" "$APP/Contents/Resources/"*.sh

# Подпись без сертификата (ad-hoc): обязательна для запуска на Apple Silicon
codesign --force --deep --sign - "$APP"
codesign --verify --deep --strict "$APP"

(cd "$OUT" && ditto -c -k --keepParent Zamri.app Zamri-macos.zip \
           && shasum -a 256 Zamri-macos.zip > Zamri-macos.sha256.txt)

echo "Готово: $OUT/Zamri-macos.zip ($VERSION)"
cat "$OUT/Zamri-macos.sha256.txt"
