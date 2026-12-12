# Downloads one official prerequisite and refuses it unless the SHA-256 matches.
param(
    [Parameter(Mandatory = $true)][string]$Url,
    [Parameter(Mandatory = $true)][string]$Destination,
    [Parameter(Mandatory = $true)][string]$Sha256
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$expected = $Sha256.Trim().ToUpperInvariant()
if ($expected.Length -ne 64) {
    throw "SHA-256 must be 64 hex characters."
}

$dir = Split-Path -Parent $Destination
if ($dir -and -not (Test-Path $dir)) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}

if (-not $Url.StartsWith('https://')) { throw "Downloads must use https." }
$part = "$Destination.part"
try {
    Invoke-WebRequest -Uri $Url -OutFile $part -UseBasicParsing
    $actual = (Get-FileHash -Algorithm SHA256 -Path $part).Hash.ToUpperInvariant()
    if ($actual -ne $expected) {
        throw "SHA-256 mismatch for $Url. Expected $expected, got $actual."
    }
    Move-Item -Force $part $Destination
} finally {
    if (Test-Path $part) { Remove-Item -Force $part }
}

Write-Output $actual
