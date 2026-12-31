# DeadMode

A minimal, fail-safe Windows utility that creates a convincing "laptop is dead/unresponsive" illusion WITHOUT shutting down, hibernating, or modifying firmware.

**Target:** Windows 11 x64 (ASUS Zenbook 14 OLED UX3405CA)

![DeadMode preview](./preview.png)

## Quick Start

```powershell
# Build
cd C:\Users\ASUS\Documents\projects\DummySleep
dotnet build DeadMode.sln

# Run
.\DeadMode\bin\Debug\net8.0-windows\win-x64\DeadMode.exe
```

## Publish as Self-Contained EXE

```powershell
# First build the watchdog
dotnet publish DeadMode.Watchdog\DeadMode.Watchdog.csproj -c Release -r win-x64 --self-contained true -o .\publish

# Then build the main app into the same folder
dotnet publish DeadMode\DeadMode.csproj -c Release -r win-x64 --self-contained true -o .\publish
```

The `publish` folder will contain everything needed — no .NET runtime required on the target machine.

## Hotkeys

| Hotkey | Action |
|---|---|
| `Ctrl+Alt+Shift+D` | Enter Dead Mode |
| `Ctrl+Alt+Shift+R` | Primary Recovery |
| `Ctrl+Alt+Shift+F12` | Emergency Recovery |

## What Happens When Activated

1. Screen goes black (fullscreen overlay + monitor power off via DPMS)
2. Audio is muted (previous state saved for restoration)
3. Keyboard and mouse input is blocked (via low-level hooks)
4. A separate watchdog process launches to monitor recovery deadline

## Five Independent Fail-Safes

| # | Mechanism | How It Works |
|---|---|---|
| 1 | **Auto Timeout** | DispatcherTimer fires after the configured duration (default: 5 min) |
| 2 | **Recovery Hotkey** | `Ctrl+Alt+Shift+R` detected inside the hook before blocking |
| 3 | **Emergency Hotkey** | `Ctrl+Alt+Shift+F12` — redundant recovery path |
| 4 | **Watchdog Process** | Separate process restores display+audio if main app crashes |
| 5 | **Startup Recovery** | Detects stale state file on next launch and auto-restores |

## What This Application Does NOT Do

- ❌ Does not disable drivers, hardware, or HID devices
- ❌ Does not modify BIOS/UEFI/EC firmware
- ❌ Does not modify the registry
- ❌ Does not install kernel drivers
- ❌ Does not use DLL injection
- ❌ Does not shut down, sleep, or hibernate Windows
- ❌ Does not disable Windows Explorer or critical services
- ❌ Does not intercept the physical power button
- ❌ Does not log keystrokes, passwords, or user content
- ❌ Does not transmit anything over the network
- ❌ Does not require admin privileges

## Files Written At Runtime

| Path | Purpose |
|---|---|
| `%LOCALAPPDATA%\DeadMode\state.json` | Active state marker (deleted on restore) |
| `%LOCALAPPDATA%\DeadMode\deadmode.log` | Event log (activation, restoration, errors) |

## Auto-Start with Windows (Optional)

To launch DeadMode on login, create a shortcut:

```powershell
# Create a startup shortcut (optional)
$WshShell = New-Object -ComObject WScript.Shell
$Shortcut = $WshShell.CreateShortcut("$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Startup\DeadMode.lnk")
$Shortcut.TargetPath = "C:\path\to\publish\DeadMode.exe"
$Shortcut.Save()
```

## Uninstall Completely

1. Close DeadMode (right-click tray icon → Exit)
2. Delete the application folder
3. Delete `%LOCALAPPDATA%\DeadMode\` (state file + log)
4. Remove the startup shortcut if created:
   ```powershell
   Remove-Item "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Startup\DeadMode.lnk" -ErrorAction SilentlyContinue
   ```

## Manual Recovery (If DeadMode Is Broken)

If DeadMode is stuck and NONE of the hotkeys work:

1. **Press Ctrl+Alt+Delete** — this is handled by Windows at the kernel level and CANNOT be blocked by user-mode hooks. From the security screen, click "Task Manager"
2. In Task Manager, find and kill `DeadMode.exe` and `DeadMode.Watchdog.exe`
3. When the processes are killed, Windows automatically removes all hooks → keyboard and mouse resume working
4. The display should wake automatically. If not, press any key or move the mouse
5. To unmute audio: click the speaker icon in the taskbar
6. Delete the stale state file:
   ```powershell
   Remove-Item "$env:LOCALAPPDATA\DeadMode\state.json" -ErrorAction SilentlyContinue
   ```

**Why this always works:** `Ctrl+Alt+Delete` is a Secure Attention Sequence (SAS) processed by the Windows kernel. No user-mode application can intercept or block it. This is your absolute last-resort recovery, independent of all DeadMode code.

## Test Checklist

| # | Test | Steps |
|---|---|---|
| 1 | Normal startup | Launch DeadMode.exe, verify window + tray icon appear |
| 2 | Activate via button | Click "Enter Dead Mode" — screen goes black, input blocked |
| 3 | Activate via hotkey | Press Ctrl+Alt+Shift+D |
| 4 | Recovery hotkey | Press Ctrl+Alt+Shift+R → full restore |
| 5 | Emergency hotkey | Press Ctrl+Alt+Shift+F12 → full restore |
| 6 | Timeout (30s) | Set timeout to 30s, activate, wait → auto-restore |
| 7 | Kill during DeadMode | Kill DeadMode.exe in Task Manager → watchdog restores |
| 8 | Restart during DeadMode | Restart Windows → next launch auto-restores |
| 9 | Muted audio preservation | Mute audio before activating → stays muted after restore |
| 10 | Multiple cycles | Activate and restore 5+ times rapidly |
| 11 | Invalid timeout | Verify default (5 min) is used for invalid selection |
