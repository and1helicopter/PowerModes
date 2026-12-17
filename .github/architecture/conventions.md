# PowerModes architecture

The [README](../../README.md) contains defaults, usage, installation and owner acceptance. Screens are in [docs/screens](../../docs/screens).

## Core

Pure C# under net10.0. The enum order Idle, Light, Medium, Game, Max defines both cycling and rule priority. Validate every complete profile and the settings object on receipt. Limits are 40–80 °C, 5–65 W with sustained ≤ peak, 0 or 800–5400 MHz. Idle is allowed and Max forbidden on battery. The highest permitted mode below a blocked candidate wins.

ModeSession owns the persistent manual choice and temporary rule override. Active rule instances replace manual mode. A manual selection while any rule is active becomes temporary until the final matching process exits. Additional rule apps do not clear it. A manual Max becomes Game on battery and stays Game when AC returns. An override Max becoming Game does not overwrite a previous manual Light. Rule-only Max is capped just for the duration of battery operation. Boot resets overrides. Sleep and restart retain them while a matching rule remains.

GameLibrary ships 22 integrated and 26 NVIDIA candidates. Prefer an exact path, then a unique executable name. Never launch a path supplied by a profile. Image hints are provisional. On first local path recognition the controller pins that executable. Users may rebind it. GPU preferences are per executable and survive process exit.

ModeEngine.BuildPlan maps sustained power to STAPM and slow, peak to fast in mW and temperature to tctl and cHTC. Times are 64 and 128. Game and Max add the configured VRM current arguments. Windows processor boost uses 0 or 4. Read current AC and DC settings and save originals before writing differences. Activate the updated scheme via powrprof.

## Service and IPC

Service, Tray and Tests target net10.0-windows. Both executable projects depend on Core. Tests also reference Service for isolated controller fixtures and Tray for localization.

- Preview is a console server on PowerModes.DryRun with a per-user pipe. Its state lives in LocalAppData/PowerModes/Preview or a --data directory. Override the preview inputs through dry-run-state.json. Null RunningPaths means local process observation. Null OnBattery means Windows power state.
- Installed mode requires --service, Windows Service Control Manager and LocalSystem. The service uses ProgramData/PowerModes and PowerModes.Legion.v1. Only SYSTEM and the configured local SID are allowed. Network clients are denied. The tray checks the pipe's server PID against SCM before using settings.
- The server accepts one newline-terminated UTF-8 JSON request per connection, limited to 256 KiB. The commands are status, setMode, next, saveModeSettings, resetMode, saveRules and saveBehavior. No raw tuning arguments, paths to launch or administrative actions. Success contains state with config, decision, onBattery, running, optional sensors, simulated and warning. Bad requests return an error.
- Periodic ticks run independently of the UI. EnvironmentReader detects cold and hybrid boot via Kernel-Boot 27 and service power events, polls relevant executables and checks power state. Controller persists manual choice, override, boot ID and configuration atomically. When startup is off it waits for the first tray request after a new boot. Reapply at mode, profile, battery, resume and reset changes, and every 10 s. An apply error is reported separately from the requested mode.
- Elevated UXTU invocation uses a fixed Program Files location and validated arguments. The script backs up and disables competing GUI reapply settings. The tray checks for renewed conflicts.
- GamingGraphics runs only in the installed service. On 82XT Idle, Light and Medium request iGPU-only through Lenovo GameZone after checking Radeon availability. It saves the previous Hybrid/Auto mode before writing and attempts restoration on service stop. Gaming/Maximum can request Hybrid during a pending detach. Verify firmware and PnP on subsequent ticks and notify Lenovo of actual RTX presence. Only request Windows safe ejection for the specific 82XT RTX in D3 after iGPU-only confirmation. Recheck active power states after 2 s and throttle actual eject requests to 30 s within the same transition. The tray uses engine deltas by PID without NVML in the three integrated modes. Never disable a device, kill applications or change the MUX. GpuSensors matches Windows dedicated usage and DirectX capacity by adapter LUID. The memory tile selects RTX when present and otherwise Radeon, independently of optional temperature readings.

## Tray

WinForms NotifyIcon plus WPF views. MainWindow is the tile popup and compact context menu. SettingsWindow is modeless with a persistent telemetry strip. Ui helpers and Graphite.xaml share colors, type and controls. RenderChecks captures real WPF controls offline in Debug. App.Send serializes calls. The tray draws only confirmed selections, uses the effective profile in notifications, and registers a configurable global shortcut with RegisterHotKey. Closing the tray leaves the service running.

The tray reads Russian strings from Strings.resx and English from the en satellite assembly. Locale applies the user's language before constructing windows and translates the existing v1 reason and error messages for display. Keep the Russian v1 tokens synchronized with Core and Service. Each user has a separate language.txt for preview and installed sessions. Language changes rebuild labels, retain draft fields and refresh the tray tooltip without a settings request.

Icons.cs draws the five mode symbols with the shared color palette. The notification area keeps its numbered marker. App icons come from local executable files on bounded background workers. Missing files retain the built-in symbol.

Only visible flyout/settings views request sensors. The service opens LibreHardwareMonitor for CPU only. Tray reads Windows GPU engine counters, requires consecutive positive samples and an explicit installed validation flag before using NVML. The preview never calls NVML. HKCU preference backups precede writes and are restored by removing a profile or selecting «Не менять». The installed Run entry reflects StartWithWindows. Preview writes planned actions to a text file only.

## Still to validate on this device

The owner must verify CPU limits, clocks, battery events, event 27 mapping, session-0 UXTU, suspend and resume, NVIDIA sleep, driver readings, game filenames and graphics preferences, autostart and full install/uninstall. Fn+backtick support is unconfirmed. The console tool records only focused backtick counts and optional Lenovo event IDs. Fans and other tools' configuration outside UXTU are out of scope.
