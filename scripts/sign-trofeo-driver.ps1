# Builds and signs the catalog for installer\drivers\dual-lcd-trofeo.inf (WinUSB for the
# Trofeo 0416:5408/5409 only). Route B beta signing: a fresh self-signed code-signing
# certificate per build; its public .cer ships in the installer and the helper adds it
# to the machine's Trusted Publishers right before it installs the driver (and removes
# it again on uninstall). A public release should replace this with an EV certificate
# and Microsoft attestation signing (see installer\drivers\SIGNING.md).
param(
    [string]$PfxPath = $env:TROFEO_SIGN_PFX,
    [string]$PfxPassword = $env:TROFEO_SIGN_PASSWORD
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$drivers = Join-Path $root 'installer\drivers'
$inf = Join-Path $drivers 'dual-lcd-trofeo.inf'
$cat = Join-Path $drivers 'dual-lcd-trofeo.cat'
$cer = Join-Path $drivers 'dual-lcd-trofeo.cer'
if (-not (Test-Path $inf)) { throw "Missing $inf" }

function Find-Kit([string]$name) {
    $cmd = Get-Command $name -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $kits = 'C:\Program Files (x86)\Windows Kits\10\bin'
    $hit = Get-ChildItem -Path $kits -Recurse -Filter $name -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match '\\x64\\|\\x86\\' } | Sort-Object FullName -Descending | Select-Object -First 1
    if ($hit) { return $hit.FullName }
    throw "$name was not found. Install the Windows SDK / WDK."
}

$inf2cat = Find-Kit 'Inf2Cat.exe'
$signtool = Find-Kit 'signtool.exe'

if (Test-Path $cat) { Remove-Item -Force $cat }
& $inf2cat /driver:$drivers /os:10_X64,10_RS5_X64,10_VB_X64,ServerRS5_X64 /uselocaltime
if ($LASTEXITCODE -ne 0) { throw "Inf2Cat failed: $LASTEXITCODE" }
if (-not (Test-Path $cat)) { throw "Inf2Cat did not write $cat" }

$created = $null
if ([string]::IsNullOrWhiteSpace($PfxPath)) {
    $created = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Dual LCD Trofeo Driver (beta)' -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy Exportable -NotAfter (Get-Date).AddYears(5)
    $thumb = $created.Thumbprint
}
else {
    $secure = ConvertTo-SecureString -String $PfxPassword -AsPlainText -Force
    $imported = Import-PfxCertificate -FilePath $PfxPath -CertStoreLocation Cert:\CurrentUser\My -Password $secure
    $thumb = $imported.Thumbprint
}
& $signtool sign /fd SHA256 /sha1 $thumb /s My /t http://timestamp.digicert.com $cat
if ($LASTEXITCODE -ne 0) { throw "signtool failed: $LASTEXITCODE" }

$certificate = Get-Item "Cert:\CurrentUser\My\$thumb"
Export-Certificate -Cert $certificate -FilePath $cer -Type CERT | Out-Null
if ($created) { Remove-Item -Force "Cert:\CurrentUser\My\$thumb" }
Write-Output "Signed $cat; public certificate $cer"
