# Downloads the pinned setup payloads and refuses any file whose SHA-256 does not match.
# The same hashes live in PrereqCatalog (C#) and installer\DualLcd.iss; DualLcd.Tests checks all three agree.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$dest = Join-Path $root 'installer\prereqs'
New-Item -ItemType Directory -Force -Path $dest | Out-Null

$items = @(
    @{
        Name = 'PawnIO_setup.exe'
        Url = 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe'
        Sha = '1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032'
    },
    @{
        Name = 'vdd-driver-x64.zip'
        Url = 'https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/26.12.3/VirtualDisplayDriver-x64.Driver.Only.zip'
        Sha = '9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066'
    }
)

foreach ($item in $items) {
    $path = Join-Path $dest $item.Name
    if (Test-Path $path) {
        $existing = (Get-FileHash -Algorithm SHA256 -Path $path).Hash.ToLowerInvariant()
        if ($existing -eq $item.Sha) {
            Write-Output "$existing  $($item.Name)"
            continue
        }
        Remove-Item -Force $path
    }
    $part = "$path.part"
    try {
        Invoke-WebRequest -Uri $item.Url -OutFile $part -UseBasicParsing
        $hash = (Get-FileHash -Algorithm SHA256 -Path $part).Hash.ToLowerInvariant()
        if ($hash -ne $item.Sha) {
            throw "$($item.Name) hash $hash does not match $($item.Sha)"
        }
        Move-Item -Force $part $path
    }
    finally {
        if (Test-Path $part) { Remove-Item -Force $part }
    }
    Write-Output "$hash  $($item.Name)"
}
