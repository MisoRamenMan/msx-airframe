# テスト一式: 変換エンジン / MSX 側 (Z80 エミュレータ) / 通信 (模擬サーバー)
#  先に .\build.ps1 を実行しておくこと (.\build.ps1 -Test でまとめて実行できる)
#  見比べ用の画像: build\conv-*.png (変換結果), build\emu-*.png (エミュレータで表示した画面)
param([string[]]$Images)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$failed = @()

Write-Host '=== 変換エンジン' -ForegroundColor Cyan
& $csc /nologo /codepage:65001 /optimize+ /out:build\ConvTest.exe /r:System.Drawing.dll app\MsxConvert.cs tests\ConvTest.cs
if ($LASTEXITCODE -ne 0) { throw 'ConvTest.exe build failed' }
& .\build\ConvTest.exe build @Images
if ($LASTEXITCODE -ne 0) { $failed += '変換エンジン' }

Write-Host '=== MSX 側 (Z80 エミュレータ)' -ForegroundColor Cyan
& $csc /nologo /codepage:65001 /optimize+ /nowarn:675 /main:Emu /out:build\Emu.exe /r:System.Drawing.dll tests\Z80.cs tests\Emu.cs tests\ConvTest.cs app\MsxConvert.cs
if ($LASTEXITCODE -ne 0) { throw 'Emu.exe build failed' }
& .\build\Emu.exe build\AIRFRAME.BIN build
if ($LASTEXITCODE -ne 0) { $failed += 'MSX 側' }

Write-Host '=== 通信 (模擬サーバー)' -ForegroundColor Cyan
powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-client.ps1')
if ($LASTEXITCODE -ne 0) { $failed += '通信' }

if ($failed.Count -gt 0) { Write-Host ('失敗: ' + ($failed -join ', ')) -ForegroundColor Red; exit 1 }
Write-Host 'すべてのテストに通りました' -ForegroundColor Green
