#Requires -RunAsAdministrator
#Requires -Modules Hyper-V
<#
.SYNOPSIS
  A Windows 11 VM in Hyper-V for a real test of the Windows installer (docs/WINDOWS.md "Testing"): nested virtualization (WSL 2 runs inside), TPM and
  Secure Boot (Windows 11 wants them), static memory (nested virtualization needs it), the Default Switch, Guest Services (Copy-VMFile).

.EXAMPLE
  .\New-MatOSTestVm.ps1 -IsoPath D:\iso\Win11_25H2_English_x64.iso
  Creates the VM "MatOS-Test", starts it from the ISO and opens its console: install Windows there (a local account; "I don't have a product key").
#>
param(
    [Parameter(Mandatory)][string]$IsoPath,
    [string]$Name = 'MatOS-Test',
    [string]$Folder = (Join-Path $env:PUBLIC 'Documents\Hyper-V\MatOS-Test'),
    [int]$MemoryGB = 8,
    [int]$Processors = 4,
    [int]$DiskGB = 80,
    [string]$Switch = 'Default Switch'
)
$ErrorActionPreference = 'Stop'
# a log beside the user's temp files: what failed can be read afterwards, also from a shell that is not elevated
Start-Transcript -Path (Join-Path $env:TEMP 'MatOS-TestVm.log') -Force | Out-Null
trap { Write-Host "FAILED: $($_.Exception.Message)`n$($_.InvocationInfo.PositionMessage)" -ForegroundColor Red; Stop-Transcript | Out-Null; break }

if (-not (Test-Path $IsoPath)) { throw "The ISO $IsoPath does not exist." }
if (Get-VM -Name $Name -ErrorAction SilentlyContinue) { throw "A VM named $Name exists already (Remove-MatOSTestVm.ps1 removes it)." }
if (-not (Get-VMSwitch -Name $Switch -ErrorAction SilentlyContinue)) { throw "The virtual switch '$Switch' does not exist; pass -Switch with one of: $((Get-VMSwitch).Name -join ', ')" }

$freeGB = [math]::Floor((Get-PSDrive ($Folder.Substring(0, 1))).Free / 1GB)
$memoryFreeGB = [math]::Floor((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB)
Write-Host "Free: $freeGB GB on $($Folder.Substring(0, 2)), $memoryFreeGB GB of memory. The VM takes up to $DiskGB GB (it grows) and $MemoryGB GB of memory while it runs."
# the memory is static (nested virtualization needs it): without enough free the VM would be made but would not start
if ($memoryFreeGB -lt $MemoryGB) { throw "Only $memoryFreeGB GB of memory free, the VM needs $MemoryGB GB: quit Docker Desktop (it holds several GB) or pass -MemoryGB $([math]::Max(4, $memoryFreeGB - 1))." }
if ($freeGB -lt 40) { Write-Warning "Less than 40 GB free: Windows, WSL and MatOS inside need about 35 GB." }

New-Item -ItemType Directory -Force -Path $Folder | Out-Null
$vhd = Join-Path $Folder "$Name.vhdx"
New-VM -Name $Name -Generation 2 -MemoryStartupBytes ($MemoryGB * 1GB) -NewVHDPath $vhd -NewVHDSizeBytes ($DiskGB * 1GB) -Path $Folder -SwitchName $Switch | Out-Null
Set-VM -Name $Name -ProcessorCount $Processors -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Standard
# WSL 2 inside the VM needs the virtualization extensions of the processor; the network of nested guests needs MAC spoofing
Set-VMProcessor -VMName $Name -ExposeVirtualizationExtensions $true
Get-VMNetworkAdapter -VMName $Name | Set-VMNetworkAdapter -MacAddressSpoofing On
# Windows 11: Secure Boot and a TPM
Set-VMFirmware -VMName $Name -SecureBootTemplate MicrosoftWindows
Set-VMKeyProtector -VMName $Name -NewLocalKeyProtector
Enable-VMTPM -VMName $Name
Enable-VMIntegrationService -VMName $Name -Name 'Guest Service Interface'
$dvd = Add-VMDvdDrive -VMName $Name -Path $IsoPath -Passthru
Set-VMFirmware -VMName $Name -FirstBootDevice $dvd

Start-VM -Name $Name
Start-Process vmconnect.exe -ArgumentList 'localhost', $Name
Write-Host @"

The VM $Name runs and its console is open. Press a key when it says "Press any key to boot from CD or DVD", then install Windows 11:
  - "I don't have a product key", Windows 11 Pro
  - a local account (Windows 11 Pro: "Sign-in options" > "Domain join instead", or press Shift+F10 and run OOBE\BYPASSNRO before the network step)
When Windows runs: .\Copy-MatOSSetupToVm.ps1 -Exe <MatOS-Setup.exe>, then run it on the VM's desktop.
"@
Stop-Transcript | Out-Null
