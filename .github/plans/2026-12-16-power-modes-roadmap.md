# PowerModes progress

- [x] Core model, dry-run server and original tests.
- [x] Restore the agreed RU tray designs, telemetry strip, profile editing, settings, app rules, hotkeys and notifications. Apply Kartograf's Graphite styling.
- [x] Connect tray and service via validated JSON. Persist settings and manual mode. Handle app priority, overrides, sleep, boot, battery and reapply.
- [x] Add isolated simulation fixtures, controller tests, offline WPF renders and preview launcher.
- [x] Implement gated service adapters, CPU-only LHM, GPU engine activity gate, NVML opt-in, reversible preferences, startup and owner-run deployment scripts.
- [x] Build, format, run tests, inspect WPF screenshots and exercise the dry-run service.
- [x] Add persistent Russian and English language selection, symbols for the five modes, native application icons and checks for both languages.
- [x] Display Radeon 780M utilization and memory, and request Hybrid for an unavailable RTX 4060 in Gaming and Maximum on 82XT. Firmware switching still needs device acceptance.
- [x] Request iGPU-only in Idle and verify firmware and RTX detachment. Restore Hybrid/Auto for Light and Medium. Device acceptance still needs an AC and battery test with the panel on each GPU.
- [ ] Owner acceptance of elevated installation, limits, sleep, cold/hybrid boot, service recovery, GPU gate, sensor readings, game-specific choices and restoration. See README.
- [ ] Determine whether firmware exposes a usable Fn+backtick event. Keep Ctrl+Alt+backtick available.
