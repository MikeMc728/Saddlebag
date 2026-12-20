# Builds the installer and installs (or updates) Saddlebag on this PC, then starts it. No admin needed.
#   powershell -ExecutionPolicy Bypass -File tools\install.ps1
# Same as tools\release.ps1 -Install (see there). Mail, accounts and settings in %LOCALAPPDATA%\Saddlebag are never touched.
& (Join-Path $PSScriptRoot 'release.ps1') -Install @args
