# Universal Server Manager — native WPF preview (0.2.0)

This is the native Windows version, without Edge, a WebView, HTML, or a local HTTP server. The previous Go application remains in the repository root. No real server has been tested with this implementation yet.

## Design and functionality
Native WPF controls, three summary numbers, compact server rows and Disk / Inodes / RAM progress bars. Includes demo data, Linux inventory, SSH health and approved maintenance commands, history, local thresholds, session-only monitoring every 15 minutes, and a Releases link. No automatic destructive operations. The adapter interface is designed for future platforms; only Linux is implemented. This preview uses Windows OpenSSH with strict host verification and existing keys/agent, not SSH.NET; JSON persists locally instead of SQLite. No interactive password authentication, Windows/WinRM, persistent scheduling, SQLite, or enterprise audit/RBAC yet.

Native state lives in %APPDATA%\UniversalServerManager\native-state.json, with a backup on subsequent saves. On first launch the app imports existing Go state.json if present and resets saved metrics so they are checked again. It does not modify the old state. Keep state and logs private. Use authorized test servers only. Remote permission is required for every operation; no automatic sudo. Closing an SSH process does not guarantee cancellation on the remote host.

## Build on Windows
Install .NET 10 SDK. From the repository root:
```powershell
dotnet publish native/ServerManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o native-dist
```
Run native-dist/ServerManager.exe. Windows OpenSSH Client is required for live connections. The self-contained package includes .NET but may extract native runtime files and is unsigned until code signing is configured.

## Deployment and updates
The Native Windows WPF workflow builds on native source pushes to native-wpf or main, and on tags native-v*. Check the Actions run and download the artifact named Native-ServerManager-Windows-x64. For a release, after successful CI, create and push a tag such as native-v0.2.0 on the reviewed commit. The tag must match the project version. CI publishes the executable, checksum, and Update.ps1 to GitHub Releases only after a successful build/smoke test. The legacy v* tags still belong to the Go workflow.

Use the application's Check for updates button to open Releases, sign in, download the matching native EXE and SHA256.txt, verify the checksum, close the app, then replace its executable. Alternatively run Update.ps1 from a trusted release with the desired native version after signing in with GitHub CLI:
```powershell
.\Update.ps1 -Version native-v0.2.0
```
It installs to %LOCALAPPDATA%\UniversalServerManager and retains a previous EXE as .bak. The script does not launch the downloaded executable. It requires your own authorized GitHub CLI session for this private repo; no token is embedded. Rollback: close the app, restore the .bak executable and use a compatible data schema. Verify publisher/signature once signing is configured; a same-release checksum is an integrity check, not publisher authentication.

For each update: change source, bump Version in ServerManager.csproj, push a reviewed commit, let CI pass, tag the version, download the release. Avoid committing the large self-contained .NET EXE to ordinary Git history. Releases provide a stable download location and version history without bloating the repository.

## Limitations
No Windows compilation or real-server acceptance test has been confirmed yet. Smoke tests do not replace an interactive Windows or security review. No silent updater or code signing has been configured.
