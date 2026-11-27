param(
    [Parameter(Mandatory)][string]$ServerGame,
    [Parameter(Mandatory)][string]$ServerSave,
    [Parameter(Mandatory)][string]$WorkParent,
    [string[]]$Chunks,
    [switch]$AllChunks,
    [ValidateRange(1,4)][int]$Workers = 2,
    [ValidateRange(1024,65516)][int]$PortBase = 18850,
    [ValidateRange(60,86400)][int]$TimeoutSeconds = 7200,
    [int]$LogicalCpu = -1,
    [switch]$Install
)

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $ServerGame).Path
$save = (Resolve-Path -LiteralPath $ServerSave).Path
$parent = (Resolve-Path -LiteralPath $WorkParent).Path
$exeName = 'A Township Tale.exe'
$exe = Join-Path $game $exeName
function Assert-ServerStopped {
    if (Get-Process -Name 'A Township Tale' -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) {
        throw 'Close the game and stop the server in this game folder before preparing scenery.'
    }
}
Assert-ServerStopped
foreach ($tree in $game,$save) {
    if ($parent -eq $tree -or $parent.StartsWith($tree.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Choose a worker folder outside the game installation and world save.'
    }
}

$config = Join-Path $game 'UserData\ForestRewrite'
$identityPath = Join-Path $config 'scenery-cache-identity.json'
$identity = Get-Content -LiteralPath $identityPath -Raw | ConvertFrom-Json
if ($identity.status -ne 'ready' -or $identity.role -ne 'server' -or $identity.version -ne '0.7.13' -or
    $identity.serverId -ne -1 -or $identity.seed -lt 0 -or $identity.staticKey -notmatch '^[0-9A-F]{20}$') {
    throw 'Start the local server once with the current Forest Rewrite files, then stop it. A ready server scenery identity is required.'
}
$installedVersion = $null
if (![version]::TryParse([string]$identity.modVersion, [ref]$installedVersion) -or $installedVersion -lt [version]'0.7.44') {
    throw 'Install Forest Rewrite 0.7.44 or later on the server. Start the updated server once, then stop it before preparing scenery.'
}
$chunkNames = @()
if ($null -ne $Chunks) { $chunkNames = @($Chunks | Sort-Object -Unique) }
if ($AllChunks.IsPresent -eq ($chunkNames.Count -gt 0) -or @($chunkNames | Where-Object { $_ -notmatch '^Chunk \d+-\d+$' }).Count -gt 0) {
    throw 'Use -AllChunks or supply valid chunk names such as Chunk 52-39.'
}
if ($chunkNames.Count -gt 0) { $Workers = [Math]::Min($Workers,$chunkNames.Count) }
if ($LogicalCpu -ge 0 -and !$PSBoundParameters.ContainsKey('Workers')) { $Workers = 1 }
$mask = [Diagnostics.Process]::GetCurrentProcess().ProcessorAffinity.ToInt64()
if ($LogicalCpu -lt -1 -or $LogicalCpu -ge 63 -or ($LogicalCpu -ge 0 -and ($Workers -ne 1 -or ($mask -band ([long]1 -shl $LogicalCpu)) -eq 0))) {
    throw 'Choose an available logical CPU and one worker, or omit -LogicalCpu to let Windows schedule the workers.'
}

$serverDll = Join-Path $game 'Mods\ForestRewrite.Server.dll'
$syncDll = Join-Path $game 'Mods\SyncLib.dll'
$globalChunk = Join-Path $save 'Chunks\Global Chunk.bytes'
$cache = Join-Path $save 'Cache'
$layoutNames = @('settings.json','forest-rewrite-plan.json','biome-overrides.json','forest-town.json')
$layout = $layoutNames | ForEach-Object { Join-Path $config $_ }
$null = Get-Item -LiteralPath (@($exe,$serverDll,$syncDll,$globalChunk,$cache) + $layout)

$tag = [Guid]::NewGuid().ToString('N').Substring(0,8)
$workersStarted = [Collections.Generic.List[object]]::new()
try {
    foreach ($index in 0..($Workers - 1)) {
        Assert-ServerStopped
        $root = Join-Path $parent "ForestScenery-$tag-$($index + 1)"
        $clone = Join-Path $root 'game'
        $data = Join-Path $root 'appdata'
        $mods = Join-Path $clone 'Mods'
        $workerConfig = Join-Path $clone 'UserData\ForestRewrite'
        $workerSave = Join-Path $data 'Servers\-1\Save'
        $workerCache = Join-Path $workerSave 'Cache'
        $workerChunks = Join-Path $workerSave 'Chunks'
        New-Item -ItemType Directory -Path $root -ErrorAction Stop | Out-Null
        New-Item -ItemType Directory -Path $mods,$workerConfig,$workerChunks,$workerCache -Force | Out-Null

        # Copy the game and runtime only. Each worker receives its own config and scratch save.
        & robocopy $game $clone /E /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XD Mods DisabledMods UserData Logs Saves appdata /XF Latest.log TavernLib.dll
        if ($LASTEXITCODE -gt 7) { throw "Worker game copy failed with robocopy code $LASTEXITCODE." }
        Assert-ServerStopped
        Copy-Item -LiteralPath $serverDll,$syncDll -Destination $mods
        Copy-Item -LiteralPath $layout -Destination $workerConfig
        Copy-Item -LiteralPath $globalChunk -Destination $workerChunks
        $cachedSeed = [regex]::Escape([string]$identity.seed)
        $masterCaches = Get-ChildItem -LiteralPath $cache -File -Filter '*.cache' | Where-Object {
            $_.Name -match "^-1 - (Forest Nodes |Forest Terrain - |River Nodes - ).+ - $cachedSeed\.cache$"
        }
        foreach ($baseCache in $masterCaches) { Copy-Item -LiteralPath $baseCache.FullName -Destination $workerCache }

        @{
            ExpectedSeed = $identity.seed
            ExpectedServerId = $identity.serverId
            ExpectedStaticKey = $identity.staticKey
            AllChunks = $AllChunks.IsPresent
            Chunks = $chunkNames
            ShardIndex = $index
            ShardCount = $Workers
            GamePort = $PortBase + $index
            WebPort = $PortBase + 16 + $index
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $workerConfig 'SceneryWorker.json')

        $log = Join-Path $clone 'MelonLoader\Latest.log'
        $gameLog = Join-Path $root 'worker-game.log'
        $cloneExe = Join-Path $clone $exeName
        $process = Start-Process -FilePath $cloneExe -WorkingDirectory $clone -ArgumentList @(
            '/force_offline','-batchmode','-nographics','/forest_scenery_worker',
            '/app_data_path',('"' + $data + '"'),'-logFile',('"' + $gameLog + '"')
        ) -WindowStyle Hidden -PassThru
        $manifest = Join-Path $workerConfig "WorkerCache\-1-$($identity.seed)-$($identity.staticKey)\manifest.json"
        $workersStarted.Add([pscustomobject]@{
            Number = $index + 1; Process = $process; ModLog = $log; Manifest = $manifest
            Coverage = Join-Path $workerConfig 'coverage.csv'
        })
        if ($LogicalCpu -ge 0) { $process.ProcessorAffinity = [IntPtr]([long]1 -shl $LogicalCpu) }
        Write-Host "Started worker $($index + 1) of $Workers. Log: $log"
    }

    $timer = [Diagnostics.Stopwatch]::StartNew()
    $lastProgress = ''
    do {
        $progress = foreach ($worker in $workersStarted) {
            if (Test-Path -LiteralPath $worker.Manifest -PathType Leaf) {
                "Worker $($worker.Number) done"
                continue
            }
            $recent = if (Test-Path -LiteralPath $worker.ModLog) { Get-Content -LiteralPath $worker.ModLog -Tail 45 }
            $errorLine = $recent | Select-String 'FOREST_SCENERY_WORKER_FAILED|FOREST_REWRITE_(DISABLED|GENERATION_FAILED)' | Select-Object -Last 1
            if ($errorLine -or $worker.Process.HasExited) {
                throw "Worker $($worker.Number) failed. $errorLine See $($worker.ModLog)."
            }
            $count = $recent | Select-String 'FOREST_SCENERY_WORKER_WRITTEN .* (\d+/\d+)$' | Select-Object -Last 1
            if ($count) { "Worker $($worker.Number) $($count.Matches[0].Groups[1].Value)" }
            else { "Worker $($worker.Number) starting" }
        }
        $status = $progress -join ' | '
        if ($status -ne $lastProgress) { Write-Host $status; $lastProgress = $status }
        $pending = @($workersStarted | Where-Object { !(Test-Path -LiteralPath $_.Manifest -PathType Leaf) }).Count
        if ($pending -gt 0) { Start-Sleep -Seconds 2 }
    } while ($pending -gt 0 -and $timer.Elapsed.TotalSeconds -lt $TimeoutSeconds)
    if ($pending -gt 0) { throw 'Scenery generation timed out. See the log printed for each worker.' }

    $expected = if ($AllChunks) { @(Import-Csv -LiteralPath $workersStarted[0].Coverage).chunk } else { $chunkNames }
    $files = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($worker in $workersStarted) {
        $result = Get-Content -LiteralPath $worker.Manifest -Raw | ConvertFrom-Json
        foreach ($field in 'version','serverId','seed','staticKey','outlineIdentity','biomePaintHash','gameBuild') {
            if ($null -eq $identity.$field -or $result.$field -ne $identity.$field) { throw "Worker $($worker.Number) used a different $field." }
        }
        foreach ($entry in $result.files) {
            if (!$files.Add($entry.chunk)) { throw "Multiple workers returned $($entry.chunk)." }
        }
    }
    if ($files.Count -eq 0 -or !$files.SetEquals([string[]]$expected)) { throw 'The workers did not cover exactly the requested forest chunks.' }

    if ($Install) {
        Assert-ServerStopped
        & (Join-Path $PSScriptRoot 'Import-SceneryCache.ps1') -Manifest $workersStarted.Manifest -TargetIdentity $identityPath -TargetCache $cache
        Write-Host 'Scenery is ready. Start the server normally.'
    }
    $workersStarted | Select-Object Number,ModLog,Manifest
}
finally {
    foreach ($worker in $workersStarted) {
        if (!$worker.Process.HasExited -and !$worker.Process.WaitForExit(1500)) { $worker.Process.Kill(); $worker.Process.WaitForExit() }
        $worker.Process.Dispose()
    }
}
