# Builds a self-contained DualLcd folder and a zip. Does not bundle VDD or PawnIO.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Set-Location $root
dotnet publish src/DualLcd.App -c Release -r win-x64 --self-contained true -o dist/win-x64
$zip = Join-Path $root 'dist/DualLcd-win-x64-portable.zip'
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $root 'dist/win-x64/*') -DestinationPath $zip
Write-Host "Wrote $zip"
Write-Host 'The process name inside the zip is DualLcd.exe.'
