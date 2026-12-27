param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$RimWorldDir,
    [string]$HarmonyAssemblyPath,
    [string]$DotnetPath,
    [switch]$UpdateLockFile,
    [switch]$Rebuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sourceRoot = $root
$stage = Join-Path $root 'artifacts/local-mod/Multiplayer'
$payload = Join-Path $stage '1.7'
$log = Join-Path $root 'artifacts/logs/build-local.log'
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
    "-p:ModOutputPath=$stage"
)
foreach ($name in @('RimWorldDir', 'HarmonyAssemblyPath')) {
    $value = Get-Variable -Name $name -ValueOnly
    if ($value) { $properties += "-p:$name=$value" }
}

Push-Location $root
try {
    $sdk = & $DotnetPath --version
    if ($LASTEXITCODE -ne 0 -or $sdk.Trim() -ne '10.0.402') {
        throw 'This checkout requires .NET SDK 10.0.402 (see global.json).'
    }

    $languageHead = 'c5dfc61dad37a94e8a6b0f2d2b63f523ecaa8a0a'
    Invoke-Checked 'git' @('-C', 'Languages', 'cat-file', '-e', "$languageHead^{commit}")
    $project = Join-Path $sourceRoot 'Source/Client/Multiplayer.csproj'

    $restore = @('restore', $project, '--nologo') + $properties
    $lockFiles = @('Source/Client/packages.lock.json', 'Source/Common/packages.lock.json', 'Source/MultiplayerLoader/packages.lock.json',
        'Source/ChatCommandContracts/packages.lock.json', 'Source/SourceGen/packages.lock.json') |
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
    Copy-Item (Join-Path $root 'Defs') $payload -Recurse -Force
    Copy-Item (Join-Path $root '1.7/Patches') $payload -Recurse -Force
    $languages = Join-Path $payload 'Languages'
    New-Item -ItemType Directory -Path $languages -Force | Out-Null
    $archive = Join-Path $root 'artifacts/local-languages.zip'
    Invoke-Checked 'git' @('-C', 'Languages', 'archive', '--format=zip', '-o', $archive, $languageHead, '*.xml', 'LICENSE')
    Expand-Archive -LiteralPath $archive -DestinationPath $languages -Force
    Copy-Item (Join-Path $root '1.7/Languages/*') $languages -Recurse -Force
    Copy-Item (Join-Path $root 'LICENSE') $stage -Force
    Copy-Item (Join-Path $root 'LoadFolders.xml') $stage -Force

    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Could not read the build source commit.' }
    [xml]$about = Get-Content (Join-Path $stage 'About/About.xml') -Raw
    $about.ModMetaData.modVersion = "0.11.5-local ($($commit.Substring(0, 7)))"
    $about.Save((Join-Path $stage 'About/About.xml'))

    $dlls = @(Get-ChildItem $payload -Filter '*.dll' -Recurse)
    $unexpected = @($dlls | Where-Object { $_.Name -match '^(Assembly-CSharp.*|Unity.*|Waylith.*|RimWorldWaylith.*|com\.rlabrecque.*|mscorlib|netstandard|0Harmony)\.dll$' })
    if ($unexpected.Count -ne 0) {
        throw "Game or Harmony assemblies entered the staged mod: $($unexpected.Name -join ', ')."
    }
    $referencePaths = & $DotnetPath msbuild $project '-getProperty:RimWorldDir,RimWorldManagedDir,HarmonyAssemblyPath' @properties -nologo | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the local reference paths.' }
    $referencePaths = $referencePaths.Properties
    $referenceFiles = @(
        (Join-Path $referencePaths.RimWorldManagedDir 'Assembly-CSharp.dll'),
        $referencePaths.HarmonyAssemblyPath,
        (Join-Path $referencePaths.RimWorldDir 'UnityStubs.dll'),
        (Join-Path $referencePaths.RimWorldDir 'Waylith.dll'),
        (Join-Path $referencePaths.RimWorldDir 'com.rlabrecque.steamworks.net.dll')
    )
    $sourceFiles = @(foreach ($directory in @('Source/Client', 'Source/Common', 'Source/MultiplayerLoader', 'Source/ChatCommandContracts', 'Source/SourceGen')) {
        Get-ChildItem (Join-Path $sourceRoot $directory) -Recurse -File |
            Where-Object { $_.Extension -in @('.cs', '.csproj') -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
    })
    $manifest = [ordered]@{
        sourceCommit = $commit
        includesVersus = (Test-Path (Join-Path $sourceRoot 'Source/Client/Versus/VersusStartingSupplies.cs')) -and
            (Test-Path (Join-Path $payload 'Defs/ScenarioDefs/Versus.xml'))
        sourceChanges = @(& git diff --name-only HEAD)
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
