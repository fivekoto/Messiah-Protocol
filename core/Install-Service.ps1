# Installs Messiah: the guard as the Windows service "Messiah" (starts with Windows, restarts itself if stopped)
# and the window with its icon by the clock (starts at sign-in for everyone, without administrator rights).
#   powershell -ExecutionPolicy Bypass -File Install-Service.ps1            install or update
#   powershell -ExecutionPolicy Bypass -File Install-Service.ps1 -Remove    stop and remove the service (data stays)
param([switch]$Remove, [switch]$Quiet)
$ErrorActionPreference = 'Stop'
$self = $MyInvocation.MyCommand.Path
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
  $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$self`"")
  if ($Remove) { $argList += '-Remove' }
  Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
  return
}

$name = 'Messiah'
# Program Files: only administrators can replace the file that runs as SYSTEM.
$target = Join-Path $env:ProgramFiles 'Messiah\Core'
$exe = Join-Path $target 'Messiah.Core.exe'
$windowDir = Join-Path $env:ProgramFiles 'Messiah'
$window = Join-Path $windowDir 'Messiah.exe'
$runKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run'
$shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Messiah.lnk'
$repo = Split-Path -Parent (Split-Path -Parent $self)

function Stop-Window {
  Get-Process Messiah -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $window } | Stop-Process -Force -ErrorAction SilentlyContinue
}

function Stop-Messiah {
  if (Get-Service $name -ErrorAction SilentlyContinue) {
    sc.exe failure $name reset= 0 actions= '""' | Out-Null   # no self-restart while we stop it on purpose
    Stop-Service $name -Force -ErrorAction SilentlyContinue
    (Get-Service $name).WaitForStatus('Stopped', '00:00:20')
  }
}

if ($Remove) {
  Stop-Messiah
  Stop-Window
  sc.exe delete $name | Out-Null
  Remove-ItemProperty $runKey -Name 'Messiah' -ErrorAction SilentlyContinue
  Remove-Item $shortcut -ErrorAction SilentlyContinue
  Remove-Item -Recurse -Force $windowDir -ErrorAction SilentlyContinue
  Write-Host 'Messiah is removed. Its data stays in C:\ProgramData\Messiah.'
  Read-Host 'Enter closes the window'
  return
}

$source = Join-Path (Split-Path -Parent $self) 'publish\Messiah.Core.exe'
$windowSource = Join-Path $repo 'app\publish'
foreach ($need in $source, (Join-Path $windowSource 'Messiah.exe')) {
  if (-not (Test-Path $need)) { throw "$need is missing. First run Build.ps1 in the main folder." }
}

Stop-Messiah
Stop-Window
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item $source $exe -Force
Copy-Item (Join-Path $PSScriptRoot 'oui.txt') $target -Force
# The window: Messiah.exe and its screens (ui). Only administrators can change Program Files, which is
# why the guard answers only the window installed here.
Copy-Item (Join-Path $windowSource 'Messiah.exe') $window -Force
Remove-Item -Recurse -Force (Join-Path $windowDir 'ui') -ErrorAction SilentlyContinue
Copy-Item -Recurse (Join-Path $windowSource 'ui') (Join-Path $windowDir 'ui')
Set-ItemProperty $runKey -Name 'Messiah' -Value "`"$window`" --tray"
# A Start menu entry for everyone on this computer.
$link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
$link.TargetPath = $window
$link.WorkingDirectory = $windowDir
$link.Description = 'Messiah'
$link.Save()

if (-not (Get-Service $name -ErrorAction SilentlyContinue)) {
  New-Service -Name $name -BinaryPathName "`"$exe`"" -DisplayName 'Messiah' -StartupType Automatic `
    -Description 'Messiah: watches what programs do with this computer''s files, secrets and network.' | Out-Null
}
# Restart after 5 s, 5 s, 30 s if it stops without saying so.
sc.exe failure $name reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
sc.exe failureflag $name 1 | Out-Null
Start-Service $name
# Open the window as you (not as administrator): explorer starts it with your normal rights.
Start-Process explorer.exe -ArgumentList "`"$window`""
Write-Host "The Messiah service is running. Program: $exe"
Write-Host 'Signals:  & "C:\Program Files\Messiah\Core\Messiah.Core.exe" signals'
if (-not $Quiet) { Read-Host 'Enter closes the window' }
