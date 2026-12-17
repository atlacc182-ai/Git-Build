# Git-Build 2.0.0

Git-Build is a local-folder build manager for Windows x64, written in C# with .NET 8 and Windows Forms. It supports .NET, Visual Studio C++, Node, Python, Maven, Gradle, CMake, Make, Cargo, Go, Ruby and Docker.

## Install

Run `Git-Build-Setup.exe`, choose an empty folder (default: `%LOCALAPPDATA%\Git-Build\App`) and select shortcuts. The installer includes the .NET desktop runtime. Compilers, SDKs and package managers for projects are separate. Close the app before upgrading. Remove it through Windows Installed Apps or Setup. User history and preferences are retained.

## Workflow

1. Browse to a local project or drop folders. Inspect the readiness checks. Multiple dropped folders go to Queue.
2. Choose **Review build**. Enable targets and steps, reorder targets and edit plain arguments. Changing configuration or incremental mode regenerates the commands. PowerShell helpers are read-only and can be deselected.
3. Review every command and working directory before approving. Untrusted builds may modify files, install software, use credentials and access the network. A high score is not a safety guarantee.
4. Follow output under Logs. History has per-run details, reports and files. Select artifacts to export a ZIP, reveal a file in Explorer or compare with the previous successful snapshot.

See [User guide](docs/USER_GUIDE.md), [architecture](docs/ARCHITECTURE.md), [changelog](CHANGELOG.md) and [verification](docs/QA_CHECKLIST.md).

## Build on Windows

Use a .NET SDK capable of targeting .NET 8 with Windows Desktop targeting packs. From the repository folder in PowerShell:

```powershell
dotnet restore .\Git-Build.sln --configfile .\NuGet.Config -m:1
dotnet build .\Git-Build.sln -c Release --no-restore -m:1
.\OPEN-GIT-BUILD.bat
```

Alternatively, `.\RUN-GIT-BUILD.bat` restores, builds and opens the app. The executable is under `src\Git-Build.App\bin\Release\net8.0-windows`. Run `.\BUILD-INSTALLER.bat` for the self-contained Windows x64 installer. Runtime packs must be cached or accessible through NuGet. Generated payloads, publish folders and binaries must not be committed.

## Local data

Git-Build stores settings, run records and logs in `%LOCALAPPDATA%\Git-Build`. There is no Git-Build telemetry. External tools have their own network behavior. The app hashes selected environment variables rather than persisting their values and screens common credential patterns. Arbitrary compiler output and user-entered arguments can still contain confidential data. Never put secrets in the editor; inspect logs and JSON reports before sharing.
