[CmdletBinding(DefaultParameterSetName = 'Release')]
param(
    [Parameter(Mandatory)][string]$GamePath,
    [Parameter(Mandatory)][string]$Compiler,
    [Parameter(Mandatory, ParameterSetName = 'Release')][string]$ReleaseDll,
    [Parameter(Mandatory, ParameterSetName = 'Bundle')][string]$LocationBundle,
    [Parameter(Mandatory, ParameterSetName = 'Bundle')][string]$LocationCatalog,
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
    Copy-EmbeddedResource $assembly 'ForestRewrite.Locations.Bundle' $LocationBundle
    Copy-EmbeddedResource $assembly 'ForestRewrite.Locations.Catalog' $LocationCatalog
} else {
    $LocationBundle = Resolve-File $LocationBundle
    $LocationCatalog = Resolve-File $LocationCatalog
}

& (Join-Path $PSScriptRoot 'Refresh-ClientLayout.ps1')
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Sort-Object Name
$defaults = Join-Path $PSScriptRoot 'Defaults'
$sharedResources = @(
    Get-ChildItem -LiteralPath $defaults -Filter '*.json' -File | Sort-Object Name |
        ForEach-Object { '/resource:"{0}",ForestRewrite.Defaults.{1}' -f $_.FullName, $_.Name }
    '/resource:"{0}",ForestRewrite.Locations.Bundle' -f $LocationBundle
    '/resource:"{0}",ForestRewrite.Locations.Catalog' -f $LocationCatalog
)
$clientResources = Get-ChildItem -LiteralPath $defaults -Filter '*.png' -File | Sort-Object Name |
    ForEach-Object { '/resource:"{0}",ForestRewrite.Defaults.{1}' -f $_.FullName, $_.Name }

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
