# Verification

From a Windows PowerShell prompt at the solution root:

```powershell
dotnet build tests/Git-Build.Tests.csproj -c Release -m:1
dotnet tests/bin/Release/net8.0/Git-Build.Tests.dll
dotnet build tests/ui/Git-Build.UiTests.csproj -c Release -m:1
dotnet tests/ui/bin/Release/net8.0-windows/Git-Build.UiTests.dll
```

These are self-checking console executables, not test adapters. They use disposable folders. The UI suite requires Windows desktop access. The engine suite compiles a small real .NET fixture and uses a controlled executor for repair limits.

Before shipping:

- Exercise queue cancellation, mixed successes, optional parallel builds and settings persistence on real workstations.
- Verify 100%, 150% and 200% DPI, keyboard navigation, real notifications and multi-monitor resizing.
- Test native projects with each supported package manager and inspect output/commands.
- Verify Sandbox mappings on an enabled machine. No network or host write access should be available through the configuration.
- Install, upgrade, launch via Start, and uninstall in a clean Windows x64 VM. Confirm unrelated files and local history survive. Sign the release before public distribution.
