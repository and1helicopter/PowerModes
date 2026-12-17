# PowerModes

Windows 11 tray utility for one Lenovo Legion with a Ryzen 7 7840H, Radeon 780M and RTX 4060 Laptop. The Russian and English UI follows the approved PowerModes tile panel, context menu and settings layouts. Its dark graphite palette, amber selection, Segoe UI and Consolas come from Kartograf's desktop style.

![PowerModes preview](docs/screens/game.png) ![Tray menu](docs/screens/menu.png)

[Settings](docs/screens/settings.png) · [Edited values](docs/screens/edited.png) · [Application rules](docs/screens/profiles.png) · [Hotkeys](docs/screens/keys.png) · [Behavior](docs/screens/behavior.png) · [Battery](docs/screens/battery.png) · [Sleeping GPU](docs/screens/idle.png) · [Notification](docs/screens/toast.png)

**Русский / English** · Выберите **RU** или **EN** в правом верхнем углу настроек. Язык меняется сразу и сохраняется при выходе.

Use **RU / EN** in the settings title bar to change the display language. Russian is the default. Switching languages keeps the current page and unsaved edits. The tray stores the choice in `language.txt` under `%LOCALAPPDATA%\PowerModes\Preview` for the preview and `%LOCALAPPDATA%\PowerModes` for an installed copy. Keep the `Tray/en` folder with the executable.

[English settings](docs/screens/en/settings.png) · [Tiles](docs/screens/en/game.png) · [App rules](docs/screens/en/profiles.png) · [Hotkeys](docs/screens/en/keys.png) · [Tray menu](docs/screens/en/menu.png)

## Run the preview

Double-click **Start-Preview.cmd**. It uses the local published build if present, otherwise it builds the solution with the .NET 10 SDK. In a published folder, open **Tray/PowerModes.Tray.exe** directly. Keep the adjacent Service folder. The .NET 10 Windows Desktop Runtime is required. The tray starts the preview service automatically. A second launch opens the existing settings window.

- Left-click the numbered icon for five mode tiles, live state and settings. Right-click for quick selection, settings and exit.
- Click a mode in the settings sidebar to edit it. «Включить» (Activate) selects it. «Сохранить» (Save) applies the profile immediately when active. Reset only affects that page.
- Each mode has a color and a distinct symbol. The application list shows a local executable’s icon when available and a gamepad otherwise.
- Click a game title to bind or replace its executable. Rules can also be added from a running process or a local .exe. Mode and GPU changes in the list save immediately. The initial 48 rules include executable hints, which may differ by store or game version. A full path is learned on a match. Graphics preferences affect the next launch of an app.
- Ctrl+Alt+Ё cycles from the effective mode. The physical key is below Esc. Change the chord on the hotkeys page. Windows must expose a distinct Fn event before Fn+Ё can be supported.
- Closing settings leaves the tray running. Exit removes the tray and hotkey. The service keeps the selected mode. To end the preview worker separately, end the PowerModes.Service.exe process whose command line includes --dry-run in Task Manager.

**Симуляция** (Simulation) uses separate settings, simulated readings and a simulated CPU adapter. It does not write Windows startup entries, GPU preferences, drivers, services, UXTU or power settings. Profiles and hotkeys work locally. Real process names and the Windows power source drive the preview unless overridden. A simulated mode change does not imply a change in reported temperature.

Preview files are under %LOCALAPPDATA%\PowerModes\Preview. The service stores settings.json atomically. Preview changes.log lists planned startup and GPU actions. To exercise sensors and lifecycle transitions, edit dry-run-state.json while running. An example follows.

~~~json
{
  "onBattery": false,
  "runningPaths": ["D:\\Games\\Cyberpunk2077.exe"],
  "boot": "preview-1",
  "resume": 0,
  "reset": 0,
  "cpuTemperatureC": 74,
  "cpuWatts": 48,
  "cpuMhz": 3800,
  "nvidiaActive": true,
  "gpuTemperatureC": 68,
  "vramTemperatureC": 72,
  "gpuWatts": 95
}
~~~

Set runningPaths to [] to close all simulated games, or null for real running applications. Set onBattery to null for Windows power status. A new boot string simulates cold or hybrid boot. Increment resume or reset to reapply. Use nvidiaActive false to simulate a disconnected RTX and show Radeon memory. With nvidiaActive true, a null VRAM temperature still shows the simulated RTX memory usage. The preview accepts an optional --data directory on the service command line.

## Rules

| Mode | CPU limit | Sustained / peak | Boost | Max MHz | Battery | EPP |
|---|---:|---:|---|---:|---|---:|
| Простой / Idle | 60 °C | 10 / 10 W | off | 2400 | yes | 90 |
| Лёгкий / Light | 60 °C | 15 / 15 W | off | unrestricted | yes | 80 |
| Средний / Medium | 80 °C | 25 / 30 W | off | unrestricted | yes | 60 |
| Игровой / Gaming | 80 °C | 45 / 55 W | off | unrestricted | yes | 50 |
| Максимальный / Maximum | 80 °C | 45 / 55 W | on | unrestricted | no | 33 |

- The strongest active application rule wins. A manual selection during a rule overrides all rules until the last matching process exits, including processes that start later. The previous manual selection then returns.
- Battery skips unavailable modes. A manual Max changes to Game and stays there when plugged back in. Rule-based Max returns on AC. Idle is always available.
- CPU limits are requests to firmware. A configured ceiling is not a measured guarantee. There is no automatic load-based switching, fan control or change to Lenovo Legion Toolkit or NVIDIA Overlay.
- On the Lenovo 82XT, Idle, Light and Medium request Hybrid iGPU-only through Lenovo GameZone on both AC and battery. The service checks that Radeon is available before switching, then checks the firmware mode and Windows adapter list. If the built-in RTX remains present after five seconds with iGPU-only confirmed, the service requests safe Windows ejection only when the card is removable, ejectable and in D3. Windows can veto the request. While the card is awake, the service checks for sleep every two seconds. After an actual ejection request it waits at least 30 seconds before retrying. After 15 seconds it distinguishes waiting for sleep from a rejected request. With the panel or settings open, Windows GPU engine deltas identify the process with the most measured RTX work in the last interval. This does not establish which process woke the card. NVML stays off in these three modes. A display routed through NVIDIA can prevent detachment. PowerModes never kills applications, disables a driver or changes the display MUX.
- The service saves the previous Hybrid or Hybrid Auto setting in `graphics-restore.json` and attempts restoration on service stop. Gaming and Maximum request standard Hybrid when needed, even during a pending Idle transition. Wait for the RTX to appear before starting a game. Standard Hybrid can remain enabled after gaming.
- The Radeon 780M row shows the busiest GPU engine and dedicated and shared memory in use. Load needs two Windows counter samples. The memory tile and settings show dedicated usage for the RTX 4060 when present, otherwise for the Radeon 780M. The bar and tooltip use the dedicated capacity reported by Windows when available. RTX memory temperature appears in the caption if provided.

## Build and verify

~~~powershell
dotnet build PowerModes.slnx -warnaserror
dotnet format PowerModes.slnx --verify-no-changes
dotnet test PowerModes.slnx
dotnet src/PowerModes.Tray/bin/Debug/net10.0-windows/PowerModes.Tray.dll --render-check publish/screens
dotnet publish src/PowerModes.Service -c Release -o publish/PowerModes/Service
dotnet publish src/PowerModes.Tray -c Release -o publish/PowerModes/Tray
~~~

The render check captures Russian screens under `publish/screens` and English screens under `publish/screens/en`. It also switches languages with edits in progress using a temporary preference file.

For development, start the service explicitly with dotnet run --project src/PowerModes.Service -- --dry-run and the tray with dotnet run --project src/PowerModes.Tray -- --dry-run --settings. The --flyout argument opens the tiles instead. A standalone service without an explicit mode exits with code 2.

## Optional real installation for the owner

**This changes hardware limits and Windows settings. It has not been tested on the physical laptop.** Review the scripts and settings first. Preview settings stay separate. A new installation starts with the defaults above.

1. Use the target 7840H machine, .NET 10 SDK and desktop runtime, PawnIO and the installed UXTU CLI from JamesCJ60. Close UXTU completely, close the preview and its worker, and disable any obsolete CpuAutoProfile task. Make sure other tuning tools have stopped applying competing limits.
2. In 64-bit PowerShell as administrator, using the same Windows account as the interactive user, run the install command below **only when ready to apply limits**. The service begins applying CPU limits as soon as it starts.
3. Run **Start-Installed.cmd** without elevation for settings and per-user preferences. On later sign-ins the tray starts hidden if enabled.

~~~powershell
.\install\Install.ps1 -EnableHardware
~~~

The installer publishes under %ProgramFiles%\PowerModes, backs up UXTU user.config under a restricted %ProgramData%\PowerModes, disables AutoReapply and ApplyOnStart, registers a LocalSystem service and sets the current user's Run entry. The service validates all requests, calls UXTU with a bounded timeout and stores original AC/DC power values before the first change on each plan. The tray stores original GPU strings in %LOCALAPPDATA%\PowerModes\gpu-originals.json. Back up these files before troubleshooting a failed deployment.

The installed service uses [LibreHardwareMonitorLib 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/tag/v0.9.6) (MPL 2.0) with only the CPU group enabled. For NVIDIA, Windows engine counters on the NVIDIA adapter must show consecutive activity. [NVML](https://docs.nvidia.com/deploy/nvml-api/latest/api/group__nvmlDeviceQueries.html) calls are disabled until the owner validates the gate and installs with the additional -NvidiaGateVerified switch. Even then, the GPU may not expose memory temperature. «спит» is inferred from inactivity. Unknown readings show «н/д» or a dash.

To uninstall, exit the tray and UXTU, then run the following as the same elevated account.

~~~powershell
.\install\Uninstall.ps1
~~~

Uninstall stops the service, restores saved per-app GPU preferences, power scheme values and the two UXTU options, removes owned startup and service entries and archives saved settings locally. Restart UXTU or reboot to replace the last firmware limits. There is no reliable readback of the original SMU limits. The obsolete task is never deleted automatically.

## User acceptance

Hardware checks remain outstanding. Verify UXTU in session 0, the effective clocks, boost and thermal caps, the 10-second reapply cycle after Fn+Q, cold and hybrid boot, sleep and hibernate, background power draw, GPU sleep before and after opening the UI, and uninstall restoration. Neither build tests nor the preview run these checks. Validate each executable name and GPU choice in its launcher.

The optional console probe counts only the backtick key while its console has focus. With elevation it also records Lenovo WMI event IDs. It writes a timestamped local report on the desktop. It does not install a keyboard hook. Keep the console focused during the three prompts.

~~~powershell
dotnet run --project tools/PowerModes.HotkeyProbe -- --seconds 60
~~~
