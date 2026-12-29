param([string]$Latest = 'https://api.github.com/repos/Rettend/RimWorldVersus/releases/latest')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$root = $PSScriptRoot
$exe = "$root\Game\RimWorld.exe"
$temp = "$root\Update"
$zip = "$root\Update.zip"
function Clear-Download {
    if ([IO.File]::Exists($zip)) { [IO.File]::Delete($zip) }
    if ([IO.Directory]::Exists($temp)) { [IO.Directory]::Delete($temp,$true) }
}
function Install-Update($release,$version) {
    $asset = @($release.assets | Where-Object { $_.name -eq 'RimWorld-Versus.zip' })[0]
    if (!$asset) { throw 'The release has no download yet.' }
    Write-Host "Updating Versus to $version..."
    Clear-Download
    try {
        (New-Object Net.WebClient).DownloadFile($asset.browser_download_url,$zip)
        $sha = [Security.Cryptography.SHA256]::Create()
        $stream = [IO.File]::OpenRead($zip)
        try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') } finally { $stream.Dispose(); $sha.Dispose() }
        if ("sha256:$hash" -ne $asset.digest) { throw 'The download is damaged.' }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip,$temp)
        & "$PSHOME\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "$temp\RimWorld Versus\Setup.ps1" -HomeFolder $root -FromShortcut
        if ($LASTEXITCODE) { throw 'Setup did not finish. The reason is above.' }
    } finally { Clear-Download }
}
if (!(Get-Process RimWorld* | Where-Object { $_.Path -eq $exe })) {
    Write-Host 'Checking for a new version of Versus...'
    $release = $null
    try {
        $release = Invoke-RestMethod $Latest -TimeoutSec 5 -UserAgent 'RimWorldVersus'
        $version = [version]$release.tag_name.TrimStart('v')
    } catch {
        $release = $null
        Write-Host "Couldn't check for updates. Starting the version you have."
        Start-Sleep 2
    }
    while ($release -and $version -gt [version][IO.File]::ReadAllText("$root\version.txt")) {
        try { Install-Update $release $version }
        catch {
            Write-Host "The update didn't finish. $($_.Exception.Message)" -ForegroundColor Yellow
            if ((Read-Host 'Press Enter to try again, or type P to play without updating') -eq 'p') { break }
        }
    }
}
Write-Host 'Starting RimWorld...'
Start-Process -FilePath $exe -WorkingDirectory "$root\Game" -ArgumentList "-savedatafolder=`"$root\Profile`""
