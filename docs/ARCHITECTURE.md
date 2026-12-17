# Architecture

- Git-Build.Core contains records, command specifications and service contracts.
- Git-Build.Infrastructure owns scanning, plan generation, validation, processes, dependencies, diagnostics, run journals and artifact management.
- Git-Build.App is the Windows Forms composition root. MainForm partials separate dashboard and settings, review, and queue/history interactions. The UI handles approval, not dependency remediation policy.
- The legacy Git repository service is retained; desktop builds start from a local directory.
- The separate Windows installer embeds a ZIP produced by BUILD-INSTALLER.bat.

ProjectScanner walks a bounded tree without following reparse points. BuildSystemDetector supplies recipes. BuildPlanner creates stable step IDs and a SHA-256 fingerprint from selected manifests, common lock inputs, environment identifiers and reviewed commands. This is a deterministic plan/environment fingerprint, not a full source digest or a promise of byte-identical outputs. Tool identities use file version metadata where available, a file timestamp otherwise, plus a path hash. Installed .NET SDK versions come from dotnet --list-sdks.

BuildSession receives a reviewed plan, uses a separate approval callback for installations and fixes and processes one step at a time. Project concurrency is bounded by the UI scheduler. ProcessRunner streams stdout/stderr; the UI drains messages in batches. BuildJournal atomically replaces individual JSON records under Logs, with per-run logs and a read-only fallback for the old build-history.json format. Newly written command lines are screened at argument review. Treat all project output as potentially sensitive.
