# Universal Server Manager — 0.1 preview

A local Windows x64 application with the compact dashboard design (three KPIs and Disk / Inodes / RAM progress bars). The EXE is a Go program with an embedded HTML UI. It binds only to an ephemeral IPv4 loopback port and opens a Microsoft Edge app window (default browser fallback). No cloud backend, Node.js or Go installation is required for normal use. This is not a Tauri build, not a native WebView, and not a complete universal monitoring product yet.

## Run

Open `dist/ServerManager.exe` on Windows 10/11 x64. This is an unsigned preview, cross-compiled on Linux; Windows startup and corporate endpoint-security acceptance have not been verified. Do not bypass company security policy. Use Exit app to stop the local process. Closing the browser window alone may leave the process running; use Task Manager to terminate it if needed. Run one instance at a time.

The initial demo is fictional. Add a real Linux server to switch to live data. Use only authorized servers. Windows OpenSSH Client (`ssh.exe`) must already be installed and available on PATH. The application uses existing OpenSSH keys/agent and BatchMode; interactive password authentication and PuTTY PPK are not implemented. Establish trust with a separately verified host fingerprint using OpenSSH, before adding a server; never disable host key checking. The remote account must have authorized access to each command. Do not use root accounts unnecessarily. Docker access may be equivalent to root access.

## Implemented in this preview
- Local server inventory, environment filter, search, add/edit/remove, local JSON persistence.
- Linux disk/inode/RAM health collection via SSH; highest non-tmpfs/non-overlay filesystem percentage, not every mount. Unknown values appear as N/A. No CPU collection yet.
- Fixed read-only commands for health, disk, inodes, RAM, Docker usage, large log inspection, journal usage; no automatic sudo.
- Explicit manual Docker build cache cleanup, preflight/after Docker usage reports, confirmation with server name. No recursive deletion. Test on non-production first. Timeout does not guarantee remote process cancellation.
- Local history (last 200 entries, output limited to 64 KiB per invocation), thresholds, up to five concurrent requests. History may contain sensitive host information and is not an immutable audit log. No credentials are stored. Restrict access to your Windows profile and do not publish history/configuration.
- Optional 15-minute health refresh while the window remains open. No persistent scheduler or unattended maintenance.

## Not implemented
Windows/WinRM, HTTP, SNMP, database, Kubernetes, cloud adapters; SSH passwords, credential vault, formal adapter SDK, SQLite, full metrics charts, groups/workspaces, automatic remediation, production RBAC/approval workflows, installer, signing, persistent scheduler, system tray, alerts, and real-server testing. The SSH adapter is currently a Linux implementation in main.go. Future adapters should implement typed capability discovery, health checks, and fixed allowlisted operations before being exposed to the UI.

## Build and GitHub downloads
Install Go 1.23+ for development. `go test ./...` and `go build .` run locally. On Windows, use `go build -trimpath -ldflags '-s -w -H=windowsgui' -o dist/ServerManager.exe .`.

Create a private GitHub repository named `Universal-Server-Manager`. Extract the archive and push the project files (including hidden `.github/workflows/windows.yml`) to main. The workflow builds on push or manual dispatch and exposes `Universal-Server-Manager-Windows-x64` under Actions > successful run > Artifacts. Tag `v0.1.0` and push the tag to publish a downloadable EXE and SHA256 under Releases. The workflow itself has not yet run on GitHub. The ZIP also includes the locally built EXE under `dist/` for immediate use. Keep server configuration and logs out of GitHub.

## Security notes
The UI is local, with a random per-process API token and strict loopback Host checking. It has no unrestricted shell. Local user access is not an enterprise security boundary. No real production operation has been tested. Review with your security team before production usage.
