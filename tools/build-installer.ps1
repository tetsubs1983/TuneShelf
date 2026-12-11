# TuneShelf のインストーラーをビルドする
#   1. 単体版 EXE (ランタイム同梱) を dist\ に publish
#   2. Inno Setup 6 (ISCC.exe) で dist\installer\TuneShelf-<版>-Setup.exe を作成
param([switch]$SkipPublish)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent

$csproj = [xml](Get-Content "$root\src\Gui\TuneShelf.Gui.csproj" -Raw)
$version = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "TuneShelf.Gui.csproj に <Version> がありません" }

if (-not $SkipPublish) {
    dotnet publish "$root\src\Gui" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "$root\dist"
    if ($LASTEXITCODE -ne 0) { throw "publish に失敗しました" }
}

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 が見つかりません (https://jrsoftware.org/isinfo.php)" }

& $iscc "/DAppVersion=$version" "$root\installer\TuneShelf.iss"
if ($LASTEXITCODE -ne 0) { throw "インストーラーのビルドに失敗しました" }
Get-Item "$root\dist\installer\TuneShelf-$version-Setup.exe"
