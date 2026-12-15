param(
    [string]$Unity = 'C:\Program Files\Unity\Hub\Editor\2020.3.23f1\Editor\Unity.exe',
    [string]$Project = (Join-Path $PSScriptRoot '..\..\HollowLightingBuild')
)
# Optional. The compiled bundle is already included in Source\Defaults.
# Build only this standalone shader, leaving the source town project untouched.
$ErrorActionPreference = 'Stop'
$Project = [IO.Path]::GetFullPath($Project)
if ((Test-Path -LiteralPath $Project) -and !(Test-Path -LiteralPath (Join-Path $Project '.hollow-light-project'))) {
    throw 'Use a new directory for the standalone shader project.'
}
New-Item -ItemType Directory -Force -Path "$Project\Assets\Editor","$Project\ProjectSettings","$Project\Packages" | Out-Null
New-Item -ItemType File -Force -Path "$Project\.hollow-light-project" | Out-Null
'm_EditorVersion: 2020.3.23f1' | Set-Content "$Project\ProjectSettings\ProjectVersion.txt" -Encoding Ascii
'{"dependencies":{"com.unity.modules.assetbundle":"1.0.0"}}' | Set-Content "$Project\Packages\manifest.json" -Encoding Ascii
Copy-Item "$PSScriptRoot\*.shader","$PSScriptRoot\*.cginc" -Destination "$Project\Assets"
Copy-Item "$PSScriptRoot\BuildCrystalShader.cs" -Destination "$Project\Assets\Editor"
$log = Join-Path $Project 'HollowLight.log'
$process = Start-Process -FilePath $Unity -ArgumentList @('-batchmode','-force-d3d11','-quit','-projectPath',('"'+$Project+'"'),'-executeMethod','BuildCrystalShader.Build','-logFile',('"'+$log+'"')) -Wait -PassThru -WindowStyle Hidden
if ($process.ExitCode -ne 0 -or (Select-String -LiteralPath $log -SimpleMatch "total internal programs: 0,") -or !(Select-String -LiteralPath $log -SimpleMatch 'HOLLOW_LIGHT_BUILT')) {
    throw "Shader build failed. See $log"
}
Copy-Item -LiteralPath "$Project\Build\hollow-light" -Destination "$PSScriptRoot\..\Defaults\hollow-crystals.bundle" -Force


