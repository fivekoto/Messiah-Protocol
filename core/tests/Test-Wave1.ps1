# Wave 1 test: with the Messiah service running, does each signal fire?
# Everything here is harmless and undone at the end:
#   - a guard folder Documents\MessiahGuardTest (made, then removed)
#   - fake_thief.py (dummy files only, sends to this computer)
#   - powershell -EncodedCommand that only prints a word
#   - a Run entry, a scheduled task, a hosts line, a proxy setting: added, then put back exactly as they were
# Your internet goes through a fake proxy for about 20 seconds during the test.
param([string]$Python = '')
$ErrorActionPreference = 'Stop'
$self = $MyInvocation.MyCommand.Path
$here = Split-Path -Parent $self

if (-not $Python) {
  $found = Get-Command python.exe, py.exe -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($found) { $Python = $found.Source }
}
if (-not $Python) {
  $found = Get-ChildItem 'C:\Users\*\AppData\Local\Programs\Python\Python3*\python.exe', 'C:\Users\*\AppData\Local\Python\pythoncore-*\python.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($found) { $Python = $found.FullName }
}
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
  Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$self`"", '-Python', "`"$Python`"")
  return
}
if (-not (Get-Service Messiah -ErrorAction SilentlyContinue) -or (Get-Service Messiah).Status -ne 'Running') {
  Write-Host 'Услугата Messiah не работи. Първо пусни core\Install-Service.ps1.'
  Read-Host 'Enter затваря прозореца'; return
}

$core = Join-Path $env:ProgramFiles 'Messiah\Core\Messiah.Core.exe'
$configPath = 'C:\ProgramData\Messiah\config.json'
$configBefore = Get-Content $configPath -Raw -Encoding UTF8
$hostsPath = "$env:SystemRoot\System32\drivers\etc\hosts"
$hostsBefore = [IO.File]::ReadAllBytes($hostsPath)
$inet = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$proxyBefore = Get-ItemProperty $inet -Name ProxyEnable, ProxyServer -ErrorAction SilentlyContinue
$guardDir = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'MessiahGuardTest'
$started = Get-Date

function Step($text) { Write-Host ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $text) -ForegroundColor Cyan }

try {
  Step 'Защитена папка за теста и броене на изпращане към този компютър'
  New-Item -ItemType Directory -Force $guardDir | Out-Null
  Set-Content (Join-Path $guardDir 'secret-plan.txt') 'dummy' -Encoding UTF8
  $cfg = $configBefore | ConvertFrom-Json
  $cfg.countLocal = $true
  $cfg.guards = @(@{ path = $guardDir; kill = $true; canary = $true })
  ($cfg | ConvertTo-Json -Depth 5) | Set-Content $configPath -Encoding UTF8
  Start-Sleep -Seconds 15

  Step 'Крадецът (изкуствени файлове)'
  & $Python -I (Join-Path $here 'fake_thief.py') --make
  Start-Sleep -Seconds 2
  & $Python -I (Join-Path $here 'fake_thief.py')

  Step 'Python чете файл в защитената папка (трябва да бъде спрян)'
  & $Python -I -c "import time; open(r'$guardDir\secret-plan.txt').read(); time.sleep(5); print('НЕ Е СПРЯН')"

  Step 'Python чете стръвта'
  & $Python -I -c "import os,time; open(os.path.join(r'$guardDir', '_archive_2019_old.txt'),'rb').read(); time.sleep(5); print('НЕ Е СПРЯН')"

  Step 'PowerShell с кодирана команда (само пише дума)'
  $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes("Write-Output 'messiah-test'"))
  powershell.exe -NoProfile -EncodedCommand $enc | Out-Null

  Step 'Запис за старт с Windows от временна папка'
  Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'MessiahTest' -Value "$env:TEMP\messiah-test.exe"

  Step 'Планирана задача, която пуска PowerShell'
  schtasks.exe /create /tn 'MessiahTest' /tr 'powershell.exe -NoProfile -Command exit' /sc once /st 23:59 /f | Out-Null

  Step 'Ред в hosts'
  Add-Content $hostsPath "`r`n127.0.0.1 messiah-test.invalid" -Encoding ASCII

  Step 'Прокси (интернетът спира за около 20 s)'
  Set-ItemProperty $inet -Name ProxyServer -Value '127.0.0.1:8888'
  Set-ItemProperty $inet -Name ProxyEnable -Value 1

  Step 'Изчакване Messiah да погледне (25 s)'
  Start-Sleep -Seconds 25
}
finally {
  Step 'Връщане на всичко'
  if ($proxyBefore) {
    Set-ItemProperty $inet -Name ProxyEnable -Value $proxyBefore.ProxyEnable
    if ($null -ne $proxyBefore.ProxyServer) { Set-ItemProperty $inet -Name ProxyServer -Value $proxyBefore.ProxyServer }
    else { Remove-ItemProperty $inet -Name ProxyServer -ErrorAction SilentlyContinue }
  } else {
    Set-ItemProperty $inet -Name ProxyEnable -Value 0
    Remove-ItemProperty $inet -Name ProxyServer -ErrorAction SilentlyContinue
  }
  [IO.File]::WriteAllBytes($hostsPath, $hostsBefore)
  schtasks.exe /delete /tn 'MessiahTest' /f 2>$null | Out-Null
  Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'MessiahTest' -ErrorAction SilentlyContinue
  Set-Content $configPath $configBefore -Encoding UTF8 -NoNewline
  # Messiah must drop the guard first, or this script is stopped as the one entering the folder.
  Step 'Изчакване Messiah да махне защитената папка (15 s)'
  Start-Sleep -Seconds 15
  Remove-Item -Recurse -Force $guardDir -ErrorAction SilentlyContinue
}

Step 'Сигнали от теста'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$out = Join-Path $here 'wave1-result.txt'
& $core signals 60 | Out-File $out -Encoding utf8
"`n===== Истории =====`n" | Out-File $out -Append -Encoding utf8
& $core stories 8 | Out-File $out -Append -Encoding utf8
Get-Content $out -Encoding UTF8
Write-Host "`nЗаписано в $out"
Read-Host 'Enter затваря прозореца'
