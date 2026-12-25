# Which dotnet to use: the installed one if it has the .NET 10 SDK, else the one unpacked in \dotnet10 on this drive.
if (-not ((Get-Command dotnet -ErrorAction SilentlyContinue) -and ((dotnet --list-sdks) -match "^10\."))) {
  $sdk = Join-Path (Split-Path $PSScriptRoot -Qualifier) "\dotnet10"
  if (-not (Test-Path (Join-Path $sdk "dotnet.exe"))) { throw "The .NET 10 SDK is needed: https://dotnet.microsoft.com/download/dotnet/10.0 (install it, or unpack its zip into $sdk)." }
  $env:DOTNET_ROOT = $sdk
  $env:PATH = "$sdk;$env:PATH"
}
# No usage reports to Microsoft and no developer certificate on the first run.
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
