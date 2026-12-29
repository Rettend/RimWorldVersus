param([string]$GameFolder, [string]$HostAddress, [string]$HomeFolder = "$env:LOCALAPPDATA\VersusPlay",
      [string]$Desktop = [Environment]::GetFolderPath('DesktopDirectory'),
      [string]$StartMenu = [Environment]::GetFolderPath('Programs'), [switch]$Update, [switch]$FromShortcut)
. "$PSScriptRoot\Check.ps1"
. "$PSScriptRoot\Download.ps1"
$root = [IO.Path]::GetFullPath($HomeFolder).TrimEnd('\')
if ($root.Contains('=')) { throw 'Choose a destination without an equals sign.' }
$game = "$root\Game"
$config = "$root\Profile\Config"
$steam = "$root\Steam"
$cache = "$steam\steamapps\workshop\content\294100"
$mark = "$root\.versus-install"
function Test-Ideology($dir) {
    $dlc = "$dir\Data\Ideology"
    return [IO.File]::Exists("$dlc\About\About.xml") -and [IO.File]::Exists("$dlc\Assets.zip") -and [IO.Directory]::Exists("$dlc\Defs")
}
function Check-Game($dir) {
    if (![IO.File]::Exists("$dir\Version.txt")) { throw "No Version.txt in $dir. Choose the folder containing RimWorld.exe." }
    $version = [IO.File]::ReadAllText("$dir\Version.txt").Trim()
    if ($version -notmatch '^1\.7\.5028(?:\.1140)?(?:\s|$)') { throw "Found $version. You need RimWorld 1.7.5028." }
    foreach ($item in 'RimWorld.exe','RimWorld.dll','Assembly-CSharp.dll','Assets.zip') {
        if (![IO.File]::Exists("$dir\$item")) { throw "Missing $item in $dir. Repair or reinstall RimWorld 1.7.5028 for 64-bit Windows." }
    }
    if (!(Test-Ideology $dir)) {
        throw "Ideology is missing from $dir. Install Ideology in the original RimWorld game through GOG or Steam first, then run Setup again."
    }
    foreach ($dlc in 'Core','Royalty','Biotech','Odyssey') {
        if (![IO.File]::Exists("$dir\Data\$dlc\About\About.xml")) { throw "Missing $dlc. Install it in $dir\Data and try again." }
    }
}
function Find-Game {
    $folders = @()
    foreach ($key in 'HKLM:\SOFTWARE\WOW6432Node\GOG.com\Games\1094900565','HKLM:\SOFTWARE\GOG.com\Games\1094900565') {
        $folders += (Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue).path
    }
    $steamRoot = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if ($steamRoot) {
        $folders += "$steamRoot\steamapps\common\RimWorld"
        $libraries = "$steamRoot\steamapps\libraryfolders.vdf"
        if ([IO.File]::Exists($libraries)) {
            foreach ($match in [regex]::Matches([IO.File]::ReadAllText($libraries),'"path"\s+"([^"]+)"')) {
                $folders += $match.Groups[1].Value.Replace('\\','\') + '\steamapps\common\RimWorld'
            }
        }
    }
    $missing = $null
    foreach ($folder in $folders) {
        if (!$folder) { continue }
        try { Check-Game $folder; return (Get-Item -LiteralPath $folder).FullName }
        catch { if ([IO.File]::Exists("$folder\RimWorld.exe") -and !(Test-Ideology $folder)) { $missing = $_ } }
    }
    if ($missing) { throw $missing }
}
function Copy-Tree($from,$to,$options) {
    & robocopy.exe $from $to /E /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP @options
    if ($LASTEXITCODE -ge 8) { throw "Could not copy $from. Check free space and close Versus." }
}
function Check-Links($path) {
    $dir = [IO.DirectoryInfo]$path
    if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $path" }
    foreach ($entry in $dir.EnumerateFileSystemInfos()) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $entry" }
        if ($entry -is [IO.DirectoryInfo]) { Check-Links $entry.FullName }
    }
}
if ($GameFolder) { $GameFolder = (Get-Item -LiteralPath $GameFolder).FullName; Check-Game $GameFolder }
if (Test-Path -LiteralPath $root) {
    if (![IO.File]::Exists($mark) -or [IO.File]::ReadAllText($mark) -ne $root) { throw "This folder already exists: $root. Choose another folder with -HomeFolder." }
    Check-Links $root
}
$version = [IO.File]::ReadAllText("$PSScriptRoot\version.txt").Trim()
$installed = if ([IO.File]::Exists("$root\version.txt")) { [IO.File]::ReadAllText("$root\version.txt").Trim() }
if ($installed -and [version]$installed -gt [version]$version) {
    throw "You already have Versus $installed, and this download is $version. Download the latest release instead."
}
$ready = [IO.File]::Exists("$root\game.ready")
$copyGame = !$ready -or !(Test-Ideology $game) -or [IO.File]::ReadAllText("$root\game.ready") -eq 'adding-ideology'
if ($copyGame) {
    if (!$GameFolder) {
        $GameFolder = Find-Game
        if ($GameFolder) { Write-Host "Found RimWorld in $GameFolder" }
    }
    if (!$GameFolder) {
        $GameFolder = (Read-Host 'Paste the folder containing RimWorld.exe, then press Enter').Trim().Trim('"')
        if (!$GameFolder) { throw 'No folder selected.' }
        $GameFolder = (Get-Item -LiteralPath $GameFolder).FullName
        Check-Game $GameFolder
    }
    if ($root.StartsWith($GameFolder,[StringComparison]::OrdinalIgnoreCase)) { throw 'Choose the original game folder.' }
    if ($ready) {
        Write-Host 'Adding Ideology to the Versus game copy...'
        [IO.File]::WriteAllText("$root\game.ready",'adding-ideology')
        Copy-Tree "$GameFolder\Data\Ideology" "$game\Data\Ideology" @()
    }
}
if (!$ready) {
    Make $root
    [IO.File]::WriteAllText($mark,$root)
    Write-Host 'Copying RimWorld and the four expansions...'
    Make $game
    Get-ChildItem -LiteralPath $GameFolder -File | Where-Object { $_.Name -notmatch '^(unins|goggame|RimBridge)|\.(lnk|cmd|bat|ps1)$' } |
        Copy-Item -Destination $game -Force
    foreach ($part in 'vulkan','Data\Core','Data\Royalty','Data\Ideology','Data\Biotech','Data\Odyssey') {
        if ([IO.Directory]::Exists("$GameFolder\$part")) { Copy-Tree "$GameFolder\$part" "$game\$part" @() }
    }
    Check-Game $game
}
Check-Game $game
if ($copyGame) { [IO.File]::WriteAllText("$root\game.ready",'ok') }
if (![IO.File]::Exists("$config\Mod_Versus_Multiplayer.xml")) {
    while ($true) {
        if (!$PSBoundParameters.ContainsKey('HostAddress')) {
            $HostAddress = Read-Host "Joining a friend? Paste the address they gave you. If you're the host, just press Enter"
        }
        $HostAddress = $HostAddress.Trim()
        if (!$HostAddress -or $HostAddress -match '^[A-Za-z0-9][A-Za-z0-9.-]*(:\d{1,5})?$') { break }
        if ($PSBoundParameters.ContainsKey('HostAddress')) { throw "This isn't a valid address: $HostAddress" }
        Write-Host "That isn't a valid address. It looks like 100.101.102.103:30502."
    }
    if ($HostAddress -and $HostAddress -notmatch ':') { $HostAddress += ':30502' }
}
Make "$game\Mods"
Make $config
$expected = @{}
foreach ($line in [IO.File]::ReadAllLines("$PSScriptRoot\tested.txt")) {
    $key,$value = $line.Split(':')
    $expected[$key] = $value
}
$expected.Versus = [IO.File]::ReadAllText("$PSScriptRoot\Versus.sha256").Trim()
$todo = @()
$downloads = @()
foreach ($mod in $mods) {
    $key = $mod.folder
    if ($key -notmatch '^(\d+|Versus|versus\.local\.vtetextures)$' -or !$expected[$key]) { throw "Unknown mod: $key" }
    $id = if ($key -eq 'versus.local.vtetextures') { '2016436324' } else { $key }
    $target = "$game\Mods\$key"
    try { $actual = Fingerprint $target } catch [System.Management.Automation.RuntimeException] { $actual = 'unreadable' }
    $last = "$root\$id.installed"
    # A new Versus release fetches mods that differ from testing again, so everyone gets the same files.
    $refresh = $Update -or ($installed -ne $version -and [IO.File]::Exists($last))
    $known = !$refresh -and [IO.File]::Exists($last) -and [IO.File]::ReadAllText($last) -eq $actual
    if (($key -eq 'Versus' -or !$Update) -and ($actual -eq $expected[$key] -or ($key -notin 'Versus','versus.local.vtetextures' -and $known))) { continue }
    $todo += $mod
    if ($key -ne 'Versus' -and ($refresh -or ![IO.File]::Exists("$steam\$id.ready") -or ![IO.File]::Exists("$cache\$id\About\About.xml"))) {
        $downloads += $id
    }
}
Download-Mods $downloads
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($mod in $todo) {
    $key = $mod.folder
    Write-Host "Installing $($mod.name)"
    $target = "$game\Mods\$key"
    $temp = "$root\$([guid]::NewGuid())\$key"
    Make $temp
    $id = $key
    if ($key -eq 'Versus') {
        Copy-Tree "$PSScriptRoot\Versus" $temp @()
        if ((Fingerprint $temp) -ne $expected.Versus) { throw 'Versus is damaged. Extract the package again.' }
    } elseif ($key -eq 'versus.local.vtetextures') {
        $id = '2016436324'
        Make "$temp\About"
        Copy-Item -LiteralPath "$PSScriptRoot\TexturesAbout.xml" -Destination "$temp\About\About.xml"
        Copy-Item -LiteralPath "$cache\$id\LICENSE" -Destination $temp
        foreach ($part in 'Textures','1.6\Textures') { Copy-Tree "$cache\$id\$part" "$temp\Textures" @('*.png') }
        foreach ($part in '1.6\Patches','1.6\LoadFolders\ReGrowthCore\Patches') { Copy-Tree "$cache\$id\$part" "$temp\Patches" @('*.xml','/XD','ModSettings') }
        Copy-Item -LiteralPath "$PSScriptRoot\TexturesPatch.xml" -Destination "$temp\Patches\Versus.xml"
    } else {
        $options = @()
        if ($id -eq '2917732219') { $options = @('/XF',"$cache\$id\1.7\Assemblies\0Harmony.dll") }
        if ($id -eq '1414302321') { $options = @('/XF','0Harmony.dll') }
        if ($id -in '3520130671','3609897594') { $options = @('/XF','FloatSubMenu.dll') }
        Copy-Tree "$cache\$id" $temp $options
    }
    if (([xml][IO.File]::ReadAllText("$temp\About\About.xml")).ModMetaData.packageId.Trim() -ne $mod.id) { throw "Wrong package: $($mod.name)" }
    $previous = "$root\$([guid]::NewGuid()).old"
    if ([IO.Directory]::Exists($target)) { [IO.Directory]::Move($target,$previous) }
    [IO.Directory]::Move($temp,$target)
    [IO.Directory]::Delete([IO.Path]::GetDirectoryName($temp))
    [IO.File]::WriteAllText("$root\$id.installed",(Fingerprint $target))
    if ([IO.Directory]::Exists($previous) -and ($Update -or $FromShortcut)) {
        Check-Links $previous
        [IO.Directory]::Delete($previous,$true)
    }
}
Copy-Item -LiteralPath "$PSScriptRoot\ModsConfig.xml" -Destination "$config\ModsConfig.xml" -Force
. "$PSScriptRoot\Settings.ps1"
Copy-Item -LiteralPath "$PSScriptRoot\Play.ps1" -Destination $root -Force
foreach ($folder in $Desktop,$StartMenu) {
    $link = "$folder\RimWorld Versus.lnk"
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
    if ($FromShortcut -and ![IO.File]::Exists($link)) { continue }
    if ([IO.File]::Exists($link) -and $shortcut.TargetPath -ne "$game\RimWorld.exe" -and $shortcut.Arguments -notlike "*`"$root\Play.ps1`"") { throw "Another shortcut already uses $link. Rename it and try again." }
    $shortcut.TargetPath = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $shortcut.WorkingDirectory = $root
    $shortcut.Arguments = "-NoLogo -NoProfile -ExecutionPolicy Bypass -File `"$root\Play.ps1`""
    $shortcut.IconLocation = "$game\RimWorld.exe,0"
    $shortcut.Save()
}
[IO.File]::WriteAllText("$root\version.txt",$version)
$diff = @(foreach ($mod in $mods) {
    $hash = Fingerprint "$game\Mods\$($mod.folder)"
    if ($hash -ne $expected[$mod.folder]) { "$($mod.name): $hash" }
})
if ($diff.Count) {
    Write-Host 'Workshop files differ from testing. A mod may have updated. Compare these with the host before playing:' -ForegroundColor Yellow
    $diff | ForEach-Object { Write-Host $_ }
} else { Write-Host 'Everything matches' -ForegroundColor Green }
