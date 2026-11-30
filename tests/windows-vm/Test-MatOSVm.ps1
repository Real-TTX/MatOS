#Requires -RunAsAdministrator
#Requires -Modules Hyper-V
<#
.SYNOPSIS
  Checks an install of MatOS in the test VM from the host, through PowerShell Direct (no network to the VM needed), and what the setup window cannot show:
    - what the setup left: the distribution MatOS, the tasks, HKLM\SOFTWARE\MatOS, Installed apps, the Start menu entry, /healthz inside the VM
    - the network: /healthz of the VM's address from the host (mirrored networking and the Hyper-V firewall rule, or the port forwarding of Windows 10)
    - -Reboot: the VM restarts and nobody signs in; MatOS must answer anyway (the task \MatOS\Start with logon type S4U, before sign-in)
  The credential is the VM's local account (Get-Credential asks; it is used for PowerShell Direct only and kept nowhere).

.EXAMPLE
  .\Test-MatOSVm.ps1            # after the install
  .\Test-MatOSVm.ps1 -Reboot    # then the start before sign-in
#>
param(
    [string]$Name = 'MatOS-Test',
    [int]$Port = 8030,
    [switch]$Reboot,
    [pscredential]$Credential = (Get-Credential -Message "The local account of the VM $Name")
)
$ErrorActionPreference = 'Stop'
$results = [System.Collections.Generic.List[object]]::new()
function Add-Result([string]$Check, [bool]$Ok, [string]$Detail) {
    $results.Add([pscustomobject]@{ Check = $Check; Result = $(if ($Ok) { 'ok' } else { 'FAILED' }); Detail = $Detail })
}

function Invoke-InVm([scriptblock]$Script, [object[]]$Arguments = @()) {
    Invoke-Command -VMName $Name -Credential $Credential -ScriptBlock $Script -ArgumentList $Arguments
}

function Wait-Healthy([int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $answer = Invoke-InVm { param($p) (Invoke-WebRequest "http://localhost:$p/healthz" -UseBasicParsing -TimeoutSec 5).Content } $Port
            if ($answer -like 'ok*') { return $answer }
        } catch { }
        Start-Sleep -Seconds 10
    }
    return $null
}

if ($Reboot) {
    Write-Host "Restarting $Name; do not sign in to it ..."
    Restart-VM -Name $Name -Force -Wait -For Heartbeat
    $started = Get-Date
    # PowerShell Direct answers before anyone signs in; the task \MatOS\Start (S4U, at boot) has to bring MatOS up by itself
    $answer = Wait-Healthy 600
    Add-Result 'MatOS answers after a restart, nobody signed in' ($null -ne $answer) $(if ($answer) { "$answer after $([int]((Get-Date) - $started).TotalSeconds) s" } else { 'no answer within 10 minutes: the start before sign-in does not work (see C:\ProgramData\MatOS\logs\service.log)' })
    $sessions = Invoke-InVm { (quser 2>$null | Select-Object -Skip 1) -join '; ' }
    Add-Result 'Nobody was signed in' ([string]::IsNullOrWhiteSpace($sessions)) $(if ($sessions) { $sessions } else { 'no session' })
}

$inside = Invoke-InVm {
    param($p)
    $env:WSL_UTF8 = '1'
    [pscustomobject]@{
        Distros     = (wsl.exe --list --verbose 2>&1 | Out-String).Trim()
        Tasks       = (Get-ScheduledTask -TaskPath '\MatOS\' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.TaskName) [$($_.State), $($_.Principal.LogonType)]" }) -join '; '
        State       = (Get-ItemProperty 'HKLM:\SOFTWARE\MatOS' -ErrorAction SilentlyContinue | Select-Object Version, Port, Docker, Lan, MatOSInstalled, ResumePending | Out-String).Trim()
        Entry       = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MatOS' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.DisplayName) $($_.DisplayVersion): $($_.UninstallString)" })
        StartMenu   = Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\MatOS.lnk"
        Healthz     = $(try { (Invoke-WebRequest "http://localhost:$p/healthz" -UseBasicParsing -TimeoutSec 5).Content } catch { $_.Exception.Message })
        HyperVRule  = (Get-NetFirewallHyperVRule -Name MatOS -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name) $($_.LocalPorts)" })
        WslConfig   = Get-Content "$env:USERPROFILE\.wslconfig" -ErrorAction SilentlyContinue | Out-String
        Build       = [Environment]::OSVersion.Version.Build
        SetupLog    = Get-Content "$env:ProgramData\MatOS\logs\setup.log" -Tail 5 -ErrorAction SilentlyContinue | Out-String
        ServiceLog  = Get-Content "$env:ProgramData\MatOS\logs\service.log" -Tail 5 -ErrorAction SilentlyContinue | Out-String
    }
} $Port

Add-Result 'Distribution MatOS (WSL 2)' ($inside.Distros -match 'MatOS\s+\w+\s+2') $inside.Distros.Replace("`r`n", ' | ')
Add-Result 'Tasks \MatOS\Start (S4U) and Start at sign-in' ($inside.Tasks -match 'Start \[.*S4U' -and $inside.Tasks -match 'Start at sign-in') $inside.Tasks
Add-Result 'No resume task left' ($inside.Tasks -notmatch 'Resume setup') $inside.Tasks
Add-Result 'State HKLM\SOFTWARE\MatOS' ($inside.State -match 'MatOSInstalled\s*:\s*1') $inside.State.Replace("`r`n", ' | ')
Add-Result 'Entry in Installed apps' ($inside.Entry -like 'MatOS *--uninstall*') "$($inside.Entry)"
Add-Result 'Start menu entry' ([bool]$inside.StartMenu) "$($inside.StartMenu)"
Add-Result '/healthz inside the VM' ($inside.Healthz -like 'ok*') "$($inside.Healthz)"
if ($inside.Build -ge 22621) {
    Add-Result 'Hyper-V firewall rule MatOS' ($null -ne $inside.HyperVRule) "$($inside.HyperVRule)"
    Add-Result '.wslconfig networkingMode=mirrored' ($inside.WslConfig -match 'networkingMode=mirrored') $inside.WslConfig.Trim().Replace("`r`n", ' | ')
}

$address = (Get-VMNetworkAdapter -VMName $Name).IPAddresses | Where-Object { $_ -match '^\d+\.\d+\.\d+\.\d+$' } | Select-Object -First 1
try {
    $fromHost = (Invoke-WebRequest "http://${address}:$Port/healthz" -UseBasicParsing -TimeoutSec 10).Content
} catch { $fromHost = $_.Exception.Message }
Add-Result "/healthz from the host (the network: http://${address}:$Port)" ($fromHost -like 'ok*') "$fromHost"

$results | Format-Table -AutoSize -Wrap
Write-Host "setup.log:`n$($inside.SetupLog)`nservice.log:`n$($inside.ServiceLog)"
if ($results.Result -contains 'FAILED') { exit 1 }
