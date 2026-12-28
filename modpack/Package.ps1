param([Parameter(Mandatory=$true)][string]$VersusFolder)
. "$PSScriptRoot\Check.ps1"
$src = (Get-Item -LiteralPath $VersusFolder).FullName
if (([xml][IO.File]::ReadAllText("$src\About\About.xml")).ModMetaData.packageId -ne 'rwmt.multiplayer' -or
    !(Test-Path -LiteralPath "$src\1.7\AssembliesCustom\Multiplayer.dll")) { throw 'Choose the built Versus Multiplayer folder.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$out = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\release'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$mod = "$tmp\mod\Versus"
$pack = "$tmp\pack\RimWorld Versus"
Make $mod
Make $pack
Make $out
try {
    foreach ($part in '1.7','Textures','About','LICENSE','LoadFolders.xml') {
        Copy-Item -LiteralPath "$src\$part" -Destination $mod -Recurse
    }
    if ([IO.Directory]::EnumerateFiles($mod,'*',1) -match 'RimBridge|BridgeTools') { throw 'Unexpected test files.' }
    $digest = Fingerprint $mod
    [IO.Compression.ZipFile]::CreateFromDirectory($mod,"$pack\Versus.zip")
    [IO.File]::WriteAllText("$pack\Versus.sha256",$digest)
    foreach ($file in 'Setup.cmd','Update mods.cmd','Setup.ps1','Check.ps1','Download.ps1','Settings.ps1','README.txt','mods.json','ModsConfig.xml','tested.txt','TexturesAbout.xml') {
        Copy-Item -LiteralPath "$PSScriptRoot\$file" -Destination $pack
    }
    foreach ($zip in @("$tmp\mod","$out\Versus-mod-only.zip"),@("$tmp\pack","$out\RimWorld-Versus-modpack.zip")) {
        if ([IO.File]::Exists($zip[1])) { [IO.File]::Delete($zip[1]) }
        [IO.Compression.ZipFile]::CreateFromDirectory($zip[0],$zip[1])
    }
    Write-Host "Versus $digest"
    Write-Host "Release files: $out"
} finally { [IO.Directory]::Delete($tmp,$true) }
