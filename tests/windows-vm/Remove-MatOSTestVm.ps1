#Requires -RunAsAdministrator
#Requires -Modules Hyper-V
<#
.SYNOPSIS
  Removes the test VM and its folder (its disk with everything in it). The ISO stays.
#>
param(
    [string]$Name = 'MatOS-Test',
    [string]$Folder = (Join-Path $env:PUBLIC 'Documents\Hyper-V\MatOS-Test')
)
$ErrorActionPreference = 'Stop'
if (Get-VM -Name $Name -ErrorAction SilentlyContinue) {
    Stop-VM -Name $Name -TurnOff -Force -ErrorAction SilentlyContinue
    Remove-VM -Name $Name -Force
}

if (Test-Path $Folder) { Remove-Item -Recurse -Force $Folder }
Write-Host "$Name and $Folder are removed."
