# Wave 2 test: updates the Messiah service, then checks the new signals. Harmless, and undone at the end:
#   - copies of curl.exe and dotnet.exe in a test folder in Temp (one is named AnyDesk.exe, it only prints its version)
#   - one request to https://example.com
#   - a made-up neighbour 192.0.2.123 (a documentation address nobody uses) with your router's card, for a few seconds
$ErrorActionPreference = 'Stop'
$self = $MyInvocation.MyCommand.Path
$here = Split-Path -Parent $self
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
  Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$self`"")
  return
}
# Runs a program and waits; its own errors do not stop the test.
function Run($file, $arguments) { Start-Process -FilePath $file -ArgumentList $arguments -Wait -WindowStyle Hidden -ErrorAction SilentlyContinue }
function Step($text) { Write-Host ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $text) -ForegroundColor Cyan }

Step 'Updating the service'
& (Join-Path (Split-Path -Parent $here) 'Install-Service.ps1') -Quiet
$core = Join-Path $env:ProgramFiles 'Messiah\Core\Messiah.Core.exe'
Step 'Waiting for Messiah to look over the system for the first time (25 s)'
Start-Sleep -Seconds 25

$dir = Join-Path $env:TEMP 'MessiahWave2'
$neighbour = $null
try {
  New-Item -ItemType Directory -Force $dir | Out-Null
  $curl = Join-Path $dir 'curl-test.exe'
  Copy-Item "$env:SystemRoot\System32\curl.exe" $curl

  Step 'An unknown program goes online (a copy of curl, unsigned)'
  Run $curl '-s -o NUL https://example.com'

  Step 'A remote access program (a copy of curl named AnyDesk.exe, only shows its version)'
  Copy-Item $curl (Join-Path $dir 'AnyDesk.exe')
  Run (Join-Path $dir 'AnyDesk.exe') '--version'

  $dotnet = (Get-Command dotnet.exe -ErrorAction SilentlyContinue).Source
  if ($dotnet) {
    Step 'A replaced program: a signed one, then the same name unsigned'
    # dotnet refuses to run under another name, so it keeps its name in its own folder.
    New-Item -ItemType Directory -Force (Join-Path $dir 'tool') | Out-Null
    $tool = Join-Path $dir 'tool\dotnet.exe'
    Copy-Item $dotnet $tool
    Run $tool '--version'
    Start-Sleep -Seconds 3
    Copy-Item $curl $tool -Force
    Run $tool '--version'
  } else { Step 'No dotnet.exe, skipping the replaced program' }

  Step 'A false neighbour with the router''s card (ARP)'
  $route = Get-NetRoute -DestinationPrefix '0.0.0.0/0' | Sort-Object RouteMetric | Select-Object -First 1
  $router = Get-NetNeighbor -IPAddress $route.NextHop -InterfaceIndex $route.InterfaceIndex
  New-NetNeighbor -InterfaceIndex $route.InterfaceIndex -IPAddress '192.0.2.123' -LinkLayerAddress $router.LinkLayerAddress -State Permanent | Out-Null
  $neighbour = $route.InterfaceIndex

  Step 'Waiting for Messiah to look (25 s)'
  Start-Sleep -Seconds 25
}
finally {
  Step 'Putting everything back'
  if ($neighbour) { Remove-NetNeighbor -InterfaceIndex $neighbour -IPAddress '192.0.2.123' -Confirm:$false -ErrorAction SilentlyContinue }
  Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue
}

Step 'Signals from the test'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$out = Join-Path $here 'wave2-result.txt'
& $core signals 40 | Out-File $out -Encoding utf8
Get-Content $out -Encoding UTF8
Write-Host "`nWritten to $out"
Read-Host 'Enter closes the window'
