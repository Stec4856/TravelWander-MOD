param(
    [string]$GameDir = "C:\Games\PVZ",
    [string]$OutName = "TravelWander.dll"
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$srcDir = Join-Path $root 'src'
$distDir = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
$outPath = Join-Path $distDir $OutName

if (-not (Test-Path (Join-Path $GameDir 'BepInEx'))) {
    throw "GameDir not found or BepInEx missing: $GameDir"
}

$csc = $null
$sdkRoot = "C:\Program Files\dotnet\sdk"
if (Test-Path $sdkRoot) {
    $csc = Get-ChildItem $sdkRoot -Directory |
        Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
}
if (-not $csc) { throw "No .NET SDK found." }

$dotnet = "C:\Program Files\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

$runtimeNames = @(
    "System.Private.CoreLib.dll", "System.Runtime.dll", "netstandard.dll", "mscorlib.dll",
    "System.Text.Json.dll", "System.Console.dll", "System.Collections.dll", "System.Linq.dll",
    "System.Threading.dll", "System.Threading.Tasks.dll", "System.Text.RegularExpressions.dll"
)
$runtimeRefs = $runtimeNames | ForEach-Object { Join-Path $GameDir "dotnet\$_" } |
    Where-Object { Test-Path $_ } | ForEach-Object { "-r:$_" }

$coreNames = @(
    "BepInEx.Core.dll", "BepInEx.Unity.IL2CPP.dll", "0Harmony.dll",
    "Il2CppInterop.Runtime.dll", "Il2CppInterop.Common.dll", "Il2CppInterop.HarmonySupport.dll"
)
$bepRefs = $coreNames | ForEach-Object { Join-Path $GameDir "BepInEx\core\$_" } |
    ForEach-Object { "-r:$_" }

$gameNames = @(
    "Assembly-CSharp.dll", "Il2Cppmscorlib.dll", "Il2CppSystem.Core.dll", "UnityEngine.CoreModule.dll",
    "UnityEngine.ImageConversionModule.dll", "UnityEngine.UI.dll", "Unity.TextMeshPro.dll", "UniTask.dll", "UnityEngine.IMGUIModule.dll", "UnityEngine.InputLegacyModule.dll", "UnityEngine.UIModule.dll", "UnityEngine.Physics2DModule.dll", "Newtonsoft.Json.dll", "NewPVZ.dll", "Core.dll"
)
$gameRefs = $gameNames | ForEach-Object { if ($_ -match '^[A-Za-z]:') { $_ } else { Join-Path $GameDir "BepInEx\interop\$_" } } |
    Where-Object { Test-Path $_ } | ForEach-Object { "-r:$_" }

$mapArt = 0..12 | ForEach-Object { "-resource:$PSScriptRoot\assets\Expedition\$_.png,Expedition$_.png" }
$mapArt += @("-resource:$PSScriptRoot\教学模式\WanderSave.json,TutorialMap.json","-resource:$PSScriptRoot\教学模式\WanderCard.json,TutorialCards.json")
$sources = Get-ChildItem $srcDir -Recurse -Filter *.cs | ForEach-Object { $_.FullName }

Write-Host "Compiling $($sources.Count) source file(s)..."
& $dotnet $csc -nologo -target:library -nostdlib+ -langversion:latest -optimize+ `
    -resource:"$PSScriptRoot\assets\WanderGroups.txt",WanderGroups.txt -resource:"$PSScriptRoot\assets\WanderTeam.txt",WanderTeam.txt -resource:"$PSScriptRoot\assets\WanderPlantTraits.txt",WanderPlantTraits.txt -resource:"$PSScriptRoot\assets\WanderBosses.txt",WanderBosses.txt -out:"$outPath" @runtimeRefs @bepRefs @gameRefs @mapArt @sources

if ($LASTEXITCODE -ne 0) { throw "Compile failed (exit $LASTEXITCODE)" }

if (Test-Path $outPath) {
    Write-Host "OK -> $outPath ($((Get-Item $outPath).Length) bytes)" -ForegroundColor Green
    Write-Host "复制到: $GameDir\BepInEx\plugins\"
} else {
    throw "Build failed: output not found"
}
