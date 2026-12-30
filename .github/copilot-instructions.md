# PowerModes contributor map

Read [CLAUDE.md](../CLAUDE.md), [README](../README.md) and [conventions](architecture/conventions.md). Use the .NET 10 Windows desktop SDK. Build PowerModes.slnx, check dotnet format --verify-no-changes and run dotnet test. Preview is the development and test backend. The owner performs any elevated installation, machine changes and sensor acceptance explicitly.

| Work | Source |
|---|---|
| Defaults, validation, battery, overrides, plan | src/PowerModes.Core/Modes.cs |
| Fan levels, curve limits and validation | src/PowerModes.Core/FanCurve.cs |
| Usage samples, periods, buckets, gaps and statistics | src/PowerModes.Core/Usage.cs |
| IPC records, GPU tokens, settings validation | src/PowerModes.Core/Protocol.cs |
| Application rules from settings only | src/PowerModes.Core/Protocol.cs and Modes.cs |
| Service startup, ACL and requests | src/PowerModes.Service/Program.cs |
| Apply, persistence and lifetime | src/PowerModes.Service/Controller.cs |
| Processes, previews, CPU and boot | src/PowerModes.Service/EnvironmentReader.cs |
| Explicit real backend | src/PowerModes.Service/HardwareAdapters.cs |
| Fan control state machine, backup and simulated fans | src/PowerModes.Service/Cooling.cs |
| Lenovo fan interface, hardware gate and curve payload | src/PowerModes.Service/LegionFans.cs |
| Tray, keyboard, polling and single instance | src/PowerModes.Tray/App.xaml.cs |
| Graphite styles and helpers | Graphite.xaml and Visuals.cs in Tray |
| Display language and translations | Localization.cs, Strings.resx and Strings.en.resx |
| Mode symbols and executable icons | Icons.cs and PowerModes.ico |
| Panel, menu, toast and icon | MainWindow.xaml, MainWindow.xaml.cs, ToastWindow.cs |
| Navigation and pages | SettingsWindow.xaml, SettingsWindow.cs, SettingsPages.cs, ApplicationProfiles.cs |
| Curve editor | src/PowerModes.Tray/FanCurveEditor.cs |
| Recording, day files and retention | src/PowerModes.Tray/UsageRecorder.cs |
| Statistics page, chart and sample week | StatisticsPage.cs, UsageChart.cs and SampleUsage.cs in Tray |
| GPU monitoring, preferences and Hybrid mode | GpuSensors.cs, GpuPreferenceStore.cs and Service/GamingGraphics.cs |
| Unit tests and render checks | tests/PowerModes.Tests and Tray/RenderChecks.cs |
| Owner-only deployment | install/Install.ps1 and install/Uninstall.ps1 |

Treat mode rules as Core behavior. Update tests with any change. The UI supports Russian (default) and English. Keep resource keys and format placeholders aligned. Keep the temperature strip, default values, changed-field indications, mode colors, OS battery restrictions and simulation label visible. Use aliases from Tray/GlobalUsings.cs. Never add an arbitrary launch request to the protocol or activate hardware during ordinary build and test. Avoid implicit Git commits or push operations.
