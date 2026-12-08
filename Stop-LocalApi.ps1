$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if (!(Test-Path .local/api.pid)) { return }
$savedProcessId = [int](Get-Content .local/api.pid)
$existingProcess = Get-CimInstance Win32_Process -Filter "ProcessId=$savedProcessId"
if ($existingProcess -and $existingProcess.CommandLine -like '*LudenWebAPI.dll*')
{
    Stop-Process -Id $savedProcessId
}
Remove-Item -LiteralPath .local/api.pid
