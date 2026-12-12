<#
.SYNOPSIS
    Intune Win32 app - uninstall command for WinAutoRepair that keeps working after self-updates.

.DESCRIPTION
    Every WinAutoRepair.msi version has a new ProductCode (MajorUpgrade), so an uninstall command
    such as  msiexec /x {ProductCode}  stops working once the agent has updated itself.
    This script finds every installed WinAutoRepair product through the fixed UpgradeCode and
    removes it silently.

    Intune uninstall command (the script is packaged inside WinAutoRepair.intunewin):
        powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1

    Exit codes: 0 = removed or not installed, 3010 = removed and restart required,
    any other value = msiexec error code.

    ASCII only on purpose.

.PARAMETER LogDirectory
    Optional folder for verbose msiexec logs (WinAutoRepair-Uninstall-<ProductCode>.log).

.NOTES
    https://github.com/sesantanajr/Intune-WinAutoRepair
#>
[CmdletBinding()]
param(
    [string]$LogDirectory
)

$UpgradeCode = '{7E6A94D8-4C3B-49A2-9E15-8D2B1F54C201}'
$exitCode = 0

try {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $products = @($installer.RelatedProducts($UpgradeCode))
    if ($products.Count -eq 0) {
        Write-Output 'WinAutoRepair is not installed.'
        exit 0
    }

    $msiexec = Join-Path $env:SystemRoot 'System32\msiexec.exe'
    foreach ($productCode in $products) {
        $arguments = "/x $productCode /qn /norestart"
        if ($LogDirectory) {
            $null = New-Item -ItemType Directory -Path $LogDirectory -Force
            $arguments += ' /l*v "' + (Join-Path $LogDirectory ("WinAutoRepair-Uninstall-{0}.log" -f $productCode.Trim('{}'))) + '"'
        }

        $proc = Start-Process -FilePath $msiexec -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
        Write-Output ("msiexec /x {0} -> {1}" -f $productCode, $proc.ExitCode)

        switch ($proc.ExitCode) {
            0     { }
            1605  { }                                          # already removed
            3010  { if ($exitCode -eq 0) { $exitCode = 3010 } }
            1641  { if ($exitCode -eq 0) { $exitCode = 3010 } }
            default { $exitCode = $proc.ExitCode }
        }
    }
}
catch {
    Write-Output ("Uninstall failed: {0}" -f $_.Exception.Message)
    exit 1
}

exit $exitCode
