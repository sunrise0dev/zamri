# Установка Zamri для Windows одной командой (PowerShell):
#   irm https://raw.githubusercontent.com/sunrise0dev/zamri/main/scripts/install.ps1 | iex
# Конкретная версия:
#   $env:ZAMRI_VERSION="v0.2.0-beta"; irm https://raw.githubusercontent.com/sunrise0dev/zamri/main/scripts/install.ps1 | iex

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$repo = "sunrise0dev/zamri"
if ($env:ZAMRI_VERSION) {
    $base = "https://github.com/$repo/releases/download/$($env:ZAMRI_VERSION)"
} else {
    $base = "https://github.com/$repo/releases/latest/download"
}

$dest = Join-Path $env:LOCALAPPDATA "Programs\Zamri"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("zamri-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $tmp | Out-Null

try {
    Write-Host "Скачиваю Zamri..."
    Invoke-WebRequest "$base/Zamri-windows.zip" -OutFile "$tmp\Zamri-windows.zip" -UseBasicParsing
    Invoke-WebRequest "$base/Zamri-windows.sha256.txt" -OutFile "$tmp\Zamri-windows.sha256.txt" -UseBasicParsing

    Write-Host "Проверяю контрольную сумму..."
    $expected = ((Get-Content "$tmp\Zamri-windows.sha256.txt" -Raw).Trim() -split '\s+')[0].ToLower()
    $actual = (Get-FileHash "$tmp\Zamri-windows.zip" -Algorithm SHA256).Hash.ToLower()
    if ($expected -ne $actual) {
        throw "Архив повреждён или подменён. Установка отменена."
    }

    Expand-Archive "$tmp\Zamri-windows.zip" -DestinationPath "$tmp\app" -Force

    # Закрываем запущенную версию (она сама снимет паузу с приложений)
    Get-Process Zamri -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500

    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item "$tmp\app\*" $dest -Recurse -Force

    $exe = Join-Path $dest "Zamri.exe"
    Set-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "Zamri" -Value "`"$exe`""

    Write-Host "Готово: $exe"
    Write-Host "Значок Zamri появится в трее, рядом с часами (иногда он прячется под стрелкой ^)."
    Start-Process $exe
}
finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
