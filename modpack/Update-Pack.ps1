# Moves the pack to the latest Workshop versions. Run Setup with -Record afterwards, then test before releasing.
. "$PSScriptRoot\Check.ps1"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$form = @{ itemcount = $mods.Count }
$numbers = @($mods | ForEach-Object { if ($_.folder -eq 'versus.local.vtetextures') { '2016436324' } else { $_.folder } } | Where-Object { $_ -match '^\d+$' })
$form.itemcount = $numbers.Count
for ($i=0; $i -lt $numbers.Count; $i++) { $form["publishedfileids[$i]"] = $numbers[$i] }
$reply = Invoke-RestMethod 'https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/' -Method Post -Body $form -TimeoutSec 60
$json = [IO.File]::ReadAllText("$PSScriptRoot\mods.json")
$tested = [IO.File]::ReadAllText("$PSScriptRoot\tested.txt")
foreach ($item in $reply.response.publishedfiledetails) {
    $id = $item.publishedfileid
    $folder = if ($id -eq '2016436324') { 'versus.local.vtetextures' } else { $id }
    $mod = $mods | Where-Object { $_.folder -eq $folder }
    if ($item.result -ne 1) { Write-Host "$($mod.name) is no longer on the Workshop. Keeping the tested version." -ForegroundColor Yellow; continue }
    if ($item.hcontent_file -eq $mod.version) { continue }
    Write-Host "$($mod.name): new version"
    $json = $json.Replace("`"version`": `"$($mod.version)`"","`"version`": `"$($item.hcontent_file)`"")
    $tested = [regex]::Replace($tested,"(?m)^$([regex]::Escape($folder)):[^\r\n]*","${folder}:pending")
}
[IO.File]::WriteAllText("$PSScriptRoot\mods.json",$json)
[IO.File]::WriteAllText("$PSScriptRoot\tested.txt",$tested)
