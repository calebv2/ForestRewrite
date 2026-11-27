param(
    [Parameter(Mandatory)][string[]]$Manifest,
    [Parameter(Mandatory)][string]$TargetIdentity,
    [Parameter(Mandatory)][string]$TargetCache
)

$ErrorActionPreference = 'Stop'
$identity = (Resolve-Path -LiteralPath $TargetIdentity).Path
$target = Get-Content -LiteralPath $identity -Raw | ConvertFrom-Json
$destination = (Resolve-Path -LiteralPath $TargetCache).Path
if (-not (Test-Path -LiteralPath $destination -PathType Container)) { throw 'The target cache must be an existing directory.' }
$forestData = Get-Item -LiteralPath (Split-Path -Parent $identity)
if ($forestData.Name -ne 'ForestRewrite' -or $forestData.Parent.Name -ne 'UserData') {
    throw 'Use the scenery-cache-identity.json from the stopped server game folder under UserData\ForestRewrite.'
}
$exe = Join-Path $forestData.Parent.Parent.FullName 'A Township Tale.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'The target game executable is missing.' }
function Assert-ServerStopped {
    if (Get-Process -Name 'A Township Tale' -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) {
        throw 'Close the game and stop the server in this game folder before installing scenery.'
    }
}
Assert-ServerStopped
if ($target.status -ne 'ready' -or $target.role -ne 'server' -or $target.version -ne '0.7.13' -or
    $target.staticKey -notmatch '^[A-F0-9]{20}$') { throw 'A ready server scenery cache identity is required.' }

$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$files = foreach ($manifestPath in (Resolve-Path -LiteralPath $Manifest).Path) {
    $manifestDirectory = Split-Path -Parent $manifestPath
    $worker = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    foreach ($field in 'version','serverId','seed','staticKey','outlineIdentity','biomePaintHash','gameBuild') {
        if ($null -eq $worker.$field -or $null -eq $target.$field -or $worker.$field -ne $target.$field) {
            throw "Cache identity differs in $field. Generate against a matching world and game build."
        }
    }
    if (@($worker.files).Count -eq 0) { throw 'Empty scenery worker manifest.' }
    foreach ($file in $worker.files) {
        if ($file.chunk -notmatch '^Chunk \d+-\d+$') { throw 'Invalid chunk identifier in the manifest.' }
        $expected = '{0} - {1} - Forest Static FR713-{2} - {3}.cache' -f $target.serverId,$file.chunk,$target.staticKey,$target.seed
        if ($file.filename -cne $expected -or -not $seen.Add($expected)) { throw "Unexpected or repeated cache filename: $($file.filename)" }
        $source = Get-Item -LiteralPath (Join-Path $manifestDirectory $expected)
        if ($source.Length -ne $file.bytes -or (Get-FileHash -LiteralPath $source.FullName).Hash -ne $file.sha256) {
            throw "Worker cache failed verification: $expected"
        }
        [pscustomobject]@{ Name = $expected; Source = $source.FullName; Hash = $file.sha256; Length = $file.bytes }
    }
}

Assert-ServerStopped
$imported = 0
$existing = 0
foreach ($file in $files) {
    $path = Join-Path $destination $file.Name
    $present = [IO.File]::Exists($path)
    if ($present -and (Get-Item -LiteralPath $path).Length -eq $file.Length -and
        (Get-FileHash -LiteralPath $path).Hash -eq $file.Hash) { $existing++; continue }
    $temporary = $path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::Copy($file.Source, $temporary)
        if ((Get-FileHash -LiteralPath $temporary).Hash -ne $file.Hash) { throw "Copy failed verification: $($file.Name)" }
        if ($present) { [IO.File]::Replace($temporary, $path, [NullString]::Value) }
        else { [IO.File]::Move($temporary, $path) }
        $imported++
    }
    finally { if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) } }
}
Write-Output "Installed $imported verified forest scenery cache files. Identical files already present: $existing."
