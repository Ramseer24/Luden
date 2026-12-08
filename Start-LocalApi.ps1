param([switch]$NoBuild)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force .local/database | Out-Null
if (!(Test-Path .local/database/database.json))
{
    & (Join-Path $PSScriptRoot 'Initialize-LocalData.ps1')
}
if (!(Test-Path appsettings.Local.json))
{
    $key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
    @{ Jwt = @{ Key = $key } } | ConvertTo-Json | Set-Content appsettings.Local.json
}
if (Test-Path .local/api.pid)
{
    $savedProcessId = [int](Get-Content .local/api.pid)
    $existingProcess = Get-CimInstance Win32_Process -Filter "ProcessId=$savedProcessId"
    if ($existingProcess -and $existingProcess.CommandLine -like '*LudenWebAPI.dll*')
    {
        $health = Invoke-RestMethod 'http://127.0.0.1:5195/health' -TimeoutSec 3
        if ($health.status -ne 'ok') { throw 'Existing API process failed its health check.' }
        Write-Output 'API is already running at http://127.0.0.1:5195/api'
        return
    }
}
if (!$NoBuild)
{
    dotnet build LudenWebAPI.csproj -c Release -m:1 --nologo -v:q
    if ($LASTEXITCODE) { throw 'API build failed.' }
}
$env:LUDEN_LOCAL_DATA_DIRECTORY = Join-Path $PSScriptRoot '.local/database'
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:DOTNET_ENVIRONMENT = 'Production'
$process = Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @('bin/Release/net9.0/LudenWebAPI.dll', '--urls', 'http://127.0.0.1:5195') -WorkingDirectory $PSScriptRoot -WindowStyle Hidden -RedirectStandardOutput .local/api.stdout.log -RedirectStandardError .local/api.stderr.log -PassThru
$process.Id | Set-Content .local/api.pid
for ($q = 0; $q -lt 40; $q++)
{
    if ($process.HasExited) { throw 'API exited before becoming ready. See .local/api.stderr.log.' }
    try
    {
        $health = Invoke-RestMethod 'http://127.0.0.1:5195/health' -TimeoutSec 1
        if ($health.status -eq 'ok')
        {
            Write-Output 'API is ready at http://127.0.0.1:5195/api; local data persists in .local/database.'
            return
        }
    }
    catch { }
    Start-Sleep -Milliseconds 200
}
throw 'API did not become ready. See .local/api.stderr.log.'
