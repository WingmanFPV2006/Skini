param([string]$PostgresBin='D:\Program\PostgreSQL17\bin')
$ErrorActionPreference='Stop'
& (Join-Path $PSScriptRoot 'Setup-Local.ps1') -PostgresBin $PostgresBin
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    dotnet test Skini.sln --logger 'trx;LogFileName=skini.trx' --results-directory .local/test-results
    if($LASTEXITCODE -ne 0){throw 'Tests failed'}
} finally { Pop-Location }
