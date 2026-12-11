$ErrorActionPreference = "Stop"

$output = Join-Path $PSScriptRoot "build"
[IO.Directory]::CreateDirectory($output) | Out-Null
$exe = Join-Path $output "RoMulti.exe"
& (Join-Path $PSScriptRoot "build.ps1") -OutExe $exe

$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
$zip = Join-Path $output ("RoMulti-" + $version + "-x64.zip")
$files = @($exe) + (@("Install.cmd", "Install.ps1", "README.md", "LICENSE") |
    ForEach-Object { Join-Path $PSScriptRoot $_ })
Compress-Archive -LiteralPath $files -DestinationPath $zip -CompressionLevel Optimal -Force

$hash = Get-FileHash -LiteralPath $zip -Algorithm SHA256
Write-Host "Built $zip"
Write-Host ("SHA256 " + $hash.Hash)
