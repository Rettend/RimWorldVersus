function Download-Mods($ids) {
    if (!$ids.Count) { return }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $exe = "$steam\steamcmd.exe"
    if (!(Test-Path -LiteralPath $exe)) {
        Make $steam
        for ($i=1; $i -le 3; $i++) {
            try {
                (New-Object Net.WebClient).DownloadFile('https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip', "$steam\steamcmd.zip")
                $zip = [IO.Compression.ZipFile]::OpenRead("$steam\steamcmd.zip")
                try { [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('steamcmd.exe'),"$steam\steamcmd.tmp",$true) }
                finally { $zip.Dispose() }
                [IO.File]::Move("$steam\steamcmd.tmp",$exe)
                break
            } catch { if ($i -eq 3) { throw }; Start-Sleep 4 }
        }
    }
    Push-Location -LiteralPath $steam
    try {
        for ($try=1; $try -le 4; $try++) {
            Write-Host "Steam Workshop: $($ids.Count) downloads (attempt $try)."
            $lines = @('@ShutdownOnFailedCommand 0','@NoPromptForPassword 1','login anonymous')
            foreach ($id in $ids) {
                if ($id -notmatch '^\d+$') { throw 'Invalid Workshop number.' }
                $lines += "workshop_download_item 294100 $id validate"
            }
            Set-Content -LiteralPath "$steam\items.txt" -Encoding ASCII -Value ($lines + 'quit')
            $done = @{}
            & $exe +runscript items.txt | ForEach-Object {
                Write-Host $_
                if ($_ -match 'Success\. Downloaded item (\d+)') {
                    $n = $Matches[1]
                    if (Test-Path -LiteralPath "$cache\$n\About\About.xml") {
                        $done[$n] = $true
                        [IO.File]::WriteAllText("$steam\$n.ready",'ok')
                    }
                }
            }
            $ids = @($ids | Where-Object { !$done[$_] })
            if (!$ids.Count) { return }
            if ($try -lt 4) { Start-Sleep 5 }
        }
        throw "Steam could not finish these Workshop items: $ids. Check your connection and run Setup again."
    } finally { Pop-Location }
}