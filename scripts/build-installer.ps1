# Publishes Dual LCD, builds the Inno Setup installer when iscc is available,
# writes the portable zip, and records SHA-256 checksums.
param(
    [switch]$SkipTests,
    [switch]$RequireIscc,
    # Optional Authenticode certificate (CI passes secrets.SIGN_PFX here). Unsigned builds still work.
    [string]$SignPfx = $env:DUALLCD_SIGN_PFX,
    [string]$SignPassword = $env:DUALLCD_SIGN_PASSWORD
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root

function Invoke-Authenticode([string[]]$Files) {
    if ([string]::IsNullOrWhiteSpace($SignPfx)) { return }
    $signtool = (Get-Command signtool.exe -ErrorAction SilentlyContinue).Source
    if (-not $signtool) {
        $signtool = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin' -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $signtool) { throw 'signtool.exe was not found.' }
    foreach ($file in $Files) {
        & $signtool sign /f $SignPfx /p $SignPassword /fd sha256 /tr http://timestamp.digicert.com /td sha256 $file
        if ($LASTEXITCODE -ne 0) { throw "signtool failed on $file" }
    }
}

function Assert-NoUsbLcdName {
    $base = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
    $roots = @((Join-Path $base 'dist'), (Join-Path $base 'dist\win-x64'))
    foreach ($dir in $roots) {
        if (-not (Test-Path $dir)) { continue }
        Get-ChildItem -Path $dir -Recurse -File | ForEach-Object {
            if ($_.Name -match 'USBLCD') {
                throw "Output name $($_.FullName) must not contain USBLCD."
            }
        }
    }
}

if (-not $SkipTests) {
    dotnet test DualLcd.sln -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed: $LASTEXITCODE" }
}

$publish = Join-Path $root 'dist\win-x64'
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
dotnet publish src/DualLcd.App/DualLcd.App.csproj -c Release -r win-x64 --self-contained true -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $LASTEXITCODE" }
dotnet publish src/DualLcd.Helper/DualLcd.Helper.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $publish
if ($LASTEXITCODE -ne 0) { throw "helper publish failed: $LASTEXITCODE" }
$helper = Join-Path $publish 'DualLcd.Helper.exe'
if (-not (Test-Path $helper)) { throw "Publish did not produce DualLcd.Helper.exe." }
& $helper --self-test
if ($LASTEXITCODE -ne 0) { throw "DualLcd.Helper.exe --self-test failed: $LASTEXITCODE" }
$exeEarly = Join-Path $publish 'DualLcd.exe'
Invoke-Authenticode @($exeEarly, $helper)
# The app only launches the elevated helper when its SHA-256 matches this file (computed after signing).
$helperHash = (Get-FileHash -Algorithm SHA256 -Path $helper).Hash.ToLowerInvariant()
Set-Content -Path "$helper.sha256" -Value "$helperHash  DualLcd.Helper.exe" -Encoding ascii -NoNewline

$exe = Join-Path $publish 'DualLcd.exe'
if (-not (Test-Path $exe)) { throw "Publish did not produce DualLcd.exe." }

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$zip = Join-Path $dist 'DualLcd-win-x64-portable.zip'
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip

$isccPath = $null
$isccCmd = Get-Command iscc -ErrorAction SilentlyContinue
if ($isccCmd) { $isccPath = $isccCmd.Source }
if (-not $isccPath) {
    $candidate = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
    if (Test-Path $candidate) { $isccPath = $candidate }
}
$setup = Join-Path $dist 'DualLcd-Setup.exe'
if ($isccPath) {
    foreach ($required in @('installer\prereqs\PawnIO_setup.exe', 'installer\prereqs\vdd-driver-x64.zip', 'installer\drivers\dual-lcd-trofeo.cat')) {
        if (-not (Test-Path (Join-Path $root $required))) { throw "Missing $required. Run scripts\fetch-prereqs.ps1 and scripts\sign-trofeo-driver.ps1." }
    }
    & $isccPath (Join-Path $root 'installer\DualLcd.iss')
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed: $LASTEXITCODE" }
    if (-not (Test-Path $setup)) { throw "ISCC did not write $setup" }
    Invoke-Authenticode @($setup)
}
elseif ($RequireIscc) {
    throw 'iscc was not found. Install Inno Setup 6 and re-run.'
}
else {
    Write-Warning 'iscc was not found. The portable zip was built; the .exe installer was not.'
}

$sums = Join-Path $dist 'SHA256SUMS.txt'
$lines = @()
foreach ($path in @($setup, $zip)) {
    if (Test-Path $path) {
        $hash = (Get-FileHash -Algorithm SHA256 -Path $path).Hash.ToLowerInvariant()
        $lines += "$hash  $(Split-Path -Leaf $path)"
    }
}
Set-Content -Path $sums -Value ($lines -join "`n") -Encoding ascii
Assert-NoUsbLcdName
Write-Output "Wrote $sums"
Get-Content $sums
