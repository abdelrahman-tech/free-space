# Checks the host against requirements.txt and installs what is missing (or too old) with winget.
# Usage: powershell -ExecutionPolicy Bypass -File scripts\install-requirements.ps1 [-CheckOnly] [-WithTests]
param([switch]$CheckOnly, [switch]$WithTests)
$requirements = @(
  @{ Name = '.NET SDK';   Minimum = [version]'10.0.100'; Command = 'dotnet'; Arguments = '--version'; WingetId = 'Microsoft.DotNet.SDK.10' },
  @{ Name = 'PostgreSQL'; Minimum = [version]'18.0';     Command = 'postgres'; Arguments = '--version'; WingetId = 'PostgreSQL.PostgreSQL.18' }
)
if ($WithTests) {
  $requirements += @{ Name = 'Node.js'; Minimum = [version]'22.0'; Command = 'node'; Arguments = '--version'; WingetId = 'OpenJS.NodeJS' }
  $requirements += @{ Name = 'Python';  Minimum = [version]'3.10'; Command = 'python'; Arguments = '--version'; WingetId = 'Python.Python.3.12' }
}
$missing = $false
foreach ($requirement in $requirements) {
  $installed = $null
  $found = Get-Command $requirement.Command -ErrorAction SilentlyContinue
  if ($found) {
    $text = (& $requirement.Command $requirement.Arguments 2>$null) -join ' '
    if ($text -match '(\d+(\.\d+)+)') { $installed = [version]$Matches[1] }
  }
  if ($installed -and $installed -ge $requirement.Minimum) { '{0,-12} {1,-10} OK' -f $requirement.Name, $installed; continue }
  '{0,-12} {1,-10} MISSING OR TOO OLD (need >= {2})' -f $requirement.Name, $installed, $requirement.Minimum
  $missing = $true
  if (-not $CheckOnly) { winget install --id $requirement.WingetId --exact --accept-source-agreements --accept-package-agreements }
}
if ($WithTests -and -not $CheckOnly -and (Get-Command npm -ErrorAction SilentlyContinue)) {
  Push-Location (Join-Path $PSScriptRoot '..\tests\FreeSpace.Web.Client.Tests'); npm install; npx playwright install chromium; Pop-Location
}
if (-not $missing) { 'All requirements are met.' } elseif ($CheckOnly) { 'Some requirements are missing (check-only: nothing installed).'; exit 1 } else { 'Open a new terminal and re-run to confirm the installation.' }
