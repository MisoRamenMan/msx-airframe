# ビルド: build\AIRFRAME.BIN (MSX 側), build\AirFrame.exe (Windows アプリ)
#  -Test を付けると、続けてテスト (変換・Z80 エミュレータ・通信) も実行する
param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$asm = Join-Path $PSScriptRoot 'tools\sjasmplus\sjasmplus.exe'
New-Item -ItemType Directory -Force build | Out-Null
& $asm --nologo --msg=war --lst=build/airframe.lst --sym=build/airframe.sym src/airframe.asm
if ($LASTEXITCODE -ne 0) { throw "assemble failed ($LASTEXITCODE)" }

# Windows アプリ (AIRFRAME.BIN を埋め込む)。.NET Framework 4.x 付属の csc を使う
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
& $csc /nologo /codepage:65001 /target:winexe /optimize+ /out:build\AirFrame.exe /win32icon:app\AirFrame.ico `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll `
    /resource:build\AIRFRAME.BIN,AIRFRAME.BIN `
    app\MainForm.cs app\CropView.cs app\MsxConvert.cs app\EseramClient.cs
if ($LASTEXITCODE -ne 0) { throw "AirFrame.exe build failed ($LASTEXITCODE)" }

Get-Item build\AIRFRAME.BIN, build\AirFrame.exe | Select-Object Name, Length | Format-Table -AutoSize

if ($Test) {
    & (Join-Path $PSScriptRoot 'tests\run-tests.ps1')
    if ($LASTEXITCODE -ne 0) { exit 1 }
}
