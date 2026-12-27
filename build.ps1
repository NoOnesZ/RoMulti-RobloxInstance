param([string]$OutExe)

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$framework = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $framework "csc.exe"
$wpf = Join-Path $framework "WPF"
$manifest = Join-Path $root "app.manifest"
$icon = Join-Path $root "app.ico"
$out = if ($OutExe) {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutExe)
} else {
    Join-Path $root "RoMulti.exe"
}

if (!(Test-Path -LiteralPath $csc -PathType Leaf)) {
    throw "The x64 .NET Framework C# compiler was not found: $csc"
}

$refs = @(
    "/r:$wpf\PresentationFramework.dll",
    "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\WindowsBase.dll",
    "/r:$framework\System.Xaml.dll",
    "/r:$framework\System.Windows.Forms.dll",
    "/r:$framework\System.Drawing.dll",
    "/r:$framework\System.Core.dll",
    "/r:$framework\System.Net.Http.dll",
    "/r:$framework\System.Web.Extensions.dll",
    "/r:$framework\System.IO.Compression.dll",
    "/r:$framework\System.IO.Compression.FileSystem.dll",
    "/r:$framework\System.ServiceProcess.dll",
    "/r:$wpf\WindowsFormsIntegration.dll"
)

$sources = @("AssemblyInfo", "NativeMethods", "Models", "ExtensionApi", "ExtensionInstaller", "ExtensionManager", "ExtensionHostContext", "AppUpdater", "InstanceSessionStore", "GameBookmarkStore", "RobloxGraphicsSettings", "RobloxLogWatcher", "WindowStageLayout", "StageDocking", "GpuBoostEngine", "AfkOptimizer", "AntiAfkKeeper", "PhysicalInputMonitor", "RobloxHandleEngine", "BackgroundSetup", "BackgroundView", "SessionTask", "DesktopCards", "Icons", "ThemePalette", "SessionRules", "SessionLink", "SessionWindow", "BackgroundRules", "BackgroundDesktop", "MainWindow", "MainWindow.Theme", "MainWindow.Windows", "MainWindow.Desktops", "MainWindow.Docking", "MainWindow.Extensions", "Program") |
    ForEach-Object { Join-Path $root "src\$_.cs" }

$cscArgs = @(
    "/nologo",
    "/warn:4",
    "/warnaserror+",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/debug-",
    "/filealign:512",
    "/win32manifest:$manifest",
    "/out:$out"
)
if (Test-Path -LiteralPath $icon -PathType Leaf) {
    $cscArgs += "/win32icon:$icon"
}
$cscArgs += $refs
$cscArgs += $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

Write-Host "Built the RoMulti instance manager: $out"
