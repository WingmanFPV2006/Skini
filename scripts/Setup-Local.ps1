param([string]$PostgresBin='D:\Program\PostgreSQL17\bin')
$ErrorActionPreference='Stop'
$repoRoot=Split-Path $PSScriptRoot -Parent
$localRoot=Join-Path $repoRoot '.local'
New-Item -ItemType Directory -Path $localRoot -Force|Out-Null
if(-not (Test-Path -LiteralPath (Join-Path $PostgresBin 'initdb.exe'))){throw 'Set -PostgresBin to the PostgreSQL bin directory.'}
$secretPath=Join-Path $localRoot 'database-secrets.json'
if(-not (Test-Path -LiteralPath $secretPath)){
    $secrets=@{postgresPassword=([guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N'));
        appPassword=([guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N'));port=55432}
    $secrets|ConvertTo-Json|Set-Content -LiteralPath $secretPath -Encoding UTF8
}
$secrets=Get-Content -LiteralPath $secretPath -Raw -Encoding UTF8|ConvertFrom-Json
$dataRoot=Join-Path $localRoot 'postgres'
if(-not (Test-Path -LiteralPath (Join-Path $dataRoot 'PG_VERSION'))){
    $passwordFile=Join-Path $localRoot 'pg-password.txt'
    [System.IO.File]::WriteAllText($passwordFile,$secrets.postgresPassword)
    & (Join-Path $PostgresBin 'initdb.exe') -D $dataRoot -U postgres -A scram-sha-256 --pwfile $passwordFile --encoding=UTF8 --locale=C
    if($LASTEXITCODE -ne 0){throw 'initdb failed'}
}
& (Join-Path $PostgresBin 'pg_ctl.exe') -D $dataRoot status|Out-Null
if($LASTEXITCODE -ne 0){
    $postgresArguments=@('-D',$dataRoot,'-h','127.0.0.1','-p',[string]$secrets.port,'-c','shared_buffers=64MB','-c','max_connections=30')
    $postgresProcess=Start-Process -FilePath (Join-Path $PostgresBin 'postgres.exe') -ArgumentList $postgresArguments -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $localRoot 'postgres.stdout.log') -RedirectStandardError (Join-Path $localRoot 'postgres.stderr.log')
    $postgresProcess.Id|Set-Content -LiteralPath (Join-Path $localRoot 'postgres-process-id.txt')
    for($i=0;$i -lt 50;$i++){
        & (Join-Path $PostgresBin 'pg_isready.exe') -h 127.0.0.1 -p $secrets.port -U postgres|Out-Null
        if($LASTEXITCODE -eq 0){break}; Start-Sleep -Milliseconds 100
    }
}
$previousPassword=$env:PGPASSWORD
try {
    $env:PGPASSWORD=$secrets.postgresPassword
    $psql=Join-Path $PostgresBin 'psql.exe'
    $connection=@('-X','-w','-h','127.0.0.1','-p',[string]$secrets.port,'-U','postgres','-v','ON_ERROR_STOP=1')
    $actualDirectory=& $psql @connection -d postgres -At -c 'SHOW data_directory'
    if($LASTEXITCODE -ne 0){throw 'Cannot authenticate to the dedicated local PostgreSQL cluster.'}
    if([System.IO.Path]::GetFullPath($actualDirectory.Trim()) -ne [System.IO.Path]::GetFullPath($dataRoot)){
        throw 'Port belongs to a different PostgreSQL cluster. No changes were made to it.'
    }
    $exists=& $psql @connection -d postgres -At -c "SELECT datname FROM pg_database WHERE datname='skini'"
    if(-not $exists){
        $roleSql="DO `$setup`$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname='skini_owner') THEN CREATE ROLE skini_owner NOLOGIN; END IF; IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname='skini_app') THEN CREATE ROLE skini_app LOGIN PASSWORD '"+$secrets.appPassword.Replace("'","''")+"'; END IF; END; `$setup`$;"
        $schemaFile=(Join-Path $repoRoot 'database/schema.sql').Replace('\','/')
        $grantsFile=(Join-Path $repoRoot 'database/grants.sql').Replace('\','/')
        $commands=@($roleSql,'CREATE DATABASE skini OWNER skini_owner ENCODING ''UTF8'' TEMPLATE template0;','\connect skini',
            'REVOKE ALL ON DATABASE skini FROM PUBLIC;','GRANT CONNECT ON DATABASE skini TO skini_app;',
            'REVOKE CREATE ON SCHEMA public FROM PUBLIC;','SET ROLE skini_owner;',("\ir '"+$schemaFile+"'"),("\ir '"+$grantsFile+"'"),'RESET ROLE;')
        $setupFile=Join-Path $localRoot 'setup.psql'
        [System.IO.File]::WriteAllLines($setupFile,$commands)
        & $psql @connection -d postgres -f $setupFile
        if($LASTEXITCODE -ne 0){throw 'Database setup failed'}
    }
} finally {$env:PGPASSWORD=$previousPassword}
$settingsPath=Join-Path $localRoot 'appsettings.Local.json'
if(-not (Test-Path -LiteralPath $settingsPath)){
    $adminPassword='Skini!'+[guid]::NewGuid().ToString('N')
    $settings=@{ConnectionStrings=@{Skini=('Host=127.0.0.1;Port='+$secrets.port+';Database=skini;Username=skini_app;Password='+$secrets.appPassword)};
        Bootstrap=@{Enabled=$true;Login='admin';DisplayName='Administrator';Password=$adminPassword};Storage=@{Root=(Join-Path $localRoot 'uploads')}}
    $settings|ConvertTo-Json -Depth 4|Set-Content -LiteralPath $settingsPath -Encoding UTF8
    [System.IO.File]::WriteAllText((Join-Path $localRoot 'demo-accounts.txt'),("Swagger: http://localhost:5080/swagger`r`nLogin: admin`r`nPassword: "+$adminPassword+"`r`n"))
}
Write-Output 'Local database ready on 127.0.0.1:55432. Credentials: .local/demo-accounts.txt (ignored by Git).'
