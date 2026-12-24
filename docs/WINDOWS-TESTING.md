# Windows desktop testing

Use a Windows 11 x64 machine with the .NET 10 SDK for development tests. Runtime and installer acceptance should also be repeated on a clean Windows machine without the SDK.

## Build and tests

```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release --no-build
dotnet publish src/Findlume.Desktop -c Release -r win-x64 --self-contained true -o artifacts/publish/win-x64
```

To opt into real local E5 inference tests, set `FINDLUME_TEST_MODEL` to a verified model directory and rerun the test project. The default tests use synthetic embedding data and never download a model.

## Isolated interactive run

The app's first normal launch asks for one or more folders. For a test run, select only `samples/demo`. The internal `FINDLUME_TEST_PROFILE` override places test data under an isolated path. Example:

```powershell
$testProfile = (Join-Path (Resolve-Path .).Path 'artifacts/test-profile')
New-Item -ItemType Directory -Force (Join-Path $testProfile 'Settings') | Out-Null
Set-Content (Join-Path $testProfile 'Settings/desktop-root.txt') (Resolve-Path 'samples/demo') -NoNewline
$env:FINDLUME_TEST_PROFILE = $testProfile
dotnet run --project src/Findlume.Desktop -c Release --no-build
```

Confirm `Invoice` returns the synthetic PDF and page 2, use the filename mode for a metadata-only item, then verify open/reveal/copy against synthetic content. Do not select real user drives for automated tests.

The Sources panel can select supported content extensions and edit bounded size/count/depth limits. Changes apply immediately. For a test, set `FINDLUME_TEST_PROFILE` to an isolated profile, choose `.md` only and a 1 MiB file limit, then verify a large `.txt` remains available by filename while its content is not returned. The tray menu can change the global shortcut. Do not change the user's normal autostart setting during automated checks.

## Installer

Install Inno Setup 6 from its official project distribution, then run:

```powershell
./scripts/build-installer.ps1
```

The setup is generated at `artifacts/installer/Findlume-Setup.exe`. The development-machine test installed to `artifacts/test-install`, launched and searched the isolated `samples/demo` profile, then uninstalled. The test uninstall removed the installation directory and left the synthetic source unchanged. Repeat on a clean standard-user Windows 11 x64 machine: install, start from Start menu, verify WebView2, index a disposable synthetic root, upgrade, uninstall and confirm the source root is unchanged.
