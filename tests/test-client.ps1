# AirFrame.exe の通信処理 (EseramClient) を ESERAMair の模擬サーバー相手に確かめる
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$port = 18082
[void][Reflection.Assembly]::LoadFile((Join-Path $root 'build\AirFrame.exe'))

$fail = 0
function Check([bool]$cond, [string]$msg) { if ($cond) { Write-Host "  ok   $msg" } else { Write-Host "  FAIL $msg" -ForegroundColor Red; $script:fail++ } }

Write-Host '--- EseramClient (模擬サーバー)'
$job = Start-Job -FilePath (Join-Path $PSScriptRoot 'mock-eseram.ps1') -ArgumentList $port
Start-Sleep -Seconds 2
try {
    $c = New-Object EseramClient "localhost:$port"
    Check ((New-Object EseramClient '192.168.1.50').BaseUrl -eq 'http://192.168.1.50:8080') '既定のポート 8080'
    Check (-not $c.GetMsxInfo().Known) 'AIRFRAME.STS がなければ「まだ起動していない」'

    $afi = New-Object byte[] (48 + 54272)
    $n1 = $c.Show($afi); $n2 = $c.Show($afi); $n3 = $c.Show($afi)
    Check ($n1 -eq 'AF0001.AFI' -and $n3 -eq 'AF0003.AFI') "ファイル名 $n1 $n2 $n3"
    $files = $c.ListFiles()
    Check (($files -contains 'AF0002.AFI') -and ($files -contains 'AF0003.AFI') -and -not ($files -contains 'AF0001.AFI')) "古い画像を消す (表示中の 1 枚は残す): $($files -join ',')"
    Check ([Text.Encoding]::ASCII.GetString($c.GetFile('AIRFRAME.REQ')) -eq "AIRFRAME 3 SHOW AF0003.AFI`r`n") 'AIRFRAME.REQ の書式'
    $r = $c.GetRequest()
    Check ($r.Seq -eq 3 -and $r.File -eq 'AF0003.AFI') "GetRequest: $($r.Seq) $($r.File)"

    # 空きが少ないとき: 表示中の分も消して入れる / それでも足りなければ書かない
    $big = New-Object byte[] (780 * 1024)   # 模擬サーバーは 896KB。AF0002+AF0003 は入り、AF0003 を残すと次が入らない大きさ
    $c.PutFile('FILLER.DAT', $big)
    $n4 = $c.Show($afi)
    $files = $c.ListFiles()
    Check ($n4 -eq 'AF0004.AFI' -and -not ($files -contains 'AF0003.AFI')) "空きが足りなければ表示中の分も消す: $($files -join ',')"
    $c.PutFile('FILLER2.DAT', (New-Object byte[] (50 * 1024)))
    $err = $null
    try { [void]$c.Show($afi) } catch { $err = $_.Exception.Message }
    Check ($err -match '空き容量') "それでも足りなければ書き込まない: $err"
    Check ([Text.Encoding]::ASCII.GetString($c.GetFile('AIRFRAME.REQ')) -match 'AF0004') '依頼は書き換えていない'
    Check ($c.FileExists('AF0004.AFI')) '入らないときは表示中の画像を消さない'
    $c.DeleteFile('FILLER.DAT'); $c.DeleteFile('FILLER2.DAT')

    # MSX 側の準備
    $bin = [IO.File]::ReadAllBytes((Join-Path $root 'build\AIRFRAME.BIN'))
    Check ($c.AutoexecState() -eq 'none') 'AUTOEXEC.BAS なし'
    Check ($null -eq $c.Setup($bin)) '準備 (バックアップなし)'
    Check ($c.AutoexecState() -eq 'ours') 'AUTOEXEC.BAS はこのアプリのもの'
    $auto = [Text.Encoding]::ASCII.GetString($c.GetFile('AUTOEXEC.BAS'))
    Check ($auto.StartsWith("10 CLEAR 200,&HA000`r`n20 BLOAD `"AIRFRAME.BIN`"") -and $auto.EndsWith([string][char]0x1A)) 'AUTOEXEC.BAS の中身'
    Check ($c.GetFile('AIRFRAME.BIN').Length -eq $bin.Length) 'AIRFRAME.BIN を書いた'
    $c.PutFile('AUTOEXEC.BAS', [Text.Encoding]::ASCII.GetBytes("10 BLOAD `"OTHER.BIN`"`r`n"))
    Check ($c.Setup($bin) -eq 'AUTOEXEC.BAK') 'ほかのアプリの AUTOEXEC.BAS は AUTOEXEC.BAK に残す'
    Check ([Text.Encoding]::ASCII.GetString($c.GetFile('AUTOEXEC.BAK')) -match 'OTHER') 'AUTOEXEC.BAK の中身'
    $c.PutFile('AUTOEXEC.BAS', [Text.Encoding]::ASCII.GetBytes("10 PRINT 1`r`n"))
    Check ($null -eq $c.Setup($bin) -and ([Text.Encoding]::ASCII.GetString($c.GetFile('AUTOEXEC.BAK')) -match 'OTHER')) 'AUTOEXEC.BAK が既にあれば上書きしない'

    # AirDesk のランチャーがあれば AUTOEXEC.BAS に触らずランチャーに登録する
    $sj = [Text.Encoding]::GetEncoding(932)
    $c.PutFile('AUTOEXEC.BAS', [Text.Encoding]::ASCII.GetBytes("10 RUN `"AIRDESK.BAS`"`r`n"))
    $c.PutFile('AIRDESK.CAT', $sj.GetBytes("AIRDESK1`r`nKEYCHK`r`n3`r`nKEYCHK,KEY`r`n"))
    Check ($c.AutoexecState() -eq 'shelf-new') 'ランチャーはあるが未登録'
    Check ($c.Setup($bin) -eq 'SHELF') 'ランチャーに登録する'
    Check ($c.AutoexecState() -eq 'shelf') 'ランチャーに登録済み'
    Check ([Text.Encoding]::ASCII.GetString($c.GetFile('AUTOEXEC.BAS')) -eq "10 RUN `"AIRDESK.BAS`"`r`n") 'ランチャー: AUTOEXEC.BAS はそのまま'
    Check ([Text.Encoding]::ASCII.GetString($c.GetFile('AIRFRAME.APP')) -eq "10 CLEAR 200,&HA000:BLOAD`"AIRFRAME.BIN`":DEFUSR=&HA000:A=USR(0)`r`n20 ON ERROR GOTO 30:OPEN `"AIRDESK.MEM`" FOR INPUT AS #1:INPUT #1,H!:CLOSE #1:CLEAR 200,H!:RUN `"AIRDESK.BAS`"`r`n30 RUN `"AIRDESK.BAS`"`r`n" + [char]0x1A) 'ランチャー: AIRFRAME.APP (終わるとランチャーに戻る)'
    Check ($sj.GetString($c.GetFile('AIRDESK.CAT')) -eq "AIRDESK1`r`nKEYCHK`r`n3`r`nKEYCHK,KEY`r`nAIRFRAME,AirFrame  ｲﾗｽﾄ ﾋﾞｭｰﾜ`r`n") 'ランチャー: 一覧に追加'
    $c.PutFile('AIRDESK.CAT', $sj.GetBytes("AIRDESK1`r`nAIRFRAME`r`n5`r`nAIRFRAME,My Frame`r`n"))
    [void]$c.Setup($bin)
    Check ($sj.GetString($c.GetFile('AIRDESK.CAT')) -eq "AIRDESK1`r`nAIRFRAME`r`n5`r`nAIRFRAME,My Frame`r`n") 'ランチャー: 登録済みならタイトルと自動起動はそのまま'
    $c.DeleteFile('AIRDESK.CAT'); $c.DeleteFile('AIRFRAME.APP')
    Check ($c.AutoexecState() -eq 'other') 'ランチャーがなくなれば今までどおり'

    # MSX の機種
    $c.PutFile('AIRFRAME.STS', [Text.Encoding]::ASCII.GetBytes("AIRFRAME 1 V9958 128K`r`n"))
    $i = $c.GetMsxInfo()
    Check ($i.Known -and $i.Msx2Plus) "MSX2+: $($i.Describe())"
    $c.PutFile('AIRFRAME.STS', [Text.Encoding]::ASCII.GetBytes("AIRFRAME 1 V9938 128K`r`n"))
    $i = $c.GetMsxInfo()
    Check ($i.Known -and -not $i.Msx2Plus) "MSX2: $($i.Describe())"

    # 送ったファイルを MSX 側と同じ規則で読めるか (実際の変換結果で)
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object Drawing.Bitmap 320, 240
    $g = [Drawing.Graphics]::FromImage($bmp); $g.Clear([Drawing.Color]::SkyBlue); $g.FillEllipse([Drawing.Brushes]::Orange, 80, 40, 160, 160); $g.Dispose()
    $opt = New-Object ConvertOptions; $opt.Mode = [MsxMode]::Screen10
    $img = [MsxConvert]::Convert($bmp, (New-Object Drawing.RectangleF 0, 0, 320, 232), $opt)
    $name = $c.Show($img.ToAfi())
    $back = [MsxImage]::FromAfi($c.GetFile($name))
    Check ($back.Mode -eq [MsxMode]::Screen10 -and [MsxImage]::Checksum($back.Data) -eq [MsxImage]::Checksum($img.Data)) "送った $name を読み戻せる"
    $log = (Invoke-RestMethod "http://localhost:$port/__dump").log
    Check (-not ($log -match 'expect=100-continue')) 'Expect: 100-continue を送らない'
}
finally {
    try { Invoke-RestMethod "http://localhost:$port/__quit" | Out-Null } catch { }
    Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue
}
if ($fail -gt 0) { Write-Host "$fail 件失敗" -ForegroundColor Red; exit 1 }
Write-Host 'client tests passed' -ForegroundColor Green
