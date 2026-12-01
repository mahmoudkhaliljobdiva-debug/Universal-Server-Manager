param(
    [Parameter(Mandatory=$true)]
    [ValidatePattern('^native-v[0-9]+\.[0-9]+\.[0-9]+$')]
    [string]$Version
)
$ErrorActionPreference = 'Stop'
$repo = 'mahmoudkhaliljobdiva-debug/Universal-Server-Manager'
$install = Join-Path $env:LOCALAPPDATA 'UniversalServerManager'
$exe = Join-Path $install 'ServerManager.exe'
if (Get-Process ServerManager -ErrorAction SilentlyContinue) {
    throw 'Close all Server Manager windows before updating.'
}
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'Install GitHub CLI and sign in using gh auth login, or download manually from GitHub Releases.' }
$stage = Join-Path ([System.IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    gh release download $Version --repo $repo --pattern 'ServerManager.exe' --pattern 'SHA256.txt' --dir $stage
    if ($LASTEXITCODE -ne 0) { throw 'Download failed. Check GitHub authentication and release availability.' }
    $candidate = Join-Path $stage 'ServerManager.exe'
    $hashFile = Join-Path $stage 'SHA256.txt'
    $expected = ((Get-Content $hashFile -Raw).Trim() -split '\s+')[0]
    if ($expected -notmatch '^[a-fA-F0-9]{64}$' -or (Get-FileHash $candidate -Algorithm SHA256).Hash -ne $expected) { throw 'Checksum mismatch. Update aborted.' }
    New-Item -ItemType Directory -Path $install -Force | Out-Null
    $next = Join-Path $install 'ServerManager.new'
    Copy-Item $candidate $next -Force
    if (Test-Path $exe) { [System.IO.File]::Replace($next,$exe,($exe + '.bak')) }
    else { Move-Item $next $exe }
    Write-Host "Installed $Version at $exe. Previous EXE retained as .bak if one existed. Settings unchanged. Launch manually." 
} finally { Remove-Item $stage -Recurse -Force }
