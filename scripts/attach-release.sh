#!/bin/bash
# Прикрепляет файлы к релизу текущего тега (используется в GitHub Actions).
# Теги с дефисом (v0.2.0-beta) публикуются как предварительные и не становятся «последней версией».
set -euo pipefail

TAG="${GITHUB_REF_NAME:?}"

# Тег релиза должен совпадать с файлом VERSION (v0.3.0 или v0.3.0-beta ↔ 0.3.0),
# иначе приложение будет бесконечно предлагать обновиться на саму себя
VERSION="$(tr -d '[:space:]' < VERSION)"
TAG_VERSION="${TAG#v}"; TAG_VERSION="${TAG_VERSION%%-*}"
if [ "$TAG_VERSION" != "$VERSION" ]; then
  echo "::error::Тег $TAG не совпадает с версией $VERSION в файле VERSION. Исправьте VERSION и пересоберите."
  exit 1
fi
EXTRA=()
case "$TAG" in *-*) EXTRA=(--prerelease --latest=false) ;; esac

if ! gh release view "$TAG" >/dev/null 2>&1; then
  # Обе сборки (macOS и Windows) могут прийти одновременно — вторая просто прикрепит свои файлы
  gh release create "$TAG" --title "$TAG" --notes "Zamri $TAG" "${EXTRA[@]}" || true
fi
gh release upload "$TAG" "$@" --clobber
