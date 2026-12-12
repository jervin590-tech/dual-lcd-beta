# Per-user logon task. Pass -Elevated only when PawnIO CPU sensors should start with admin rights.
param(
    [string]$Exe = "$env:LOCALAPPDATA\Programs\Dual LCD\DualLcd.exe",
    [switch]$Elevated,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
$task = 'DualLcdStartup'
if ($Remove) {
    schtasks /Delete /TN $task /F
    return
}
if (-not (Test-Path $Exe)) {
    Write-Error "DualLcd.exe was not found at $Exe"
}
$level = 'Limited'
if ($Elevated) { $level = 'Highest' }
schtasks /Create /TN $task /TR "`"$Exe`" --startup" /SC ONLOGON /RL $level /F | Out-Null
Write-Host "Registered $task -> $Exe --startup"
