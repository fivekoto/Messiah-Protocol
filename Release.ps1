# Makes a signed release in dist\<version>. Run it from the Messiah folder with the release key at hand:
#   powershell -ExecutionPolicy Bypass -File Release.ps1 -Version 2.1.0 -Key E:\messiah-release.key
# It sets the version in both projects, builds, packs and signs. Publishing on GitHub is the last step, by hand.
param(
  [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
  [Parameter(Mandatory)][string]$Key
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Test-Path $Key)) { throw "The key file $Key is not there." }
if ((Get-Content core\UpdateKey.cs -Raw) -match 'Public = ""') { throw 'core\UpdateKey.cs has no key. Make one first: dotnet run --project tools\Release -- keygen <key file>' }
if (git status --porcelain) { Write-Warning 'There are uncommitted changes. A release should be built from committed code.' }

foreach ($project in 'core\Messiah.Core.csproj', 'app\Messiah.App.csproj') {
  $text = Get-Content $project -Raw
  $text = $text -replace '<Version>[^<]*</Version>', "<Version>$Version</Version>"
  [IO.File]::WriteAllText((Resolve-Path $project), $text)
}
& (Join-Path $PSScriptRoot 'Build.ps1')
$out = Join-Path $PSScriptRoot "dist\$Version"
dotnet run --project tools\Release -c Release -- pack $Key $Version $out
if ($LASTEXITCODE -ne 0) { throw 'Signing failed.' }
& core\publish\Messiah.Core.exe verify $out
if ($LASTEXITCODE -ne 0) { throw 'The release does not verify.' }

Write-Host ''
Write-Host "Ready: $out" -ForegroundColor Green
Write-Host 'Next, by hand:'
Write-Host "  git commit -am `"Version $Version`"; git tag v$Version; git push origin main v$Version"
Write-Host "  gh release create v$Version `"$out\Messiah-$Version.zip`" `"$out\manifest.json`" `"$out\manifest.sig`" --title `"Messiah $Version`" --notes-file <notes.md>"
