# Style

## Code

- C# with the latest .NET 10 idioms: file-scoped namespaces, nullable on, implicit usings, collection expressions, primary constructors for trivial types, `switch` expressions.
- Domain types are `sealed record`. Stateless logic is a `static class` (`ModeEngine`, `AppRuleMatcher`). Mutable state is isolated in one class (`ModeSession`).
- Compact code is preferred: short, guard-clause-heavy methods with one-line `if (...) return/throw`. Few comments; a comment explains a magic value (e.g. powercfg GUID names).
- Code, identifiers and logs are in English. UI text is available in Russian and English. `ModeDecision.Reason` remains Russian on the v1 wire.
- The XAML resource dictionary defines shared controls. Use code for dynamic forms, profiles and notifications.
- Fully qualify WPF vs WinForms ambiguous types (`System.Windows.Controls.Button`). Alias WinForms as `Forms`.
- Test names are sentence-like snake_case describing the rule.

## Proposals and reports

- State what is verified, what is simulated and what is unverified, separately.
- For hardware-facing changes, propose the gated design and the validation steps the owner will run, then wait for approval.
- Keep commits scoped. Use the subject `<branch>: <type>: <summary>`, with body bullets per project (Core / Service / Tray / Tests / Tools / Docs).

(Inferred from the existing code and the first feature commit; refine as the owner gives feedback.)
