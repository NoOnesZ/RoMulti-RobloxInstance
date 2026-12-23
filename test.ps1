$ErrorActionPreference = "Stop"
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$testRoot = Join-Path $tempRoot ("RoMulti-Regression-" + [Guid]::NewGuid().ToString("N"))
[IO.Directory]::CreateDirectory($testRoot) | Out-Null
$framework = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$compiler = Join-Path $framework "csc.exe"
$src = Join-Path $PSScriptRoot "src"
$tests = Join-Path $PSScriptRoot "tests"
$commonRefs = @("/r:$framework\System.Windows.Forms.dll", "/r:$framework\System.Drawing.dll")

try {
    $focusExe = Join-Path $testRoot "Focus.exe"
    $focusSources = @("AntiAfkKeeper.cs", "Models.cs") | ForEach-Object { Join-Path $src $_ }
    & $compiler /nologo /platform:x64 "/out:$focusExe" @commonRefs @focusSources (Join-Path $tests "FocusRegressionTests.cs")
    if ($LASTEXITCODE -ne 0) { throw "Focus regression build failed." }
    & $focusExe
    if ($LASTEXITCODE -ne 0) { throw "Focus regressions failed." }

    $stateExe = Join-Path $testRoot "State.exe"
    $stateSources = Get-ChildItem -LiteralPath $src -Filter "*.cs" -File | Select-Object -ExpandProperty FullName
    $wpf = Join-Path $framework "WPF"
    $stateRefs = $commonRefs + @(
        "/r:$wpf\PresentationFramework.dll", "/r:$wpf\PresentationCore.dll",
        "/r:$wpf\WindowsBase.dll", "/r:$framework\System.Xaml.dll",
        "/r:$framework\System.Net.Http.dll", "/r:$framework\System.Web.Extensions.dll",
        "/r:$framework\System.IO.Compression.dll", "/r:$framework\System.IO.Compression.FileSystem.dll",
        "/r:$framework\System.ServiceProcess.dll", "/r:$wpf\WindowsFormsIntegration.dll"
    )
    & $compiler /nologo /platform:x64 "/out:$stateExe" /main:RoMulti.StateRegressionTests @stateRefs @stateSources (Join-Path $tests "StateRegressionTests.cs")
    if ($LASTEXITCODE -ne 0) { throw "State regression build failed." }
    & $stateExe $testRoot
    if ($LASTEXITCODE -ne 0) { throw "State regressions failed." }

    $extExe = Join-Path $testRoot "Extensions.exe"
    & $compiler /nologo /platform:x64 "/out:$extExe" /main:RoMulti.ExtensionRegressionTests @stateRefs @stateSources (Join-Path $tests "ExtensionRegressionTests.cs")
    if ($LASTEXITCODE -ne 0) { throw "Extension regression build failed." }
    & $extExe $testRoot
    if ($LASTEXITCODE -ne 0) { throw "Extension regressions failed." }

    $bgExe = Join-Path $testRoot "Background.exe"
    & $compiler /nologo /platform:x64 "/out:$bgExe" /main:RoMulti.BackgroundRegressionTests @stateRefs @stateSources (Join-Path $tests "BackgroundRegressionTests.cs")
    if ($LASTEXITCODE -ne 0) { throw "Background regression build failed." }
    & $bgExe $testRoot
    if ($LASTEXITCODE -ne 0) { throw "Background regressions failed." }
}
finally {
    $resolved = (Resolve-Path -LiteralPath $testRoot).ProviderPath
    if ($resolved.StartsWith($tempRoot + "\RoMulti-Regression-", [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
