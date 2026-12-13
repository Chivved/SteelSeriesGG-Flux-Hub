# Builds Ambient.exe as a single file into .\app — the folder a launcher/hub should run.
# config.json, log.txt and status.json live next to it and are never overwritten by this script.
# If the app is running from .\app, it is stopped cleanly first and restarted afterwards.
#
#   powershell -ExecutionPolicy Bypass -File .\publish.ps1

$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$out = Join-Path $project 'app'
$exe = Join-Path $out 'Ambient.exe'

$wasRunning = $false
if (Test-Path $exe) {
    $running = Get-Process Ambient -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
    if ($running) {
        $wasRunning = $true
        & $exe --stop | Out-Null
        $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
    }
}

dotnet publish $project -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

if ($wasRunning) { Start-Process $exe -WorkingDirectory $out }
Write-Host "Published to $exe"
