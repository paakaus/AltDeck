# Builds RuneLiteSwapper.exe and packages a release:
#   dist\RuneLite-Account-Swapper-<version>.zip         exe + README (what you share)
#   dist\RuneLite-Account-Swapper-<version>-source.zip  source, so people can check what it does
# Contains no personal data: only the build output and the files listed below.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

cmd /c "`"$PSScriptRoot\build.bat`"" | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

$version = (Get-Item .\RuneLiteSwapper.exe).VersionInfo.ProductVersion
$name = "RuneLite-Account-Swapper-$version"
$dist = Join-Path $PSScriptRoot 'dist'
$stage = Join-Path $dist $name
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

Copy-Item .\RuneLiteSwapper.exe, .\README.txt $stage
$zip = Join-Path $dist "$name.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$stage\*" -DestinationPath $zip

$src = Join-Path $dist "$name-source.zip"
if (Test-Path $src) { Remove-Item $src -Force }
Compress-Archive -Path RuneLiteSwapper.cs, Styles.xaml, MainWindow.xaml, Dialog.xaml, OptionsDialog.xaml, app.ico, make-icon.ps1, build.bat, make-release.ps1, README.txt -DestinationPath $src

$hash = (Get-FileHash .\RuneLiteSwapper.exe -Algorithm SHA256).Hash
Set-Content (Join-Path $dist "$name.sha256.txt") "$hash  RuneLiteSwapper.exe"

# Paste into the GitHub release. The in-app updater refuses a release whose notes lack this SHA-256.
Set-Content (Join-Path $dist "$name-release-notes.md") @"
RuneLite Account Swapper $version

Download $name.zip, unzip it and run RuneLiteSwapper.exe.
Windows may warn that it's unrecognised because the app isn't code-signed: click More info > Run anyway.
Already installed? Use the Check for updates button (download arrow) in the app.

SHA-256 of RuneLiteSwapper.exe:
$hash
"@
Remove-Item $stage -Recurse -Force

"Release $version"
"  $zip"
"  $src"
"  RuneLiteSwapper.exe SHA-256: $hash"
