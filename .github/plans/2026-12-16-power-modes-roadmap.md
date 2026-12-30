# PowerModes progress

- [x] Core model, dry-run server and original tests.
- [x] Keep all application rules in settings. Start empty, preserve existing rules and restore the manual mode on exit.
- [x] Restore the agreed RU tray designs, telemetry strip, profile editing, settings, app rules, hotkeys and notifications. Apply Kartograf's Graphite styling.
- [x] Connect tray and service via validated JSON. Persist settings and manual mode. Handle app priority, overrides, sleep, boot, battery and reapply.
- [x] Add isolated simulation fixtures, controller tests, offline WPF renders and preview launcher.
- [x] Implement gated service adapters, CPU-only LHM, GPU engine activity gate, NVML opt-in, reversible preferences, startup and owner-run deployment scripts.
- [x] Build, format, run tests, inspect WPF screenshots and exercise the dry-run service.
- [x] Add persistent Russian and English language selection, symbols for the five modes, native application icons and checks for both languages.
- [x] Display dedicated memory usage for RTX or Radeon without NVML, show Radeon 780M utilization, and request Hybrid for an unavailable RTX 4060 in Gaming and Maximum on 82XT. Firmware switching still needs device acceptance.
- [x] Request iGPU-only in Idle, Light and Medium and verify firmware and RTX detachment. Safe ejection succeeded manually in D3. Separate waiting for sleep from an eject failure and show the most active RTX process after gaming. Service acceptance still needs an AC and battery test with the panel on each GPU.
- [x] Add fan modes and a curve editor for every mode and an RTX temperature limit for Gaming and Maximum through Lenovo Custom mode, with a hardware gate, crash-safe restore, yielding to Fn+Q, fan RPM and simulated fans. Tested with fake hardware and in preview only.
- [ ] Owner hardware acceptance of fan control: curve payload and readback, full speed, RTX limit and power, CPU limits, Fn+Q, adapter changes, sleep, reboot, service stop and crash, RTX sleep and detachment, uninstall. See README.
- [x] Record CPU and RTX power and frequency once a second, in the background in Gaming and Maximum, keep 7 days, and show charts with statistics for 10 minutes, hour, day and week. Tested with simulated readings only.
- [ ] Owner hardware acceptance of recording: RTX values against another tool, frame times, RTX sleep in Gaming without a game, CPU use, gaps after sleep and reboot, folder size. See README.
- [ ] Owner acceptance of elevated installation, limits, sleep, cold/hybrid boot, service recovery, GPU gate, sensor readings, game-specific choices and restoration. See README.
- [ ] Determine whether firmware exposes a usable Fn+backtick event. Keep Ctrl+Alt+backtick available.
