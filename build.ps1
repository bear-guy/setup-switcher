# SetupSwitcher.exe をビルドする (.NET Framework 付属の csc.exe を使用。追加インストール不要)
#   .\build.ps1                 -> SetupSwitcher.exe
#   .\build.ps1 -Out test.exe   -> 別名で出力 (動作中の SetupSwitcher.exe を上書きせずにビルド確認)
param([string]$Out = (Join-Path $PSScriptRoot 'SetupSwitcher.exe'))
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$ico = Join-Path $PSScriptRoot 'tv.ico'
if (-not (Test-Path $ico)) { & (Join-Path $PSScriptRoot 'make-icon.ps1') -Path $ico }

# このフォルダの .cs ファイルをすべてまとめてビルド
$sources = (Get-ChildItem -Path $PSScriptRoot -Filter '*.cs' | Sort-Object Name).FullName
& $csc /nologo /codepage:65001 /target:winexe /optimize+ "/win32icon:$ico" `
    "/out:$Out" /r:System.Windows.Forms.dll /r:System.Drawing.dll $sources
if ($LASTEXITCODE -ne 0) { throw "ビルドに失敗しました" }
"Built: $Out"
