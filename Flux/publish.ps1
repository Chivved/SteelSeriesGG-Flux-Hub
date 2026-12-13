# Builds Flux.exe as a single file into .\hub (not .\app, so Flux never lists itself as an app).
# The build also refreshes bin\Release\net9.0-windows\win-x64\Flux.exe.
# settings.json and log.txt next to either exe are never touched. A running Flux (from either place)
# is closed with --exit first (your apps keep running) and reopened in the tray from the same path.
#
#   powershell -ExecutionPolicy Bypass -File .\publish.ps1

$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$out = Join-Path $project 'hub'

$running = @(Get-Process Flux -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$project\*" })
$relaunch = $running | ForEach-Object { $_.Path } | Select-Object -Unique
foreach ($p in $running) {
    & $p.Path --exit | Out-Null
    $p | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}

dotnet publish $project -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

foreach ($exe in $relaunch) { Start-Process $exe -ArgumentList '--tray' -WorkingDirectory (Split-Path $exe) }
Write-Host "Published to $(Join-Path $out 'Flux.exe')"
