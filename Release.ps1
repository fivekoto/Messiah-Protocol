# Makes a signed release and publishes it. Run it from the Messiah folder with the release key at hand:
#   powershell -ExecutionPolicy Bypass -File Release.ps1 -Version 2.1.0 -Key E:\messiah-release.key
# It sets the version in both projects, builds, packs, signs and checks the signature, then commits the
# version, tags it, pushes and creates the GitHub release with the three files (needs gh, signed in).
# The notes come from dist\notes-<version>.md, or from the commit titles since the last release.
# Before signing, every page of the window is opened against the built guard (Messiah.Core.exe ui-check):
# an error stops the release.
# -NoPublish stops after the check, for a release made by hand.
param(
  [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
  [Parameter(Mandatory)][string]$Key,
  [switch]$NoPublish
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Test-Path $Key)) { throw "The key file $Key is not there." }
if ((Get-Content core\UpdateKey.cs -Raw) -match 'Public = ""') { throw 'core\UpdateKey.cs has no key. Make one first: dotnet run --project tools\Release -- keygen <key file>' }
if (git status --porcelain) { throw 'There are uncommitted changes. Commit them first: a release is built from committed code.' }
if (git tag --list "v$Version") { throw "v$Version is already released." }
if (-not $NoPublish -and -not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'gh (GitHub CLI) is needed to publish. Or run with -NoPublish.' }

foreach ($project in 'core\Messiah.Core.csproj', 'app\Messiah.App.csproj') {
  $text = Get-Content $project -Raw
  $text = $text -replace '<Version>[^<]*</Version>', "<Version>$Version</Version>"
  [IO.File]::WriteAllText((Resolve-Path $project), $text)
}
& (Join-Path $PSScriptRoot 'Build.ps1')
# Before the key is asked for: the built guard answers every page of the built window, in a hidden browser.
$ui = if (Test-Path app\publish\ui\index.html) { 'app\publish\ui' } else { 'app\ui' }
& core\publish\Messiah.Core.exe ui-check $ui
if ($LASTEXITCODE -ne 0) {
  git checkout -- core\Messiah.Core.csproj app\Messiah.App.csproj
  throw 'The window check failed (see above). Nothing was signed or published.'
}
$out = Join-Path $PSScriptRoot "dist\$Version"
dotnet run --project tools\Release -c Release -- pack $Key $Version $out
if ($LASTEXITCODE -ne 0) { throw 'Signing failed.' }
& core\publish\Messiah.Core.exe verify $out
if ($LASTEXITCODE -ne 0) { throw 'The release does not verify.' }

Write-Host ''
Write-Host "Signed and checked: $out" -ForegroundColor Green
if ($NoPublish) {
  Write-Host 'Next, by hand:'
  Write-Host "  git commit -am `"Version $Version`"; git tag v$Version; git push origin main v$Version"
  Write-Host "  gh release create v$Version `"$out\Messiah-$Version.zip`" `"$out\manifest.json`" `"$out\manifest.sig`" --title `"Messiah $Version`" --notes-file <notes.md>"
  return
}

$notes = Join-Path $PSScriptRoot "dist\notes-$Version.md"
if (-not (Test-Path $notes)) {
  $previous = try { git describe --tags --abbrev=0 2>$null } catch { $null }
  $range = if ($previous) { "$previous..HEAD" } else { 'HEAD' }
  $titles = git log $range --no-merges --format='- %s' | Where-Object { $_ -notmatch '^- Version \d' }
  [IO.File]::WriteAllLines($notes, [string[]](@($titles) + '' + 'Every file is listed with its SHA-256 in `manifest.json`, signed in `manifest.sig`.'))
}
git commit -qam "Version $Version"
if ($LASTEXITCODE -ne 0) { throw 'Could not commit the version.' }
git tag "v$Version"
git push -q origin main "v$Version"
if ($LASTEXITCODE -ne 0) { throw 'Could not push. The version is committed and tagged here: push it, then create the release by hand.' }
$repo = gh repo view --json nameWithOwner -q .nameWithOwner
gh release create "v$Version" "$out\Messiah-$Version.zip" "$out\manifest.json" "$out\manifest.sig" --repo $repo --title "Messiah $Version" --notes-file $notes
if ($LASTEXITCODE -ne 0) { throw 'The release was not created. The tag is pushed: create it by hand with gh release create.' }
Write-Host ''
Write-Host "Released: https://github.com/$repo/releases/tag/v$Version" -ForegroundColor Green
