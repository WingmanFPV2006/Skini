param([string]$PostgresBin='D:\Program\PostgreSQL17\bin')
$ErrorActionPreference='Stop'
& (Join-Path $PSScriptRoot 'Setup-Local.ps1') -PostgresBin $PostgresBin
Push-Location (Split-Path $PSScriptRoot -Parent)
try { dotnet run --project src/Skini.Api --launch-profile Skini.Api }
finally { Pop-Location }
