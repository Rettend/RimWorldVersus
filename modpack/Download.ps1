function Read-Versions {
    $found = @{}
    $file = "$steam\steamapps\workshop\appworkshop_294100.acf"
    if (![IO.File]::Exists($file)) { return $found }
    $text = [regex]::Match([IO.File]::ReadAllText($file),'(?s)"WorkshopItemsInstalled"(.*?)("WorkshopItemDetails"|$)').Groups[1].Value
    foreach ($item in [regex]::Matches($text,'"(\d+)"\s*\{[^{}]*?"manifest"\s+"(\d+)"')) { $found[$item.Groups[1].Value] = $item.Groups[2].Value }
    return $found
}
function Test-Download($id) {
    return [IO.File]::Exists("$steam\$id.ready") -and [IO.File]::ReadAllText("$steam\$id.ready") -eq $versions[$id] -and
        [IO.File]::Exists("$cache\$id\About\About.xml")
}
# Steam's normal download only has the latest version, so older ones are fetched one by one.
function Download-Exact($id) {
    $content = "$steam\steamapps\content\app_294100"
    $version = $versions[$id]
    for ($try=1; $try -le 3; $try++) {
        if ([IO.Directory]::Exists($content)) { Check-Links $content; [IO.Directory]::Delete($content,$true) }
        $log = & $exe +login anonymous +download_depot 294100 294100 $version +quit
        if ("$log" -match "Depot download complete.*manifest $version" -and [IO.File]::Exists("$content\depot_294100\About\About.xml")) {
            if ([IO.Directory]::Exists("$cache\$id")) { Check-Links "$cache\$id"; [IO.Directory]::Delete("$cache\$id",$true) }
            Make $cache
            [IO.Directory]::Move("$content\depot_294100","$cache\$id")
            [IO.File]::WriteAllText("$steam\$id.ready",$version)
            return
        }
        if ($try -lt 3) { Start-Sleep 5 }
    }
    throw "Steam could not download version $version of Workshop item $id. Check your connection and try again."
}
function Download-Mods($ids) {
    $ids = @($ids | Where-Object { !(Test-Download $_) })
    if (!$ids.Count) { return }
    foreach ($id in $ids) { if ($id -notmatch '^\d+$' -or $versions[$id] -notmatch '^\d+$') { throw 'Invalid Workshop number.' } }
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
        $left = $ids
        for ($try=1; $try -le 3 -and $left.Count; $try++) {
            Write-Host "Steam Workshop: $($left.Count) downloads (attempt $try)."
            $lines = @('@ShutdownOnFailedCommand 0','@NoPromptForPassword 1','login anonymous')
            foreach ($id in $left) { $lines += "workshop_download_item 294100 $id validate" }
            Set-Content -LiteralPath "$steam\items.txt" -Encoding ASCII -Value ($lines + 'quit')
            $done = @{}
            & $exe +runscript items.txt | ForEach-Object {
                Write-Host $_
                if ($_ -match 'Success\. Downloaded item (\d+)') { $done[$Matches[1]] = $true }
            }
            $left = @($left | Where-Object { !$done[$_] })
            if ($left.Count -and $try -lt 3) { Start-Sleep 5 }
        }
        $latest = Read-Versions
        foreach ($id in $ids) {
            if ($id -notin $left -and $latest[$id] -eq $versions[$id] -and [IO.File]::Exists("$cache\$id\About\About.xml")) {
                [IO.File]::WriteAllText("$steam\$id.ready",$versions[$id])
            }
        }
        $older = @($ids | Where-Object { !(Test-Download $_) })
        for ($i=0; $i -lt $older.Count; $i++) {
            Write-Host "Getting the tested version of Workshop item $($older[$i]) ($($i+1) of $($older.Count))"
            Download-Exact $older[$i]
        }
    } finally { Pop-Location }
}
