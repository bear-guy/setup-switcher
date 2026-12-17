# TvToggle.exe をビルドする (.NET Framework 付属の csc.exe を使用。追加インストール不要)
#   .\build.ps1                 -> TvToggle.exe
#   .\build.ps1 -Out test.exe   -> 別名で出力 (動作中の TvToggle.exe を上書きせずにビルド確認)
param([string]$Out = (Join-Path $PSScriptRoot 'TvToggle.exe'))
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$ico = Join-Path $PSScriptRoot 'tv.ico'
if (-not (Test-Path $ico)) { & (Join-Path $PSScriptRoot 'make-icon.ps1') -Path $ico }

& $csc /nologo /codepage:65001 /target:winexe /optimize+ "/win32icon:$ico" `
    "/out:$Out" /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    (Join-Path $PSScriptRoot 'TvToggle.cs') (Join-Path $PSScriptRoot 'AudioKeepAlive.cs')
if ($LASTEXITCODE -ne 0) { throw "ビルドに失敗しました" }
"Built: $Out"
