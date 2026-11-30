# MatOS on Windows: the installer

One program, `MatOS-Setup-<version>.exe` (attached to every GitHub release of `main`), takes a Windows 10/11 PC from nothing to a running MatOS:
WSL 2, a Docker Engine of its own, MatOS from the release compose, the start with Windows, a Start menu entry and an entry in *Installed apps*. At the
end MatOS opens in the browser at `http://localhost:8030` and its first start (`/Setup`) takes over.

![The setup window: Welcome with the checks of this computer](images/windows-setup.png)

## The decision: a Docker Engine of its own, no Docker Desktop

Chosen by the owner on 2026-11-30 (option A). The comparison:

| | **A: Docker Engine in a WSL 2 distribution of MatOS** (chosen) | B: Docker Desktop, installed silently |
|---|---|---|
| Licence | Docker Engine is Apache 2.0: free for everyone | Free for individuals and small companies; companies with 250+ employees or more than $10M revenue need a paid subscription, and a silent install would accept Docker's agreement for them |
| Start | With Windows, before anyone signs in (a task at boot): MatOS is a server | Only after a user signs in (no service mode): after a reboot MatOS stays down until someone logs in |
| Size, look | About 4 MB of Alpine plus Docker's packages, no window of its own | About 600 MB, a window, update prompts |
| Network | Windows 11 22H2+: WSL's mirrored networking; Windows 10: the installer forwards ports 80, 443 and 8030 | Docker Desktop publishes every port itself |
| Effort | More work: WSL, the keep-alive, the network rules | Little |

Either way, **a Docker that is already here is used** (Docker Desktop or another engine whose `docker` answers with Linux containers): then nothing of WSL is touched and nothing of
Docker is ever removed.

**The installer technology** is a single self-contained .NET 10 exe with MatDesign's desktop toolkit **MatDesktop** (Avalonia), whose setup window implements the
rules `SETUP-01` … `SETUP-07` (one window for setup, update and uninstall, 600 × 560; `--quiet` with exit codes; an entry in Installed apps). Inno Setup or WiX would
have looked different and had a separate uninstaller. MatDesktop is a copy (`src/MatOS.Installer/MatDesktop/`, rule CODE-03, never edited here), made with
`node tools/matdesktop-copy.js <project folder>` in MatDesign (version 0.2.0 from its `dev` branch; `MatDesktop/matdesktop.version` lists the hashes).

## What it does

**Before installing** it reads this computer (WMI, the registry, DISM, `wsl --version`, `docker version`, the ports) and shows every check on the Welcome step;
a failed one says in plain words what to do, and *Install* stays off until none fails:

| Check | Fails when | Says |
|---|---|---|
| Windows | Windows Server, or Windows 10 older than 2004 (build 19041) | install the updates of Windows / use the compose file on a server |
| Processor | 32-bit Windows | MatOS needs x64 or Arm64 |
| Administrator rights | the setup has none (a dry run only warns) | answer Yes when Windows asks |
| Virtualization | no hypervisor runs and the firmware has VT-x/AMD-V off | where to switch it on (BIOS/UEFI; nested virtualization in a VM) |
| Free space | less than 10 GB on the drive of Windows (a warning under 30 GB) | free some space |
| Port | 8030 is used by another program and the next 20 are too, or a port given with `--port` is used | close it or choose another; a used 8030 otherwise moves MatOS to the next free port, a MatOS that answers there already is kept |
| Docker | (never fails) | which Docker MatOS will use |
| WSL 2 | (never fails) | ready, or "switched on, one restart" |
| Network | (never fails) | how other devices reach MatOS |

**Then, in this order** (each step a line of the progress list; the window can be neither cancelled nor closed while it works):

1. **Copy the program** to `C:\Program Files\MatOS\MatOS.exe` (a running older copy is renamed aside).
2. **Switch on WSL 2**, only when needed: `wsl --install --no-distribution`; an older `wsl.exe` falls back to DISM for *Microsoft-Windows-Subsystem-Linux* and
   *VirtualMachinePlatform*, then `wsl --update`. When Windows needs a restart, the setup registers the task `\MatOS\Resume setup` (at the next sign-in of
   this user, elevated, `MatOS.exe --resume`), keeps its choices in the registry and offers *Restart now*. After the restart the window opens by itself at
   Progress and goes on. Still not ready after that restart: it stops with what to run by hand.
3. **Download Alpine Linux** (the minimal root file system, pinned to a release and its SHA-256 in `Rootfs.cs`; a file that differs is not used) and
   **create the WSL distribution `MatOS`** in `C:\ProgramData\MatOS\wsl` (`wsl --import … --version 2`).
4. **Install Docker**: the script `/usr/local/sbin/matos` (`src/MatOS.Installer.Core/Resources/matos.sh`) is written into the distribution through its input,
   then `matos install`: `apk add docker docker-cli-compose` (signed packages from Alpine's mirrors) and `/etc/wsl.conf` with the boot command `matos start`.
5. **Start Docker** (`matos start`: dockerd unless it runs, one start at a time, a stale pid file removed).
6. **Make MatOS reachable in the network** (the option *Reachable from other devices*, on): on Windows 11 22H2 and newer `networkingMode=mirrored` in the
   user's `.wslconfig` (marked, so that the uninstall takes back only its own line; WSL restarts once) and a Hyper-V firewall rule `MatOS` for the ports 80, 443,
   8030 and 8100-8999 (the ports MatOS gives apps without a domain). On Windows 10: a Windows firewall rule and `netsh interface portproxy` for 80, 443 and the port
   of MatOS to the distribution's address (renewed at every start, the address changes); an app on a port of its own needs Windows 11 there.
7. **Start Docker with Windows**: the task `\MatOS\Start` (at boot, before anyone signs in, as the installing user with logon type S4U: no password is kept)
   and `\MatOS\Start at sign-in` (the same at the user's sign-in, for a Windows where the start before sign-in does not reach WSL). Both run
   `MatOS.exe --service`: `matos start`, the port forwarding on Windows 10, then `matos keepalive`, which holds a `wsl.exe` open. **WSL stops a distribution
   about 15 seconds after its last `wsl.exe` ends, even with dockerd running** (seen while testing), so the keep-alive is what keeps MatOS up.
8. **Start MatOS**: the release compose of this repository (`docker-compose.yml`, embedded, a test holds it equal) goes through the input to
   `/opt/matos/docker-compose.yml`, and `matos deploy <port>` runs `MATOS_PORT=<port> docker compose up -d`. One service, one volume, the Docker socket
   mounted as the compose expects. A container `matos` that exists is only started, never made again (MatOS updates itself).
9. **Wait until MatOS answers** `GET /healthz` (`ok <version>`) at `http://localhost:<port>/`, up to ten minutes (the first pull of the image).
10. **Start menu entry and Installed apps**: `MatOS` in the Start menu of every user (`MatOS.exe --open`: starts Docker if needed, waits a moment, opens the
    browser), the entry `MatOS` in Installed apps (version, publisher, icon, `UninstallString` and `QuietUninstallString`), the state in
    `HKLM\SOFTWARE\MatOS` (version, port, where Docker comes from, the network mode, what was changed).

Finish offers *Open MatOS now* (on), which opens `http://localhost:<port>/` for the signed-in user (not elevated).

With an existing Docker the steps are: copy the program, start Docker Desktop if it does not run (and wait for it), write the compose file to
`C:\Program Files\MatOS\docker-compose.yml` and `docker compose up -d` (or start the container that is there), wait, Start menu and Installed apps.

**Run it again** and it repairs (what is missing is made again; MatOS and its data stay); a newer installer of the same channel is an **update** (the same
window, nothing asked, the settings kept). MatOS itself updates as always, from inside (docs/ARCHITECTURE.md "How MatOS updates itself").

## Uninstall

*Installed apps* → MatOS → Uninstall opens the same window in the mode Uninstall:

- **Also delete the data of MatOS** (off): the volume `matos_matos-data` (database, settings, backups). Without it the data stays and an install finds it again.
- **Also remove Docker** (off, only with the Docker of MatOS): the distribution `MatOS` with every app MatOS installed and their data, the start tasks, the
  firewall rules, the port forwarding and the line in `.wslconfig`. **Without it Docker and the apps keep running** and start with Windows; the entry in
  Installed apps becomes *Docker for MatOS*, whose uninstall removes them later. WSL itself is never removed.

The uninstall always removes the container of MatOS, the Start menu entry and (unless Docker stays) the program, the entry and `C:\ProgramData\MatOS`.
An existing Docker (Docker Desktop) is never touched beyond the container and, with the tick, the volume of MatOS.

## Without a window (SETUP-05)

```powershell
Start-Process .\MatOS-Setup.exe -ArgumentList '--quiet' -Wait -PassThru | Select-Object ExitCode
```

A windowed exe returns to PowerShell at once; `-Wait` waits for it. Output goes to the console it was started from, or into a pipe or a file.

| Command | What it does |
|---|---|
| `MatOS-Setup.exe` | the setup window; asks for administrator rights once, when it starts (SETUP-03) |
| `MatOS-Setup.exe --quiet [--port 8031] [--no-lan]` | install without a window |
| `MatOS-Setup.exe --dry-run [--quiet]` | looks at this computer and shows every step it would do; changes nothing and needs no administrator rights (log: `%TEMP%\MatOS-dry-run.log`) |
| `MatOS.exe --uninstall [--quiet] [--delete-data] [--remove-docker]` | the uninstall |
| `MatOS.exe --open` / `--service` / `--resume` | the Start menu entry / the start tasks / the task after the restart |
| `MatOS-Setup.exe --snapshot <folder>` | every page of the window as a picture, drawn without a screen from sample data (light, dark, German) |

Exit codes: `0` done, `3010` a restart of Windows is needed (it goes on by itself after the next sign-in), `2` a check failed (the reasons on the error output),
`1` failed, `64` a wrong argument, `1223` administrator rights were not given, `1602` cancelled in the window.

The logs: `C:\ProgramData\MatOS\logs\setup.log` (the setup, the uninstall), `service.log` (the start tasks), `open.log` (the Start menu entry); in the
distribution `/var/log/matos.log` and `/var/log/dockerd.log`. A line per action, never a secret.

## Where things are

| What | Where |
|---|---|
| The program | `C:\Program Files\MatOS\MatOS.exe` (and `docker-compose.yml` with an existing Docker) |
| The WSL distribution (Docker, its images, volumes and every app) | `C:\ProgramData\MatOS\wsl\ext4.vhdx`, distribution `MatOS` of the installing user |
| Logs, task definitions | `C:\ProgramData\MatOS\logs`, `C:\ProgramData\MatOS\tasks` |
| The state | `HKLM\SOFTWARE\MatOS` |
| Installed apps | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MatOS` |
| Tasks | `\MatOS\Start`, `\MatOS\Start at sign-in`, `\MatOS\Resume setup` (only while it waits for the restart) |
| Network | Hyper-V firewall rule `MatOS` and `.wslconfig` (Windows 11), or firewall rule `MatOS` and portproxy (Windows 10) |

The distribution belongs to the user who installs (WSL registers distributions per user): install from the account that will run MatOS, with administrator
rights. Another user who opens the Start menu entry reaches MatOS in the browser too, as long as the start task keeps it running.

## Known limits

- **Windows Server** is refused (use Docker and the compose file there). **Windows Sandbox** cannot run WSL 2 (no nested virtualization).
- **Windows 10**: only 80, 443 and the port of MatOS are reachable from the network; apps on ports of their own are reachable only on this computer.
- **Mirrored networking** applies to every WSL distribution of the user (the option says so). Leave the option off to keep WSL as it is (then only this
  computer reaches MatOS).
- **Another Docker inside WSL** (an Ubuntu with its own dockerd) shares WSL's network with the distribution MatOS: two engines there fight over `docker0`.
  The setup does not detect that; use that Docker by making its `docker` answer on Windows, or stop it.
- **Docker Desktop with Windows containers** is not usable (MatOS needs Linux containers): switch it to Linux containers first.
- **The start before sign-in** uses a task with logon type S4U; whether `wsl.exe` works there could not be tested yet (see Testing). The task at sign-in
  covers it when it does not.

## Code signing

The exe is **not signed** yet: the first downloads show SmartScreen's "Windows protected your PC" (*More info* → *Run anyway*) until the file has a
reputation. What signing needs (nothing has been bought):

- **Azure Trusted Signing** (Microsoft's signing service): the cheapest way to a trusted signature with an identity check of the publisher; signs in CI
  with `azure/trusted-signing-action` and a service principal (secrets in the repository).
- or an **OV or EV code signing certificate** of a CA (an EV one gets SmartScreen reputation at once; both live on a hardware token or in a cloud HSM
  today), used with `signtool sign /fd sha256 /tr <timestamp server> /td sha256`.

The CI step *Publish* is where the signing goes, before the SHA-256 is computed. The `.sha256` file next to the exe in the release lets anyone check the
download today: `Get-FileHash .\MatOS-Setup-<version>.exe -Algorithm SHA256`.

## Build, test, release

```powershell
dotnet test tests/MatOS.Installer.Tests                               # the decisions: checks, order, commands, parsers, texts, the dry run
dotnet publish src/MatOS.Installer -c Release -r win-x64 -o publish  # one self-contained exe (about 48 MB)
.\publish\MatOS.Installer.exe --dry-run --quiet                       # what it would do on this computer
.\publish\MatOS.Installer.exe --snapshot snapshots                    # the window as pictures
node scripts/installer-icon.js                                         # the icon again from img/logo.svg (after a change of the logo)
```

CI (`.github/workflows/build.yml`, job `installer` on `windows-latest`, after the images): the tests, the exe as `MatOS-Setup-<version>.exe` with its
`.sha256`, a dry run (the runner is Windows Server, so it ends with exit code 2 and the reason), the pictures of the window, all of it as an artifact; on
`main` attached to the release `v<version>` (made with generated notes when it is missing).

**A new Alpine release**: the version and the two SHA-256 of `latest-releases.yaml` under
`https://dl-cdn.alpinelinux.org/alpine/latest-stable/releases/x86_64/` and `…/aarch64/` into `Rootfs.cs`.

### Testing

Tested on 2026-11-30:

- **Unit tests** (`tests/MatOS.Installer.Tests`, run on Linux in CI too): every check and its thresholds, the choices (port, Docker, network), the order of the
  work, the restart and the resume, the DISM fallback, Windows 10 port forwarding, an existing Docker Desktop, failures with their sentence, the timeout,
  the uninstall in its three forms, the start task, the Start menu entry, the dry run, the compose file equal to the release compose, the script (`sh -n`),
  the task XML, the `.wslconfig` merge and its way back, the parsers, the texts in both languages.
- **The dry run** on the development PC (Windows 11 25H2 with Docker Desktop): it found Docker Desktop and the MatOS on 8030 and would only start that
  container. The window opens and shows the checks.
- **The own Docker for real** on the development PC, without administrator rights: a harness ran the real `InstallerRun` and `WindowsMachine` against a
  distribution `MatOS` in a temporary folder, with only what needs administrator rights faked (tasks, firewall, registry, Program Files). Download and
  SHA-256, `wsl --import`, the script through the input, `apk add docker` (Docker 29.9.3), `matos start`, the deploy on port 18030, `/healthz` from
  Windows (about 45 seconds in all), `--service` keeping MatOS up, a restart of the distribution (the boot command), the uninstall keeping Docker (the
  volume stayed), installing again over it (no new download, the data found), and the uninstall with Docker (`wsl --unregister`). Docker Desktop and its
  containers were untouched. This found two faults that are fixed: the boot command starts the script without a PATH (dockerd could not find
  docker-proxy), and a second dockerd started by a call at the same moment as the boot command took the socket of the first.
- **Not tested yet: a whole install on a fresh Windows**, which needs a virtual machine (Hyper-V with nested virtualization and a Windows evaluation image):
  the UAC prompt, `wsl --install` and the restart with the resume, the tasks with S4U at boot, the Hyper-V firewall rule and mirrored networking from
  another device, the port forwarding of Windows 10, the registry entries, the Start menu entry and the uninstall from Installed apps.

### The test in a VM

`tests/windows-vm/` has what such a test needs, run in an **elevated** PowerShell on a PC with Hyper-V (a Windows 11 ISO from
microsoft.com/software-download/windows11; it installs without a key). The VM needs about 35 GB of disk and 8 GB of fixed memory (nested virtualization
does not work with dynamic memory): on the development PC quit Docker Desktop while it runs.

```powershell
.\tests\windows-vm\New-MatOSTestVm.ps1 -IsoPath $HOME\Downloads\<windows 11>.iso   # the VM MatOS-Test: nested virtualization, TPM, Secure Boot; install Windows in its console
.\tests\windows-vm\Copy-MatOSSetupToVm.ps1 -Exe .\publish\MatOS.Installer.exe      # the setup onto the VM's desktop; run it there (the window, the restart, the resume)
.\tests\windows-vm\Test-MatOSVm.ps1                                                # what the setup left, /healthz inside and from the host (the network)
.\tests\windows-vm\Test-MatOSVm.ps1 -Reboot                                        # the VM restarts, nobody signs in: MatOS has to answer anyway
.\tests\windows-vm\Remove-MatOSTestVm.ps1                                          # the VM and its disk
```

The checks run through PowerShell Direct with the VM's local account (asked for, kept nowhere), so they need no network to the VM.
Windows runs no scripts by default: `Set-ExecutionPolicy -Scope Process Bypass` in that PowerShell first. `New-MatOSTestVm.ps1` checks the free memory before it
makes anything and writes its log to `%TEMP%\MatOS-TestVm.log`.
