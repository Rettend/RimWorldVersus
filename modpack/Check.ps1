$ErrorActionPreference = 'Stop'
$mods = Get-Content -Raw -Encoding UTF8 -LiteralPath "$PSScriptRoot\mods.json" | ConvertFrom-Json
$active = ([xml][IO.File]::ReadAllText("$PSScriptRoot\ModsConfig.xml")).ModsConfigData.activeMods.li
function Make($p) { [void][IO.Directory]::CreateDirectory($p) }
function Hash($p) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($p)
    try { [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') } finally { $stream.Dispose(); $sha.Dispose() }
}
function Roots($base) {
    $file = "$base\LoadFolders.xml"
    if ([IO.File]::Exists($file)) {
        $xml = [xml][IO.File]::ReadAllText($file)
        $nodes = $xml.DocumentElement.SelectNodes('*')
        $node = $nodes | Where-Object { $_.Name -match '^v?\d+\.\d+$' -and [version]($_.Name -replace '^v','') -le [version]'1.7' } |
            Sort-Object { [version]($_.Name -replace '^v','') } -Descending | Select-Object -First 1
        if (!$node) { $node = $xml.DocumentElement.SelectSingleNode('default') }
        if ($node) {
            foreach ($li in $node.SelectNodes('li')) {
                if ($li.IfModActiveAll -and ($li.IfModActiveAll.Split(',') | Where-Object { $active -notcontains $_.Trim() })) { continue }
                if ($li.IfModActive -and !($li.IfModActive.Split(',') | Where-Object { $active -contains $_.Trim() })) { continue }
                if ($li.IfModNotActive -and ($li.IfModNotActive.Split(',') | Where-Object { $active -contains $_.Trim() })) { continue }
                $part = $li.InnerText.Trim('/\')
                if ($part -match '(^|[\\/])\.\.([\\/]|$)|:') { throw 'Invalid load folder.' }
                if ($part) { "$base\$part" } else { $base }
            }
            return
        }
    }
    $base
    "$base\Common"
    Get-ChildItem -LiteralPath $base -Directory | Where-Object { $_.Name -match '^\d+\.\d+$' -and [version]$_.Name -le [version]'1.7' } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
function Fingerprint($path) {
    $base = [IO.Path]::GetFullPath($path).TrimEnd('\')
    if (![IO.File]::Exists("$base\About\About.xml")) { return 'missing' }
    $files = New-Object 'System.Collections.Generic.Dictionary[string,string]'
    foreach ($root in (Roots $base)) {
        foreach ($type in 'Assemblies','Defs','Patches') {
            $dir = "$root\$type"
            if (![IO.Directory]::Exists($dir)) { continue }
            $ext = if ($type -eq 'Assemblies') { '.dll' } else { '.xml' }
            foreach ($f in [IO.Directory]::EnumerateFiles($dir,'*',1)) {
                if ([IO.Path]::GetExtension($f) -eq $ext) { $files[$f.Substring($root.Length+1)] = $f }
            }
        }
    }
    if ($base.EndsWith('\Versus')) {
        foreach ($f in [IO.Directory]::EnumerateFiles($base,'*.dll',1)) {
            if ($f -like '*\AssembliesCustom\*') { $files[$f] = $f }
        }
    }
    [string[]]$rows = @(foreach ($f in $files.Values) {
        $f.Substring($base.Length+1).Replace('/','\') + ':' + (Hash $f)
    })
    [array]::Sort($rows,[StringComparer]::Ordinal)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rows -join "`n")))).Replace('-','') }
    finally { $sha.Dispose() }
}
