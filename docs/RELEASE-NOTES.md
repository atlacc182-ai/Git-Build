# Git-Build Release Notes Draft

See [2.0.0 changes](../CHANGELOG.md) for the current release. The notes below describe earlier work.

## Highlights

- Added local-folder build mode so Git-Build can build projects already on disk without requiring a Git URL.
- Added automatic build-system detection for common project types including Node, Python, .NET, Maven, Gradle, CMake, Rust, Go, Ruby, Docker, Make, and Visual Studio C++.
- Added dependency checks and assisted installation flows for missing tools, including PATH refresh inside the running Git-Build session.
- Added live build logs, failure explanations, and artifact collection after successful builds.
- Added Dependency Doctor to check common build tools including Git, Node, npm, .NET 8/9 SDKs, Python, Java, Maven, Gradle, Rust, Go, CMake, Docker, Ruby, Bundler, MSVC, and Android SDK.
- Added Smart Fix Actions to failure explanations for common errors such as missing .NET 9 SDK, npm dependency conflicts, MSVC/C++ toolchain failures, missing Android `local.properties`, incomplete `node_modules`, and missing Gradle.
- Added Build History with recent project folder, detected build system, result, duration, artifact count, and log preview.
- Improved artifact grouping by type: executable, installer, Android package, web bundle, archive, script, library, Java package, and NuGet package.
- Added a modern dark UI pass with Green Black as the default theme plus Blue Black and Purple theme options.
- Added a Settings dialog with appearance controls, animation toggle, tool/dependency status, and advanced diagnostic information.
- Added visible UI animations including startup fade, activity strip motion, build progress dots, log flash, status glow, and active button highlights.
- Added persistent preferences for selected theme, animation toggle, last project folder, and window size.
- Added app icon support across the window, executable, shortcuts, and installer payload.
- Added a single-file Windows installer with install-location selection, Start Menu/Desktop shortcut creation, Windows Search integration, and uninstall support.
- Added portable run-script fixes so copied folders and USB copies resolve paths relative to their current location.

## Build Reliability

- Improved Node artifact collection for build outputs and generated helper launchers when no packaged executable exists.
- Improved Python handling for `requirements.txt`, `pyproject.toml`, `setup.py`, pip upgrades, setuptools/wheel setup, and launcher creation for runnable scripts.
- Improved Go builds to create executables in `Git-Build-Artifacts` instead of only running `go build ./...`.
- Improved Rust/MSVC build handling by running cargo through the Visual Studio developer environment when available.
- Improved Gradle installation fallback by downloading the official Gradle distribution when winget cannot find Gradle.
- Improved Visual Studio C++ diagnostics for missing MSBuild/MSVC workloads.
- Added a repo-local NuGet configuration for more portable .NET restore/build behavior.

## Notes

- Git-Build does not send telemetry or usage data.
- Some third-party repositories still require project-specific SDKs or workloads. Git-Build now reports those missing requirements more clearly instead of crashing.
