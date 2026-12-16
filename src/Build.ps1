[CmdletBinding(DefaultParameterSetName = 'Release')]
param(
    [Parameter(Mandatory)][string]$GamePath,
    [Parameter(Mandatory)][string]$Compiler,
    [Parameter(Mandatory, ParameterSetName = 'Release')][string]$ReleaseDll,
    [Parameter(Mandatory, ParameterSetName = 'Bundle')][string]$LocationBundle,
    [Parameter(Mandatory, ParameterSetName = 'Bundle')][string]$LocationCatalog,
    [Parameter(Mandatory, ParameterSetName = 'Bundle')][string]$HollowBundle,
    [string]$SyncLibPath,
    [string]$Output = (Join-Path $PSScriptRoot '../build')
)

$ErrorActionPreference = 'Stop'

function Resolve-File([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Required file is missing: $Path"
    }
    (Resolve-Path -LiteralPath $Path).Path
}

function Copy-EmbeddedResource($Assembly, [string]$Name, [string]$Path) {
    $stream = $Assembly.GetManifestResourceStream($Name)
    if ($null -eq $stream) { throw "The release DLL does not contain $Name." }
    try {
        $file = [IO.File]::Create($Path)
        try { $stream.CopyTo($file) } finally { $file.Dispose() }
    } finally {
        $stream.Dispose()
    }
}

$GamePath = (Resolve-Path -LiteralPath $GamePath).Path
$Compiler = Resolve-File $Compiler
if (-not $SyncLibPath) { $SyncLibPath = Join-Path $GamePath 'Mods/SyncLib.dll' }
$managed = Join-Path $GamePath 'A Township Tale_Data/Managed'
$references = @(
    (Resolve-File (Join-Path $GamePath 'MelonLoader/net35/MelonLoader.dll'))
    (Resolve-File (Join-Path $GamePath 'MelonLoader/net35/0Harmony.dll'))
    (Resolve-File $SyncLibPath)
    (Get-ChildItem -LiteralPath $managed -Filter '*.dll' -File | Sort-Object Name | ForEach-Object FullName)
)

$Output = (New-Item -ItemType Directory -Path $Output -Force).FullName
if ($PSCmdlet.ParameterSetName -eq 'Release') {
    $assembly = [Reflection.Assembly]::LoadFile((Resolve-File $ReleaseDll))
    $inputs = (New-Item -ItemType Directory -Path (Join-Path $Output 'location-inputs') -Force).FullName
    $LocationBundle = Join-Path $inputs 'att-locations'
    $LocationCatalog = Join-Path $inputs 'prefab-names.txt'
    $HollowBundle = Join-Path $inputs 'redwoods-hollow'
    Copy-EmbeddedResource $assembly 'ForestRewrite.Locations.Bundle' $LocationBundle
    Copy-EmbeddedResource $assembly 'ForestRewrite.Locations.Catalog' $LocationCatalog
    Copy-EmbeddedResource $assembly 'ForestRewrite.RedwoodsHollow' $HollowBundle
} else {
    $LocationBundle = Resolve-File $LocationBundle
    $LocationCatalog = Resolve-File $LocationCatalog
    $HollowBundle = Resolve-File $HollowBundle
}

& (Join-Path $PSScriptRoot 'Refresh-ClientLayout.ps1')
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Sort-Object Name
$defaults = Join-Path $PSScriptRoot 'Defaults'
$sharedResources = @(
    Get-ChildItem -LiteralPath $defaults -Filter '*.json' -File | Sort-Object Name |
        ForEach-Object { '/resource:"{0}",ForestRewrite.Defaults.{1}' -f $_.FullName, $_.Name }
    '/resource:"{0}",ForestRewrite.Locations.Bundle' -f $LocationBundle
    '/resource:"{0}",ForestRewrite.Locations.Catalog' -f $LocationCatalog
    '/resource:"{0}",ForestRewrite.RedwoodsHollow' -f $HollowBundle
    '/resource:"{0}",ForestRewrite.BoundaryRidge' -f (Join-Path $defaults 'forest-boundary-ridge.bytes')
    foreach ($name in 'Nodes', 'Terrain', 'Rivers') {
        '/resource:"{0}",ForestRewrite.World.{1}' -f (Join-Path $defaults "Forest355373694/$($name.ToLowerInvariant()).cache"), $name
    }
)
# Client-only art. ForestLayoutSync.cs leaves these names out of the hash that clients and servers compare.
$clientResources = @(
    Get-ChildItem -LiteralPath $defaults -Filter '*.png' -File | Sort-Object Name |
        ForEach-Object { '/resource:"{0}",ForestRewrite.Defaults.{1}' -f $_.FullName, $_.Name }
    '/resource:"{0}",ForestRewrite.HollowLight' -f (Join-Path $defaults 'hollow-crystals.bundle')
    '/resource:"{0}",ForestRewrite.CottageFurniture' -f (Join-Path $defaults 'hollow-cottages.bytes')
)

foreach ($role in @('Server', 'Client')) {
    $destination = (New-Item -ItemType Directory -Path (Join-Path $Output $role) -Force).FullName
    $dll = Join-Path $destination "ForestRewrite.$role.dll"
    $arguments = @(
        '/nologo', '/target:library', '/langversion:8', '/nostdlib+', '/warnaserror+', '/optimize+'
        "/define:FOREST_$($role.ToUpperInvariant())"
        ('/out:"{0}"' -f $dll)
        $sharedResources
        if ($role -eq 'Client') { $clientResources }
        $references | ForEach-Object { '/reference:"{0}"' -f $_ }
        $sources | ForEach-Object { '"{0}"' -f $_.FullName }
    )
    $response = Join-Path $destination 'ForestRewrite.rsp'
    $arguments | Set-Content -LiteralPath $response -Encoding utf8
    & $Compiler ('@' + $response)
    if ($LASTEXITCODE -ne 0) { throw "Forest Rewrite $role compilation failed." }
    Write-Output "Built $dll"
}

# The all-in-one file: both roles without their data, plus one shared copy of it. It starts the
# server role in a dedicated server and the client role in a player's game.
$folder = (New-Item -ItemType Directory -Path (Join-Path $Output 'AllInOne') -Force).FullName
$version = Select-String -LiteralPath (Join-Path $PSScriptRoot 'ForestRewrite.cs') -Pattern 'const string ModVersion\s*=\s*"([0-9.]+)"'
if (-not $version) { throw 'Forest Rewrite version missing.' }
$versionFile = Join-Path $folder 'Version.cs'
Set-Content -LiteralPath $versionFile -Encoding utf8 -Value ('namespace ForestRewriteAllInOne { public sealed partial class Loader { internal const string Version = "' + $version.Matches[0].Groups[1].Value + '"; } }')
$halves = @()
foreach ($role in @('Server', 'Client')) {
    $half = Join-Path $folder "ForestRewrite.$role.dll"
    $arguments = @(
        '/nologo', '/target:library', '/langversion:8', '/nostdlib+', '/warnaserror+', '/optimize+'
        "/define:FOREST_$($role.ToUpperInvariant())"
        ('/out:"{0}"' -f $half)
        $references | ForEach-Object { '/reference:"{0}"' -f $_ }
        $sources | ForEach-Object { '"{0}"' -f $_.FullName }
    )
    $response = Join-Path $folder "$role.rsp"
    $arguments | Set-Content -LiteralPath $response -Encoding utf8
    & $Compiler ('@' + $response)
    if ($LASTEXITCODE -ne 0) { throw "Forest Rewrite all-in-one $role half failed to compile." }
    $halves += '/resource:"{0}",AllInOne.{1}' -f $half, $role
}
$dll = Join-Path $folder 'ForestRewrite.AllInOne.dll'
$arguments = @(
    '/nologo', '/target:library', '/langversion:8', '/nostdlib+', '/warnaserror+', '/optimize+'
    ('/out:"{0}"' -f $dll)
    $halves
    $sharedResources
    $clientResources
    $references | ForEach-Object { '/reference:"{0}"' -f $_ }
    ('"{0}"' -f (Join-Path $PSScriptRoot 'AllInOne/Loader.cs'))
    ('"{0}"' -f $versionFile)
)
$response = Join-Path $folder 'AllInOne.rsp'
$arguments | Set-Content -LiteralPath $response -Encoding utf8
& $Compiler ('@' + $response)
if ($LASTEXITCODE -ne 0) { throw 'The all-in-one file failed to compile.' }
Remove-Item -LiteralPath (Join-Path $folder 'ForestRewrite.Server.dll'), (Join-Path $folder 'ForestRewrite.Client.dll')
Write-Output "Built $dll"
