# PowerModes

Personal Windows 11 desktop app for one Lenovo Legion with a Ryzen 7 7840H, Radeon 780M and RTX 4060 Laptop. Russian and English UI, English identifiers and technical documentation. The UI follows the approved tray variant B, menu A and settings pages with Kartograf Graphite styling. See [README](README.md) and [screens](docs/screens).

## Development boundary

- Run and test in preview. Real installation, removal, CPU tuning, GPU preferences, startup writes and hardware acceptance are owner actions. Never run the installers or use --installed for automated QA.
- Use SimulatedModeApplier and the isolated PowerModes.DryRun pipe in development. Keep the service flag, Windows service identity, per-user ACL, validation and original-value backups intact.
- No global keyboard recording. HotkeyProbe is a separate interactive console diagnostic that counts backticks. Its optional Lenovo WMI support requires elevation. Fn+backtick remains unverified. Default to Ctrl+Alt+backtick.
- No automatic switching based on temperature or load. See [the rules](.github/architecture/conventions.md). Idle is always selectable. Max is never allowed on battery.
- Never call Lenovo WMI methods during development or QA. Use SimulatedFans or the FakeFans test class. Never write Lenovo mode 224.
- Never activate NVIDIA just to see if it is active. Leave NVML opt-in behind a verified gate. Do not use nvidia-smi in QA.
- No commit, push or PR without an explicit request. Avoid shared stashes across worktrees.

- Define games and applications only in user settings. Keep the default rule list empty and matching independent of application titles, executable names and launchers.

## Work map

1. PowerModes.Core owns ModeEngine, ModeSession, configuration, AppRuleMatcher, FanCurve, usage statistics, validation, GPU tokens, wire contracts and the UXTU plan.
2. PowerModes.Service owns the serial pipe loop, atomic settings, observation of processes and power, CPU sensor reads, enforcement and hardware boundaries. Cooling.cs holds the fan state machine and the simulated fans. LegionFans.cs is the only file that calls the Lenovo fan interface.
3. PowerModes.Tray owns all UI, single-instance activation, keyboard registration, GPU sensors, usage recording, user preferences and autostart. UsageRecorder.cs records power and frequency, also in the background in Game and Max, and StatisticsPage.cs with UsageChart.cs shows them. Use Graphite.xaml for control styling, Icons.cs for symbols and Strings.resx / Strings.en.resx for UI text.
4. PowerModes.Tests exercises the pure model and simulated Controller. RenderChecks is a Debug-only offline WPF render command.
5. See [.github/copilot-instructions.md](.github/copilot-instructions.md), [roadmap](.github/plans/2026-12-16-power-modes-roadmap.md) and [conventions](.github/architecture/conventions.md).

## Verification

~~~powershell
dotnet build PowerModes.slnx -warnaserror
dotnet format PowerModes.slnx --verify-no-changes
dotnet test PowerModes.slnx
dotnet src/PowerModes.Tray/bin/Debug/net10.0-windows/PowerModes.Tray.dll --render-check publish/screens
~~~

Review both languages at device scaling. Test mode and settings changes against the dry-run service. Report hardware validation separately and keep README, the architecture map, tests and roadmap up to date.
