# ESERAMair REST API (/fat/...) の簡易モック。テスト専用。
# GET /__dump で中身を JSON で返し、GET /__quit で終了する。
param([int]$Port = 18080)
$ErrorActionPreference = 'Stop'
$files = @{}
$log = New-Object System.Collections.Generic.List[string]
$l = New-Object Net.HttpListener
$l.Prefixes.Add("http://localhost:$Port/")
$l.Start()
try {
    while ($true) {
        $ctx = $l.GetContext()
        $req = $ctx.Request; $res = $ctx.Response
        $path = [Uri]::UnescapeDataString($req.Url.AbsolutePath)
        $body = $null
        if ($req.HasEntityBody) { $ms = New-Object IO.MemoryStream; $req.InputStream.CopyTo($ms); $body = $ms.ToArray() }
        $log.Add("$($req.HttpMethod) $($req.Url.PathAndQuery) expect=$($req.Headers['Expect']) len=$($req.ContentLength64)")
        $code = 200; $out = '{"result":"ok"}'; $bin = $null
        if ($path -eq '/__quit') { $res.Close(); break }
        elseif ($path -eq '/__dump') {
            $o = @{ log = $log; files = @{} }
            foreach ($k in $files.Keys) { $o.files[$k] = [Convert]::ToBase64String($files[$k]) }
            $out = $o | ConvertTo-Json -Depth 4
        }
        elseif ($path -eq '/fat/status') { $used = 0; foreach ($v in $files.Values) { $used += $v.Length }; $out = '{"driver":true,"mountable":true,"total_size":917504,"free_size":' + (917504 - $used) + ',"fat_type":"FAT12"}' }
        elseif ($path -eq '/fat/files' -and $req.HttpMethod -eq 'GET') {
            $arr = @($files.Keys | ForEach-Object { @{ name = $_; size = $files[$_].Length; date = '2026/11/28 12:00:00'; type = 'file' } })
            $out = if ($arr.Count -eq 0) { '[]' } else { ConvertTo-Json -InputObject $arr -Depth 3 }
        }
        elseif ($path -like '/fat/files/*') {
            $name = $path.Substring(11).ToUpper()
            switch ($req.HttpMethod) {
                'GET' {
                    if (-not $files.ContainsKey($name)) { $code = 404; $out = '{"error":"not_found"}' }
                    elseif ($req.QueryString['stat'] -eq 'true') { $out = (@{ name = $name; size = $files[$name].Length; type = 'file' } | ConvertTo-Json) }
                    else { $bin = $files[$name] }
                }
                'POST' {
                    if ($req.ContentLength64 -lt 0) { $code = 400; $out = '{"error":"no_length"}' }
                    elseif ($req.ContentLength64 -gt 917504 - ($files.Values | ForEach-Object { $_.Length } | Measure-Object -Sum).Sum) { $code = 500; $out = '{"error":"write_failed"}' }
                    else { $files[$name] = if ($body) { $body } else { [byte[]]@() }; $out = (@{ result = 'ok'; name = $name; size = $files[$name].Length; type = 'file' } | ConvertTo-Json -Compress) }
                }
                'DELETE' { if ($files.Remove($name) -eq $null -and -not $files.ContainsKey($name)) { } ; $out = '{"result":"ok"}' }
            }
        }
        else { $code = 404; $out = '{"error":"no_endpoint"}' }
        $res.StatusCode = $code
        if ($null -eq $bin) { $bin = [Text.Encoding]::UTF8.GetBytes($out); $res.ContentType = 'application/json' }
        $res.ContentLength64 = $bin.Length
        $res.OutputStream.Write($bin, 0, $bin.Length)
        $res.Close()
    }
} finally { $l.Stop() }
