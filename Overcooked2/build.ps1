#Requires -Version 7
# Builds UltrawideMod.cs with the Windows .NET Framework C# compiler against the game's own assemblies
# and deploys the DLL into the game's Mods folder. No .NET SDK needed.
param([string]$GameDir = 'C:\games\Overcooked! 2', [switch]$NoDeploy)
$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDir 'Overcooked2_Data\Managed'
$ml = Join-Path $GameDir 'MelonLoader\net35'
$out = Join-Path $PSScriptRoot 'bin\OC2_Ultrawide_Mod.dll'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
$refs = @(
    "$managed\mscorlib.dll", "$managed\System.dll", "$managed\System.Core.dll",
    "$managed\UnityEngine.dll", "$managed\UnityEngine.CoreModule.dll", "$managed\UnityEngine.UIModule.dll",
    "$managed\UnityEngine.AnimationModule.dll",
    "$ml\MelonLoader.dll", "$ml\0Harmony.dll"
) | ForEach-Object { "/r:$_" }
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /noconfig /nostdlib+ /target:library /optimize+ `
    /out:$out @refs (Join-Path $PSScriptRoot 'UltrawideMod.cs')
if ($LASTEXITCODE -ne 0) { throw "csc failed ($LASTEXITCODE)" }
if (-not $NoDeploy) {
    Copy-Item $out (Join-Path $GameDir 'Mods') -Force
    "Deployed $out -> $GameDir\Mods"
}
