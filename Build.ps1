# Builds Messiah: the guard (core\publish) and the window (app\publish). Then install with core\Install-Service.ps1.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tools\Dotnet.ps1')
foreach ($project in 'core\Messiah.Core.csproj', 'app\Messiah.App.csproj', 'tools\Setup\Setup.csproj') {
  dotnet publish (Join-Path $PSScriptRoot $project) -c Release --nologo -v q
  if ($LASTEXITCODE -ne 0) { throw "Неуспешно: $project" }
}
Write-Host 'Готово. Инсталиране: powershell -ExecutionPolicy Bypass -File core\Install-Service.ps1'
