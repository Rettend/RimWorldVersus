param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$RimWorldDir,
    [string]$HarmonyAssemblyPath,
    [string]$PrepatcherApiPath,
    [string]$DotnetPath,
    [switch]$UpdateLockFile,
    [switch]$Rebuild,
    [switch]$Baseline
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$baseCommit = '4a3be276bbf90cc597abfa5b299935ca8eeeb285'
$sourceRoot = $root
$kind = if ($Baseline) { 'baseline' } else { 'local' }
$stage = Join-Path $root "artifacts/$kind-mod/Multiplayer"
$payload = Join-Path $stage '1.6'
$log = Join-Path $root "artifacts/logs/build-$kind.log"
New-Item -ItemType Directory -Path (Split-Path $log -Parent) -Force | Out-Null
Set-Content $log ''

function Invoke-Checked([string]$FilePath, [string[]]$Arguments) {
    & $FilePath @Arguments >> $log 2>&1
    if ($LASTEXITCODE -ne 0) {
        Get-Content $log -Tail 20 | Write-Host
        throw "$FilePath failed with exit code $LASTEXITCODE. Full log: $log"
    }
}

function Get-FileSetHash([System.IO.FileInfo[]]$Files, [string]$BaseDirectory) {
    $lines = $Files | Sort-Object FullName | ForEach-Object {
        [System.IO.Path]::GetRelativePath($BaseDirectory, $_.FullName).Replace('\', '/') +
            ' ' + (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        [System.BitConverter]::ToString($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes(($lines -join "`n")))).Replace('-', '')
    } finally { $sha.Dispose() }
}

if (!$DotnetPath) {
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    $DotnetPath = if ($command) { $command.Source } else { Join-Path $HOME '.dotnet/dotnet.exe' }
}
if (!(Test-Path -LiteralPath $DotnetPath)) {
    throw 'Install .NET SDK 10.0.402 or pass -DotnetPath.'
}

$properties = @(
    '-p:UseLocalGameReferences=true',
    '-p:Deterministic=true',
    "-p:ModOutputPath=$payload"
)
foreach ($name in @('RimWorldDir', 'HarmonyAssemblyPath', 'PrepatcherApiPath')) {
    $value = Get-Variable -Name $name -ValueOnly
    if ($value) { $properties += "-p:$name=$value" }
}

Push-Location $root
try {
    $sdk = & $DotnetPath --version
    if ($LASTEXITCODE -ne 0 -or $sdk.Trim() -ne '10.0.402') {
        throw 'This checkout requires .NET SDK 10.0.402 (see global.json).'
    }

    $languageHead = & git -C Languages rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $languageHead.Trim() -ne '8bfffb77a14dbe77c4240fad7291ed2d32dc3572' -or
        !(Test-Path 'Languages/English')) {
        throw 'Initialize the pinned Languages submodule with git submodule update --init --recursive.'
    }

    if ($Baseline) {
        $sourceRoot = Join-Path $root 'artifacts/baseline-source'
        $marker = Join-Path $sourceRoot 'baseline-commit.txt'
        if (!(Test-Path $sourceRoot)) {
            $archive = Join-Path $root 'artifacts/baseline-source.zip'
            Invoke-Checked 'git' @('archive', '--format=zip', '-o', $archive, $baseCommit, 'Source')
            Expand-Archive -LiteralPath $archive -DestinationPath $sourceRoot
            Set-Content $marker $baseCommit
        } elseif (!(Test-Path $marker) -or (Get-Content $marker -Raw).Trim() -ne $baseCommit) {
            throw "Unrecognized baseline directory: $sourceRoot"
        }
        $entries = & git ls-tree -r $baseCommit Source
        if ($LASTEXITCODE -ne 0) { throw 'Could not read the baseline source tree.' }
        $sha = [System.Security.Cryptography.IncrementalHash]::CreateHash([System.Security.Cryptography.HashAlgorithmName]::SHA1)
        try {
            foreach ($entry in $entries) {
                if ($entry -notmatch '^\d+ blob ([0-9a-f]{40})\t(.+)$') { continue }
                $expected = $Matches[1]
                $relative = $Matches[2]
                $bytes = [System.IO.File]::ReadAllBytes((Join-Path $sourceRoot $relative))
                $sha.AppendData([System.Text.Encoding]::UTF8.GetBytes("blob $($bytes.Length)`0"))
                $sha.AppendData($bytes)
                $actual = [System.BitConverter]::ToString($sha.GetHashAndReset()).Replace('-', '').ToLowerInvariant()
                if ($actual -ne $expected) { throw "Baseline snapshot differs from the base commit: $relative" }
            }
        } finally { $sha.Dispose() }
        foreach ($relative in @('Source/Client/packages.lock.json', 'Source/Common/packages.lock.json', 'Source/MultiplayerLoader/packages.lock.json')) {
            $lock = Join-Path $root $relative
            if (Test-Path $lock) { Copy-Item $lock (Join-Path $sourceRoot $relative) -Force }
        }
    }
    $project = Join-Path $sourceRoot 'Source/Client/Multiplayer.csproj'

    $restore = @('restore', $project, '--nologo') + $properties
    $lockFiles = @('Source/Client/packages.lock.json', 'Source/Common/packages.lock.json', 'Source/MultiplayerLoader/packages.lock.json') |
        ForEach-Object { Join-Path $sourceRoot $_ }
    $missingLock = @($lockFiles | Where-Object { !(Test-Path $_) }).Count -ne 0
    if ($UpdateLockFile -or $missingLock) {
        $restore += '--use-lock-file'
        if ($UpdateLockFile) { $restore += '--force-evaluate' }
    } else {
        $restore += '--locked-mode'
    }
    Invoke-Checked $DotnetPath $restore

    $build = @('build', $project, '-c', $Configuration, '--no-restore', '--nologo') + $properties
    if ($Rebuild) { $build += '--no-incremental' }
    Invoke-Checked $DotnetPath $build

    foreach ($folder in @('About', 'Textures')) {
        New-Item -ItemType Directory -Path (Join-Path $stage $folder) -Force | Out-Null
        Copy-Item (Join-Path $root "$folder/*") (Join-Path $stage $folder) -Recurse -Force
    }
    foreach ($folder in @('Defs', 'Languages')) {
        New-Item -ItemType Directory -Path (Join-Path $payload $folder) -Force | Out-Null
        Get-ChildItem (Join-Path $root $folder) -Force | Where-Object { $_.Name -ne '.git' } |
            Copy-Item -Destination (Join-Path $payload $folder) -Recurse -Force
    }
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE') -Force
    '<loadFolders><v1.6><li>/</li><li>1.6</li></v1.6></loadFolders>' |
        Set-Content (Join-Path $stage 'LoadFolders.xml') -Encoding utf8

    $commit = if ($Baseline) { $baseCommit } else { (& git rev-parse HEAD).Trim() }
    if ($LASTEXITCODE -ne 0) { throw 'Could not read the build source commit.' }
    [xml]$about = Get-Content (Join-Path $stage 'About/About.xml') -Raw
    $about.ModMetaData.modVersion = "0.11.5-local ($($commit.Substring(0, 7)))"
    $about.Save((Join-Path $stage 'About/About.xml'))

    $dlls = @(Get-ChildItem $payload -Filter '*.dll' -Recurse)
    $unexpected = @($dlls | Where-Object { $_.Name -match '^(Assembly-CSharp.*|Unity.*|mscorlib|netstandard|0Harmony)\.dll$' })
    if ($unexpected.Count -ne 0) {
        throw "Game or Harmony assemblies entered the staged mod: $($unexpected.Name -join ', ')."
    }
    $referencePaths = & $DotnetPath msbuild $project '-getProperty:RimWorldDir,RimWorldManagedDir,HarmonyAssemblyPath,PrepatcherApiPath' @properties -nologo | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the local reference paths.' }
    $referencePaths = $referencePaths.Properties
    $referenceFiles = @(
        (Join-Path $referencePaths.RimWorldManagedDir 'Assembly-CSharp.dll'),
        $referencePaths.HarmonyAssemblyPath,
        $referencePaths.PrepatcherApiPath
    )
    $sourceFiles = @(foreach ($directory in @('Source/Client', 'Source/Common', 'Source/MultiplayerLoader')) {
        Get-ChildItem (Join-Path $sourceRoot $directory) -Recurse -File |
            Where-Object { $_.Extension -in @('.cs', '.csproj') -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
    })
    $manifest = [ordered]@{
        sourceCommit = $commit
        baseline = [bool]$Baseline
        includesVersus = !$Baseline -and (Test-Path (Join-Path $sourceRoot 'Source/Client/Versus/VersusStartingSupplies.cs')) -and
            (Test-Path (Join-Path $payload 'Defs/ScenarioDefs/Versus.xml'))
        sourceChanges = @(if (!$Baseline) { & git diff --name-only HEAD })
        sourceFileCount = $sourceFiles.Count
        sourceFilesSha256 = Get-FileSetHash $sourceFiles $sourceRoot
        configuration = $Configuration
        sdk = $sdk.Trim()
        languagesCommit = $languageHead.Trim()
        gameVersion = (Get-Content (Join-Path $referencePaths.RimWorldDir 'Version.txt') -Raw).Trim()
        referenceAssemblies = @($referenceFiles | ForEach-Object {
            [ordered]@{
                path = $_
                identity = [System.Reflection.AssemblyName]::GetAssemblyName($_).FullName
                sha256 = (Get-FileHash $_ -Algorithm SHA256).Hash
            }
        })
        managedAssembliesSha256 = Get-FileSetHash @(Get-ChildItem $referencePaths.RimWorldManagedDir -Filter '*.dll' -File) $referencePaths.RimWorldManagedDir
        packageLocks = @($lockFiles | ForEach-Object { [ordered]@{ path = [System.IO.Path]::GetRelativePath($sourceRoot, $_); sha256 = (Get-FileHash $_ -Algorithm SHA256).Hash } })
        assemblies = @($dlls | Sort-Object FullName | ForEach-Object {
            [ordered]@{
                path = [System.IO.Path]::GetRelativePath($stage, $_.FullName)
                sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
            }
        })
    }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $stage 'build-manifest.json') -Encoding utf8
    Write-Output "Built local mod: $stage"
    Write-Output "Build log: $log"
    Write-Output 'Nothing was installed. Use the same built files for both test clients.'
} finally {
    Pop-Location
}
