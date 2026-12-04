# Universal Server Manager — native WPF preview (0.2.2)

This is the native Windows version, without Edge, a WebView, HTML, or a local HTTP server. The previous Go application remains in the repository root. No real server has been tested with this implementation yet.

## Design and functionality
Version 0.2.2 adds the generated server maintenance logo to the header, native window and executable icon. The Light / Dark / System buttons update the native Fluent theme and dashboard palette immediately. The preference is stored in the existing local state; System follows the Windows AppsUseLightTheme setting while the application is open. No credentials or existing server settings are changed.
Native WPF controls, three summary numbers, compact server rows and Disk / Inodes / RAM progress bars. Includes demo data, Linux inventory, SSH health and approved maintenance commands, history, local thresholds, session-only monitoring every 15 minutes, and a built-in updater. No automatic destructive operations. The adapter interface is designed for future platforms; only Linux is implemented. This preview uses Windows OpenSSH with strict host verification and existing keys/agent, not SSH.NET; JSON persists locally instead of SQLite. No interactive password authentication, Windows/WinRM, persistent scheduling, SQLite, or enterprise audit/RBAC yet.

Native state lives in %APPDATA%\UniversalServerManager\native-state.json, with a backup on subsequent saves. On first launch the app imports existing Go state.json if present and resets saved metrics so they are checked again. It does not modify the old state. Keep state and logs private. Use authorized test servers only. Remote permission is required for every operation; no automatic sudo. Closing an SSH process does not guarantee cancellation on the remote host.

## Build on Windows
Install .NET 10 SDK. From the repository root:
```powershell
dotnet publish native/ServerManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o native-dist
```
Run native-dist/ServerManager.exe. Windows OpenSSH Client is required for live connections. The self-contained package includes .NET but may extract native runtime files and is unsigned until code signing is configured.

## Deployment and updates
The Native Windows WPF workflow builds on native source pushes to native-wpf or main, and on tags native-v*. Check the Actions run and download the artifact named Native-ServerManager-Windows-x64. For a release, after successful CI, create and push a tag such as native-v0.2.0 on the reviewed commit. The tag must match the project version. CI publishes the executable, checksum, and Update.ps1 to GitHub Releases only after a successful build/smoke test. The legacy v* tags still belong to the Go workflow.

### Built-in updates (0.2.1+)
For this private repository, each Windows user must install GitHub CLI and authenticate once with their own account that has access to the repository (gh auth login). The updater reads the authenticated session token in memory only, uses GitHub's HTTPS release API, and never embeds or persists a token. The app checks at startup and every 30 minutes while open, and supports manual checking. It selects the highest newer published native-vMAJOR.MINOR.PATCH release with the expected EXE and checksum assets, including preview releases. When an update is available, the button displays its version. Click Update available to download immediately within the WPF window, watch the animated bar with real byte/percentage progress, then select Restart and update. No browser or release-page redirect is used by the app. The app blocks new maintenance work and stops its timers during installation. A separate helper waits for the running application to exit, verifies the staged executable again, replaces the executable at its current path, retains an .exe.bak backup, and restarts the application. A writable installation directory is required. No elevation is requested. The temporary helper copy can remain in the user's temp folder; clean it only after the updater finishes.

The update uses the GitHub release SHA256 checksum and authenticated HTTPS. This checks integrity, not independent publisher authenticity. The app is unsigned; code signing and independent signature validation are required before external/production deployment. A client must have access to the private repository (do not distribute a shared access token). For customers outside the repository, design an authenticated distribution service or a separate public signed release repository without source code. No client is silently updated; installation is explicitly confirmed. If a replacement fails the previous executable is retained; if launch itself fails the helper attempts rollback. For a later startup failure, close the app and manually restore .exe.bak. Local data schema remains version 1. Back up state before future schema migrations.

For clients still on 0.2.0, manually install 0.2.1 once. The older version does not contain this feature. The existing Update.ps1 remains a manual authenticated installation alternative.

For each update: change source, bump Version in ServerManager.csproj, push a reviewed commit, let CI pass, tag the version, download the release. Avoid committing the large self-contained .NET EXE to ordinary Git history. Releases provide a stable download location and version history without bloating the repository.

## Limitations
Version 0.2.0 passed Windows publish and startup smoke test. Version 0.2.1 passed the Windows build and startup smoke test. The 0.2.2 logo and theme smoke test and end-to-end update test must pass independently. Real-server acceptance, code signing and external customer distribution remain unverified. Smoke tests do not replace interactive or security review.
