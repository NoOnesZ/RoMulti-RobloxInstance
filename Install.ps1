param(
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA "Programs\RoMulti"),
    [string]$StartMenuRoot = [Environment]::GetFolderPath("Programs")
)

$ErrorActionPreference = "Stop"

$source = Join-Path $PSScriptRoot "RoMulti.exe"
if (!(Test-Path -LiteralPath $source -PathType Leaf)) {
    throw "Extract every file from the ZIP before running Install.cmd."
}

$InstallRoot = [IO.Path]::GetFullPath($InstallRoot)
$destination = Join-Path $InstallRoot "RoMulti.exe"
$running = Get-Process -Name RoMulti -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -eq $destination }
if ($running) {
    throw "Choose Exit RoMulti in the tray before installing this update."
}

[IO.Directory]::CreateDirectory($InstallRoot) | Out-Null
[IO.Directory]::CreateDirectory($StartMenuRoot) | Out-Null
$temporary = Join-Path $InstallRoot ("RoMulti-" + [Guid]::NewGuid().ToString("N") + ".tmp")
try {
    [IO.File]::Copy($source, $temporary)
    if (Test-Path -LiteralPath $destination -PathType Leaf) {
        $backup = $temporary + ".bak"
        [IO.File]::Replace($temporary, $destination, $backup)
        Remove-Item -LiteralPath $backup
    } else {
        [IO.File]::Move($temporary, $destination)
    }
} finally {
    if (Test-Path -LiteralPath $temporary -PathType Leaf) {
        Remove-Item -LiteralPath $temporary
    }
}

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path $StartMenuRoot "RoMulti.lnk"))
$shortcut.TargetPath = $destination
$shortcut.WorkingDirectory = $InstallRoot
$shortcut.Description = "RoMulti Roblox Instance Manager"
$shortcut.Save()

Write-Host "RoMulti installed. Open RoMulti from the Start menu."
