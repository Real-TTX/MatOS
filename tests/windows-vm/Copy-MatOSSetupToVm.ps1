#Requires -RunAsAdministrator
#Requires -Modules Hyper-V
<#
.SYNOPSIS
  Copies MatOS-Setup.exe onto the public desktop of the test VM (Guest Services; no network share, no download in the VM).

.EXAMPLE
  .\Copy-MatOSSetupToVm.ps1 -Exe ..\..\publish\MatOS.Installer.exe
#>
param(
    [Parameter(Mandatory)][string]$Exe,
    [string]$Name = 'MatOS-Test'
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path $Exe).Path
Copy-VMFile -Name $Name -SourcePath $source -DestinationPath 'C:\Users\Public\Desktop\MatOS-Setup.exe' -CreateFullPath -FileSource Host -Force
Write-Host "MatOS-Setup.exe is on the desktop of $Name (SHA-256 $((Get-FileHash $source).Hash.ToLowerInvariant()))."
