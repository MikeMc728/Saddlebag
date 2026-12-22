# Builds the Saddlebag installer (.msi), signs it, and optionally installs it here or publishes it as a GitHub release.
#   powershell -ExecutionPolicy Bypass -File tools\release.ps1             build + sign into publish\
#   powershell -ExecutionPolicy Bypass -File tools\release.ps1 -Install    ...and install/update it on this PC
#   powershell -ExecutionPolicy Bypass -File tools\release.ps1 -Publish    ...and make a GitHub release (needs the gh CLI, signed in)
#   ... -Publish -Winget   ...and send the new version to winget (microsoft/winget-pkgs; needs wingetcreate)
# Installed copies update themselves from the newest GitHub release, and only accept an installer signed with the
# release key (its public half is Updater.ReleaseKey). The private key is NOT in the repository:
#   default  %USERPROFILE%\.saddlebag\release-signing-key.pem   (make one with: saddlebag-cli release-keygen <file>)
param(
    [switch]$Install,
    [switch]$Publish,
    [switch]$Winget,
    [string]$Notes = '',
    [string]$Key = (Join-Path $env:USERPROFILE '.saddlebag\release-signing-key.pem'),
    [string]$GitHubRemote = 'github'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$out = Join-Path $repo 'publish'
$app = Join-Path $out 'app'
$cli = Join-Path $repo 'tools\Saddlebag.Cli\Saddlebag.Cli.csproj'

if ($Publish -and (git -C $repo status --porcelain)) { throw "Commit your changes first: a release must match a commit." }
if (-not (Test-Path $Key)) { throw "No release-signing key at $Key" }

Write-Host "Building Saddlebag (Release, single file)..."
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish (Join-Path $repo 'src\Saddlebag.App\Saddlebag.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o $app -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Get-ChildItem $app -Filter *.xml | Remove-Item  # API docs from packages, not needed to run

# App version = build time, yyyy.MM.dd.HHmm. Windows Installer versions are major(<256).minor(<256).build(<65536),
# so the installer gets yy.M.(day*1440 + minutes into the day): same order, always rising.
$version = ((Get-Item (Join-Path $app 'Saddlebag.exe')).VersionInfo.ProductVersion -split '\+')[0]
$t = [datetime]::ParseExact($version, 'yyyy.MM.dd.HHmm', $null)
$msiVersion = '{0}.{1}.{2}' -f ($t.Year - 2000), $t.Month, ($t.Day * 1440 + $t.Hour * 60 + $t.Minute)

Write-Host "Building the installer ($version, installer version $msiVersion)..."
dotnet build (Join-Path $repo 'installer\Saddlebag.Installer.wixproj') -c Release -nologo -v q `
    "-p:ProductVersion=$msiVersion" "-p:AppVersion=$version" "-p:AppDir=$app" "-p:OutputPath=$out\installer\"
if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }
$msi = Join-Path $out "Saddlebag-Setup-$version.msi"
Move-Item (Join-Path $out 'installer\Saddlebag-Setup.msi') $msi
Remove-Item (Join-Path $out 'installer') -Recurse -Force

Write-Host "Signing..."
dotnet run --project $cli -c Release -- release-sign $msi $Key
if ($LASTEXITCODE -ne 0) { throw "Signing failed" }
# The app must accept it: check against the public key compiled into the updater.
$updater = Get-Content (Join-Path $repo 'src\Saddlebag.App\Services\Updater.cs') -Raw
if ($updater -notmatch 'ReleaseKey =\s*"([^"]+)"') { throw "Can't find ReleaseKey in Updater.cs" }
dotnet run --project $cli -c Release --no-build -- release-verify $msi $Matches[1]
if ($LASTEXITCODE -ne 0) { throw "This key isn't the one installed copies trust (Updater.ReleaseKey)" }
Write-Host "Made $msi (+ .sig)" -ForegroundColor Green

if ($Publish) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw "Install the GitHub CLI (winget install GitHub.cli) and run: gh auth login" }
    $ghRepo = 'MikeMc728/Saddlebag'
    $commit = git -C $repo rev-parse HEAD
    Write-Host "Pushing $commit to $GitHubRemote..."
    # git reports progress on stderr, which Windows PowerShell 5.1 turns into a stopping error: judge by the exit code.
    $ErrorActionPreference = 'Continue'
    git -C $repo push $GitHubRemote HEAD:main 2>&1 | ForEach-Object { "$_" }
    $pushed = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($pushed -ne 0) { throw "Push to $GitHubRemote failed" }
    if (-not $Notes) { $Notes = "Saddlebag $version. Download Saddlebag-Setup-$version.msi and run it (no admin needed). Installed copies update themselves." }
    gh release create "v$version" $msi "$msi.sig" --repo $ghRepo --target $commit --title "Saddlebag $version" --notes $Notes
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
    Write-Host "Released v$version on GitHub." -ForegroundColor Green
}

if ($Winget) {
    if (-not $Publish) { throw "-Winget needs -Publish: winget points at the GitHub release." }
    if (-not (Get-Command wingetcreate -ErrorAction SilentlyContinue)) { throw "Install wingetcreate (winget install Microsoft.WingetCreate)" }
    # The installer's own codes and version, so winget recognises what's installed (Apps shows yy.M.n, not the release name).
    $wi = New-Object -ComObject WindowsInstaller.Installer
    $db = $wi.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $wi, @($msi, 0))
    function Get-MsiProperty([string]$name) {
        $v = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @("SELECT Value FROM Property WHERE Property='$name'"))
        $v.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $v, $null) | Out-Null
        $r = $v.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $v, $null)
        $r.GetType().InvokeMember('StringData', 'GetProperty', $null, $r, 1)
    }
    $productCode = Get-MsiProperty 'ProductCode'; $upgradeCode = Get-MsiProperty 'UpgradeCode'; $msiVersion = Get-MsiProperty 'ProductVersion'
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($db) | Out-Null
    $sha = (Get-FileHash $msi -Algorithm SHA256).Hash
    $url = "https://github.com/MikeMc728/Saddlebag/releases/download/v$version/Saddlebag-Setup-$version.msi"
    $id = 'MikeMc728.Saddlebag'
    $dir = Join-Path $out "winget\manifests\m\MikeMc728\Saddlebag\$version"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $today = Get-Date -Format 'yyyy-MM-dd'
    $template = Join-Path $repo 'packaging\winget'
    foreach ($f in Get-ChildItem $template -Filter '*.yaml') {
        $text = (Get-Content $f.FullName -Raw) -replace '__VERSION__', $version -replace '__URL__', $url -replace '__SHA256__', $sha `
            -replace '__PRODUCTCODE__', $productCode -replace '__UPGRADECODE__', $upgradeCode -replace '__MSIVERSION__', $msiVersion -replace '__DATE__', $today
        [System.IO.File]::WriteAllText((Join-Path $dir $f.Name), $text, (New-Object System.Text.UTF8Encoding $false))
    }
    winget validate --manifest $dir
    if ($LASTEXITCODE -ne 0) { throw "winget manifest validation failed: $dir" }
    $token = gh auth token
    wingetcreate submit --token $token --prtitle "New version: $id version $version" $dir
    if ($LASTEXITCODE -ne 0) { throw "wingetcreate submit failed" }
    Write-Host "Sent $version to winget (a pull request on microsoft/winget-pkgs)." -ForegroundColor Green
}

# Last: installing restarts Saddlebag, which then fetches the notes of the release it was updated to, so the
# release must be on GitHub by then (with -Publish).
if ($Install) {
    Write-Host "Installing on this PC..."
    # Close a running copy first (it may be hidden in the tray); --quit waits until it has gone.
    $installed = Join-Path $env:LOCALAPPDATA 'Programs\Saddlebag\Saddlebag.exe'
    if (Get-Process Saddlebag -ErrorAction SilentlyContinue) {
        & (Join-Path $app 'Saddlebag.exe') --quit | Out-Null
        Start-Sleep -Seconds 1
        Get-Process Saddlebag -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $installed } | Stop-Process -Force
    }
    $p = Start-Process msiexec.exe -ArgumentList "/i `"$msi`" /passive /norestart" -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "msiexec exit code $($p.ExitCode)" }
    Start-Process (Join-Path $env:LOCALAPPDATA 'Programs\Saddlebag\Saddlebag.exe')
    Write-Host "Saddlebag $version installed and started."
}
