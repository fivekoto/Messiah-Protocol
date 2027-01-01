# Runs the built checks without administrator rights, also from a terminal that has them (GitHub's computers always do).
# Several checks prove that an ordinary program is kept out, which an administrator never is.
param([int]$Minutes = 8)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows\Messiah.Tests.exe'
if (-not (Test-Path $exe)) { throw 'Build the checks first: dotnet build tools\Tests' }
$folder = Join-Path ([IO.Path]::GetTempPath()) ('messiah-run-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $folder | Out-Null
$out = Join-Path $folder 'out.txt'; $code = Join-Path $folder 'code.txt'; $run = Join-Path $folder 'run.cmd'
$root = if ($env:DOTNET_ROOT) { $env:DOTNET_ROOT } else { Split-Path (Get-Command dotnet).Source }
[IO.File]::WriteAllLines($run, [string[]]@(
  '@echo off', "set `"DOTNET_ROOT=$root`"", "`"$exe`" > `"$out`" 2>&1", "echo %errorlevel%> `"$code.part`"", "move /y `"$code.part`" `"$code`" > nul"))
try {
  runas.exe /trustlevel:0x20000 "cmd.exe /c $run" | Out-Null
  if ($LASTEXITCODE -ne 0) { throw 'Windows did not start the checks with ordinary rights.' }
  $until = (Get-Date).AddMinutes($Minutes)
  while (-not (Test-Path $code) -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 500 }
  [Console]::OutputEncoding = [Text.Encoding]::UTF8
  if (Test-Path $out) { [IO.File]::ReadAllText($out, [Text.Encoding]::UTF8) | Write-Output }
  if (-not (Test-Path $code)) { throw "The checks did not finish in $Minutes minutes." }
  exit [int]([IO.File]::ReadAllText($code).Trim())
}
finally { Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue }
