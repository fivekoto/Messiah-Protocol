# Wave 3 test: updates the Messiah service, then plays a scan against a small web server. Harmless, and undone at the end:
#   - a folder in Temp with one made-up .env (TEST_ONLY=1, no real key)
#   - Python's built-in web server on 127.0.0.1:8799 (this computer only), for about a minute
#   - a few requests to it for /.git-credentials, /.npmrc, /.ssh/id_rsa (not there), then /.env (there)
#   - "countLocal" set to true in config.json for the test, so a request from this computer counts as one from outside
# Expected: one yellow "someone from the internet is looking for passwords in your server (python.exe)" that grows into one red signal,
# and no "opened keys" or "is sending data out" signals for python.exe.
$ErrorActionPreference = 'Stop'
$self = $MyInvocation.MyCommand.Path
$here = Split-Path -Parent $self
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
  Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$self`"")
  return
}
function Step($text) { Write-Host ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $text) -ForegroundColor Cyan }
function Ask($path) {
  try { Invoke-WebRequest "http://127.0.0.1:8799/$path" -UseBasicParsing -TimeoutSec 5 | Out-Null } catch { }
}

# Python is often installed for one user only, and the administrator window may not have it on PATH.
$python = (Get-Command python -ErrorAction SilentlyContinue).Source
if (-not $python) {
  $python = Get-ChildItem 'C:\Users\*\AppData\Local\Programs\Python\Python3*\python.exe', 'C:\Program Files\Python3*\python.exe' -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $python) { throw 'This test needs Python (for its built-in web server).' }
Step "Python: $python"
$configPath = 'C:\ProgramData\Messiah\config.json'
$configBefore = Get-Content $configPath -Raw -Encoding UTF8
$dir = Join-Path $env:TEMP 'MessiahWave3'
$server = $null
try {
  Step 'For now: connections from this computer count as from outside (countLocal)'
  [IO.File]::WriteAllText($configPath, ($configBefore -replace '"countLocal":\s*false', '"countLocal": true'))

  Step 'Updating the service'
  & (Join-Path (Split-Path -Parent $here) 'Install-Service.ps1') -Quiet
  $core = Join-Path $env:ProgramFiles 'Messiah\Core\Messiah.Core.exe'
  Step 'Waiting for Messiah to start (20 s)'
  Start-Sleep -Seconds 20

  New-Item -ItemType Directory -Force $dir | Out-Null
  Set-Content (Join-Path $dir 'index.html') '<p>test</p>'
  Set-Content (Join-Path $dir '.env') 'TEST_ONLY=1'

  Step 'A web server on 127.0.0.1:8799'
  $server = Start-Process $python -ArgumentList @('-I', '-m', 'http.server', '8799', '--bind', '127.0.0.1', '--directory', "`"$dir`"") -WindowStyle Hidden -PassThru
  Start-Sleep -Seconds 3
  Ask 'index.html'

  Step 'A scan: looks for files that are not there'
  foreach ($p in '.git-credentials', '.npmrc', '.ssh/id_rsa', 'wp-config.php.bak') { Ask $p; Start-Sleep -Milliseconds 300 }
  Start-Sleep -Seconds 5
  Step 'A scan: looks for an .env that is there'
  Ask '.env'
  Step 'Waiting (15 s)'
  Start-Sleep -Seconds 15
}
finally {
  Step 'Putting everything back'
  if ($server) { Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue }
  Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue
  [IO.File]::WriteAllText($configPath, $configBefore)
}

Step 'Signals from the test'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$out = Join-Path $here 'wave3-result.txt'
& $core signals 15 | Out-File $out -Encoding utf8
Get-Content $out -Encoding UTF8
Write-Host "`nWritten to $out"
Read-Host 'Enter closes the window'
