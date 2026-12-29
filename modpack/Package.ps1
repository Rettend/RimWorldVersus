param([Parameter(Mandatory=$true)][string]$VersusFolder,
      [Parameter(Mandatory=$true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version, [switch]$Untested)
. "$PSScriptRoot\Check.ps1"
if (!$Untested -and [IO.File]::ReadAllText("$PSScriptRoot\tested.txt") -match ':pending') { throw 'tested.txt has untested mod versions. See the README.' }
$src = (Get-Item -LiteralPath $VersusFolder).FullName
if (([xml][IO.File]::ReadAllText("$src\About\About.xml")).ModMetaData.packageId -ne 'rwmt.multiplayer' -or
    !(Test-Path -LiteralPath "$src\1.7\AssembliesCustom\Multiplayer.dll")) { throw 'Choose the built Versus Multiplayer folder.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$out = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\release'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$pack = "$tmp\RimWorld Versus"
$mod = "$pack\Versus"
Make $mod
Make $out
try {
    foreach ($part in '1.7','Textures','About','LICENSE','LoadFolders.xml') {
        Copy-Item -LiteralPath "$src\$part" -Destination $mod -Recurse
    }
    if ([IO.Directory]::EnumerateFiles($mod,'*',1) -match 'RimBridge|BridgeTools') { throw 'Unexpected test files.' }
    $digest = Fingerprint $mod
    [IO.File]::WriteAllText("$pack\Versus.sha256",$digest)
    [IO.File]::WriteAllText("$pack\version.txt",$Version)
    foreach ($file in 'Setup.cmd','Setup.ps1','Play.ps1','Check.ps1','Download.ps1','Settings.ps1','README.txt','mods.json','ModsConfig.xml','tested.txt','TexturesAbout.xml','TexturesPatch.xml','XmlExtensions.xml') {
        Copy-Item -LiteralPath "$PSScriptRoot\$file" -Destination $pack
    }
    $zip = "$out\RimWorld-Versus.zip"
    if ([IO.File]::Exists($zip)) { [IO.File]::Delete($zip) }
    [IO.Compression.ZipFile]::CreateFromDirectory($tmp,$zip)
    Write-Host "Versus $digest"
    Write-Host "Release file: $zip"
} finally { [IO.Directory]::Delete($tmp,$true) }
