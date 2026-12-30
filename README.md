# PowerModes

PowerModes is a Windows 11 system tray utility for switching between five power modes, setting per-app GPU preferences and controlling fan speeds. It was built for a specific Lenovo Legion with a Ryzen 7 7840H, Radeon 780M and GeForce RTX 4060 Laptop GPU.

![PowerModes preview](docs/screens/en/game.png) ![Tray menu](docs/screens/en/menu.png)

[Settings](docs/screens/en/settings.png) · [Edited values](docs/screens/en/edited.png) · [Fan curve](docs/screens/en/curve.png) · [After Fn+Q](docs/screens/en/yielded.png) · [Statistics](docs/screens/en/statistics.png) · [Statistics for a week](docs/screens/en/statistics-week.png) · [Application rules](docs/screens/en/profiles.png) · [Hotkeys](docs/screens/en/keys.png) · [Behavior](docs/screens/en/behavior.png) · [Battery](docs/screens/en/battery.png) · [Sleeping GPU](docs/screens/en/idle.png) · [Notification](docs/screens/en/toast.png)

The interface defaults to Russian. Select **EN** in the upper-right corner of **Settings** to switch to English, or **RU** to switch back. The change takes effect immediately and preserves the current page and unsaved edits. The tray stores the choice in `language.txt` under `%LOCALAPPDATA%\PowerModes\Preview` for the preview and `%LOCALAPPDATA%\PowerModes` for an installed copy. Keep the `Tray/en` folder with the executable.

## Run the preview

Double-click **Start-Preview.cmd**. It uses the local published build if present, otherwise it builds the solution with the .NET 10 SDK. In a published folder, open **Tray/PowerModes.Tray.exe** directly. Keep the adjacent Service folder. The .NET 10 Windows Desktop Runtime is required. The tray starts the preview service automatically. A second launch opens the existing settings window.

- Left-click the numbered icon for five mode tiles, live state and settings. Right-click for quick selection, settings and exit.
- Select a mode in the settings sidebar to edit it. Click **Activate** to switch to that mode. **Save** applies changes immediately if the mode is active. **Reset mode** restores the defaults for that mode only.
- Each mode has a color and a distinct symbol. The application list shows a local executable’s icon when available and a gamepad otherwise.
- Manage all rules in **Settings → Apps**. A new configuration starts empty. Choose an .exe or a running application, then set its mode and GPU. Click an app name to change the executable. Existing rules survive upgrades. Older rules defined by file name can match multiple installations until you select a specific path. GPU preferences apply on the next launch.
- Press **Ctrl+Alt+Backtick** to cycle through modes starting from the active mode. The backtick key is just below **Esc**. Change the shortcut in **Settings → Hotkeys**. **Fn+Backtick** requires Windows to report **Fn** as a separate key event.
- Closing settings leaves the tray running. Exit removes the tray and hotkey. The service keeps the selected mode. To end the preview worker separately, end the PowerModes.Service.exe process whose command line includes --dry-run in Task Manager.

**Simulation** uses separate settings and simulates sensor readings, fans and the CPU adapter. It never opens the Lenovo interface and does not write Windows startup entries, GPU preferences, drivers, services, UXTU or power settings. Profiles and hotkeys work locally. Real process names and the Windows power source drive the preview unless overridden. A simulated mode change does not imply a change in reported temperature.

Preview files are under %LOCALAPPDATA%\PowerModes\Preview. The service stores settings.json atomically. Preview changes.log lists planned startup and GPU actions. To exercise sensors and lifecycle transitions, edit dry-run-state.json while running. To test automatic switching, add a rule in Apps and put the same executable path in runningPaths.

~~~json
{
  "onBattery": false,
  "runningPaths": ["D:\\Apps\\Example.exe"],
  "boot": "preview-1",
  "resume": 0,
  "reset": 0,
  "cpuTemperatureC": 74,
  "cpuWatts": 48,
  "cpuMhz": 3800,
  "nvidiaActive": true,
  "gpuTemperatureC": 68,
  "vramTemperatureC": 72,
  "gpuWatts": 95,
  "gpuMhz": 2100,
  "fan1Rpm": 4400,
  "fan2Rpm": 4300,
  "fnQ": 0
}
~~~

Set runningPaths to [] to close all simulated games, or null for real running applications. Set onBattery to null for Windows power status. A new boot string simulates cold or hybrid boot. Increment resume or reset to reapply. Increment fnQ to simulate Fn+Q while PowerModes controls the fans. The service prints every simulated fan write as a line starting with `SIMULATED FAN`. Use nvidiaActive false to simulate a disconnected RTX and show Radeon memory. With nvidiaActive true, a null VRAM temperature still shows the simulated RTX memory usage. The preview accepts an optional --data directory on the service command line.

## Rules

| Mode | CPU limit | Sustained / peak | Boost | Max MHz | Battery | EPP |
|---|---:|---:|---|---:|---|---:|
| Idle | 60 °C | 10 / 10 W | off | 2400 | yes | 90 |
| Light | 60 °C | 15 / 15 W | off | unrestricted | yes | 80 |
| Medium | 80 °C | 25 / 30 W | off | unrestricted | yes | 60 |
| Gaming | 80 °C | 45 / 55 W | off | unrestricted | yes | 50 |
| Maximum | 80 °C | 45 / 55 W | on | unrestricted | no | 33 |

- The strongest active application rule wins. A manual selection during a rule overrides all rules until the last matching process exits, including processes that start later. The previous manual selection then returns.
- On battery power, PowerModes skips unavailable modes. If you selected Maximum manually, PowerModes switches to Gaming and stays there when you plug back in. If an app rule selected Maximum, it resumes when AC power returns while the rule is still active. Idle is always available.
- CPU limits are requests to firmware. A configured ceiling is not a measured guarantee. There is no automatic switching by load or temperature and no change to Lenovo Legion Toolkit or NVIDIA Overlay.
- On the Lenovo 82XT, Idle, Light and Medium request Hybrid iGPU-only through Lenovo GameZone on both AC and battery. The service checks that Radeon is available before switching, then checks the firmware mode and Windows adapter list. If the built-in RTX remains present after five seconds with iGPU-only confirmed, the service requests safe Windows ejection only when the card is removable, ejectable and in D3. Windows can veto the request. While the card is awake, the service checks for sleep every two seconds. After an actual ejection request it waits at least 30 seconds before retrying. After 15 seconds it distinguishes waiting for sleep from a rejected request. With the panel or settings open, Windows GPU engine deltas identify the process with the most measured RTX work in the last interval. This does not establish which process woke the card. NVML stays off in these three modes. A display routed through NVIDIA can prevent detachment. PowerModes never kills applications, disables a driver or changes the display MUX.
- The service saves the previous Hybrid or Hybrid Auto setting in `graphics-restore.json` and attempts restoration on service stop. Gaming and Maximum request standard Hybrid when needed, even during a pending Idle transition. Wait for the RTX to appear before starting a game. Standard Hybrid can remain enabled after gaming.
- The Radeon 780M row shows the busiest GPU engine and dedicated and shared memory in use. Load needs two Windows counter samples. The memory tile and settings show dedicated usage for the RTX 4060 when present, otherwise for the Radeon 780M. The bar and tooltip use the dedicated capacity reported by Windows when available. RTX memory temperature appears in the caption if provided.

## Fans and the RTX temperature limit

Each mode lets you choose **Auto**, **Custom curve** or **Maximum** for the fans. In Gaming and Maximum, you can also set the RTX temperature limit to 75–87 °C or leave it at 0 to keep the existing limit. With the default settings (**Auto** and 0), PowerModes never writes to the Lenovo fan interface.

- **How it works.** When the selected mode needs a curve, full speed or a limit, the service saves the current Lenovo mode, switches the firmware to Lenovo Custom mode, writes the values and reads them back. It checks them every 10 seconds. The firmware runs the curve and the limit. PowerModes never reacts to temperature itself and leaves the firmware's thermal protection alone.
- **Curve.** Ten points with fixed CPU and RTX temperatures and ten fan levels from 1400 to 5200 RPM. The curve always rises and cannot go below a minimum close to Lenovo's own Quiet mode.
- **RTX power.** Custom mode starts with lower RTX power. In Gaming and Maximum the service therefore also writes the GPU power values of Lenovo Performance mode. CPU limits stay with UXTU and are applied again after every Lenovo mode change.
- **AC power only.** On battery the previous Lenovo mode returns and Lenovo controls the fans. Custom mode comes back with AC power. Lenovo may refuse it with a weak adapter, and the window then shows a warning.
- **Only 82XT with BIOS LYCN50WW.** The service checks the model, BIOS version and firmware tables before the first write. After a BIOS update fan control stays off with a warning until that version has been checked.
- **Fn+Q wins.** A Lenovo mode chosen with Fn+Q stays until you choose a mode in PowerModes. The curve and the RTX limit do not work until then, and both windows say so. To return control to PowerModes, click any mode tile or click **Activate** on a mode’s settings page. You can reselect the current mode. Saving changed fan or limit settings for the current mode also returns control. Detection takes up to 10 seconds.
- **Other tools.** Do not use Custom mode of Lenovo Legion Toolkit, Vantage or Legion Zone together with a PowerModes curve or limit. They overwrite the same values. PowerModes corrects them at most three times a minute, then gives control back to Lenovo and shows a warning. A Lenovo mode chosen in another tool is treated like Fn+Q.
- **Recovery.** The previous mode is kept in `lenovo-restore.json` next to settings.json (`%ProgramData%\PowerModes`, or the preview folder) while control is active. It returns when the service stops. After a crash the next start either takes control again or restores it. If restoring fails, choose a mode with **Fn+Q**, then select a PowerModes mode to try again.
- **Readings.** Both windows show the speed of the two fans. In Gaming and Maximum the RTX temperature comes from the firmware while Windows reports the card as awake, so it does not need NVML. With a limit set, the settings strip shows it as `68° / 75°`.
- **Downgrade.** An older PowerModes version rejects a settings.json saved by this version. It renames the file to `.bad` and loads the defaults. Service and tray must be the same version; the installer publishes both.

The fan interface was decoded from public sources and read-only measurements. Its effect on the laptop still needs the owner's acceptance below.

## Statistics

Open **Settings → Statistics** to view CPU and RTX 4060 power and frequency charts for the last 10 minutes, hour, day or week. Each line shows the average. The shaded band spans the minimum and maximum, so even a one-second peak stays visible in the weekly view. The table below each chart lists the average, minimum, maximum and time covered by the data. Hover over a chart or focus it and use the arrow keys to inspect a point in time.

- **When it records.** The tray samples data once per second. In Gaming and Maximum, recording continues even on battery power or with all windows closed. In other modes, recording runs only while the panel or settings window is open. Choose **Exit** from the tray menu to stop recording.
- **RTX data.** Only in Gaming and Maximum, only while Windows reports the card as busy, and only if the copy was installed with `-NvidiaGateVerified`. Without it the page says why RTX data is missing. Recording uses the same checks as the readings in the windows.
- **Gaps.** Sleep, a closed tray, a mode that is not recorded or an RTX that is not busy leave a gap. They are never shown as zero, and the statistics use only real samples. Pauses of up to 5 seconds are normal.
- **Storage.** One file per UTC day in `%LOCALAPPDATA%\PowerModes\usage`, or `%LOCALAPPDATA%\PowerModes\Preview\usage` for the preview. Today and the seven days before it are kept, at most 8 files and 5.3 MiB. Older files are deleted automatically. The files stay on this computer. They are written once a minute, so a crash can lose the last minute.

To fill a folder with a sample week, for example to look at the page in the preview, end the preview tray and run the Debug build:

~~~powershell
dotnet src/PowerModes.Tray/bin/Debug/net10.0-windows/PowerModes.Tray.dll --usage-sample "$env:LOCALAPPDATA\PowerModes\Preview\usage"
~~~

The command refuses a folder that already has recorded files.

## Build and verify

Hover over the tray icon to see the running version. All projects share a four-part version (`major.minor.build.revision`) defined in [Directory.Build.props](Directory.Build.props). For each release, update `Version` there once and publish the tray and service together. The first release is `0.0.0.1`. For a small fix, increment the last number to `0.0.0.2`.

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

The installed service uses [LibreHardwareMonitorLib 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/tag/v0.9.6) (MPL 2.0) with only the CPU group enabled. For NVIDIA, Windows engine counters on the NVIDIA adapter must show consecutive activity. [NVML](https://docs.nvidia.com/deploy/nvml-api/latest/api/group__nvmlDeviceQueries.html) calls are disabled until the owner validates the gate and installs with the additional `-NvidiaGateVerified` switch. Even then, the GPU may not report its memory temperature. PowerModes infers the **asleep** status from inactivity. Unavailable readings appear as **N/A** or a dash.

To uninstall, exit the tray and UXTU, then run the following as the same elevated account.

~~~powershell
.\install\Uninstall.ps1
~~~

If PowerModes shows the warning that it could not restore the previous Lenovo mode, choose a mode with **Fn+Q** before uninstalling, because uninstall removes the saved mode.

Uninstall stops the service, restores saved per-app GPU preferences, power scheme values and the two UXTU options, removes owned startup and service entries and archives saved settings locally. Restart UXTU or reboot to replace the last firmware limits. There is no reliable readback of the original SMU limits. The obsolete task is never deleted automatically. Recorded statistics stay in `%LOCALAPPDATA%\PowerModes\usage`. Delete that folder by hand if you do not need them.

## User acceptance

Hardware checks remain outstanding. Verify UXTU in session 0, the effective clocks, boost and thermal caps, the 10-second reapply cycle after Fn+Q, cold and hybrid boot, sleep and hibernate, background power draw, GPU sleep before and after opening the UI, and uninstall restoration. Neither build tests nor the preview run these checks. Validate each executable name and GPU choice in its launcher.

Fan control also needs acceptance on the laptop. Press Fn+Q if anything looks wrong.

- In LLT leave Custom mode, select Performance, then close LLT, Vantage and Legion Zone.
- With the default settings, check that Fn+Q, the fans and the Lenovo mode behave as before.
- Raise the Gaming curve and compare the fan speed with it at several temperatures. Check Maximum and the return to Auto.
- Set the RTX limit to 75 and play for 15 minutes. Compare RTX power with Lenovo Performance mode at limit 0.
- Check CPU limits after entering and leaving control.
- Measure how long one enter takes, from selecting a mode with a curve until the fan settings are applied. The target is at most 3 seconds. Calls to the Lenovo WMI interface have no time limit, so a call that never returns would stop the whole service loop, including CPU limits and the release on battery or service stop.
- Press Fn+Q, then unplug, plug in, sleep and wake. The curve must stay off until you select a PowerModes mode again.
- Without Fn+Q, unplug and plug in, sleep and wake, and reboot. The curve and limit must return without the Fn+Q text.
- Stop the service, kill its process and uninstall while control is active. The earlier Lenovo mode must return.
- In Idle with a curve, check that the RTX still detaches. In Gaming with a window open and no game, check that it still falls asleep.

Background recording needs these checks with the installed version:

- Without `-NvidiaGateVerified`, the Statistics page shows the NVIDIA note and CPU data is recorded.
- With the approval, play for 15 minutes with all windows closed. RTX power and frequency must match another monitoring tool within a few percent. Compare frame times with the tray running and exited.
- Leave Gaming active on the desktop with all windows closed and no game. The RTX must still fall asleep and stay asleep, as it does with the tray exited.
- In a game, with the approval, open the Statistics page after at least 10 minutes and choose the 10-minute view. Look for gaps in the RTX lines that repeat about every 10 seconds. The service applies the CPU limits again at that interval, which can delay the sensor readings. If there are such gaps, note how long they are.
- After a long session, check the CPU use of the tray and the service, and that CPU limits and fan control behave as before.
- Sleep and wake, reboot, unplug and plug in. Sleep and reboot must leave gaps, and earlier history must remain.
- After a week of use, the `usage` folder must have at most 8 files and 5.6 MB.

The optional console probe counts only the backtick key while its console has focus. With elevation it also records Lenovo WMI event IDs. It writes a timestamped local report on the desktop. It does not install a keyboard hook. Keep the console focused during the three prompts.

~~~powershell
dotnet run --project tools/PowerModes.HotkeyProbe -- --seconds 60
~~~
