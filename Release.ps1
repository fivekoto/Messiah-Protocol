# Makes a release. Run it from the Messiah folder with the release key at hand:
#   powershell -ExecutionPolicy Bypass -File Release.ps1 -Version 2.1.0 -Key E:\messiah-release.key
#
# GitHub builds the release from the tagged source (.github\workflows\release.yml), so SignPath can sign the programs.
# The release key never leaves this computer: GitHub only gets manifest.sig. In order:
#   1. sets the version in the projects, commits it, tags v<version> and pushes: GitHub starts building;
#   2. waits for the draft release (SignPath asks you to approve signing the programs);
#   3. downloads the zip and manifest.json, checks that every file matches and signs manifest.json here;
#   4. uploads manifest.sig and the notes; GitHub checks it, builds the installer (SignPath asks again) and publishes;
#   5. keeps the installer only on the newest release and only the last 5 releases (tags stay).
# The notes come from dist\notes-<version>.md, or from the commit titles since the last release.
# -Resume goes on from step 2 when the script stopped after the tag was pushed (the draft release is still on GitHub).
# -Local builds, signs and checks everything on this computer and publishes nothing (unsigned programs), for a test.
param(
  [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
  [Parameter(Mandatory)][string]$Key,
  [switch]$Resume,
  [switch]$Local
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
. (Join-Path $PSScriptRoot 'tools\Dotnet.ps1')
$projects = 'core\Messiah.Core.csproj', 'app\Messiah.App.csproj', 'tools\Setup\Setup.csproj'

if (-not (Test-Path $Key)) { throw "The key file $Key is not there." }
if ((Get-Content core\UpdateKey.cs -Raw) -match 'Public = ""') { throw 'core\UpdateKey.cs has no key. Make one first: dotnet run --project tools\Release -- keygen <key file>' }
if (-not $Resume -and (git status --porcelain)) { throw 'There are uncommitted changes. Commit them first: a release is built from committed code.' }
if ((git branch --show-current) -ne 'main') { throw 'A release is made from the branch main. Switch to it first: git switch main' }
if ($Resume -and $Local) { throw 'Use -Resume or -Local, not both.' }
if ($Resume -and -not (git tag --list "v$Version")) { throw "There is no tag v$Version to go on with." }
if (-not $Resume -and (git tag --list "v$Version")) { throw "v$Version is already tagged. If the script stopped before the end, add -Resume." }
if (-not $Local -and -not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'gh (GitHub CLI) is needed. Or run with -Local for a test.' }

if (-not $Resume) { foreach ($project in $projects) {
  $text = Get-Content $project -Raw
  [IO.File]::WriteAllText((Resolve-Path $project), ($text -replace '<Version>[^<]*</Version>', "<Version>$Version</Version>"))
} }
$out = Join-Path $PSScriptRoot "dist\$Version"

if ($Local) {
  try {
    & (Join-Path $PSScriptRoot 'Build.ps1')
    & core\publish\Messiah.Core.exe ui-check app\publish\ui
    if ($LASTEXITCODE -ne 0) { throw 'The window check failed (see above).' }
    dotnet run --project tools\Release -c Release -- pack $Key $Version $out
    if ($LASTEXITCODE -ne 0) { throw 'Signing failed.' }
    & core\publish\Messiah.Core.exe verify $out
    if ($LASTEXITCODE -ne 0) { throw 'The release does not verify.' }
    & core\publish\Messiah.Core.exe make-setup $out tools\Setup\publish\Messiah-Setup.exe
    if ($LASTEXITCODE -ne 0) { throw 'The installer was not made.' }
    & core\publish\Messiah.Core.exe check-setup "$out\Messiah-Setup-$Version.exe"
    if ($LASTEXITCODE -ne 0) { throw 'The installer does not verify.' }
    Write-Host "Built, signed and checked here (programs not code-signed): $out" -ForegroundColor Green
  }
  finally { git checkout -- $projects }
  return
}

$repo = gh repo view --json nameWithOwner -q .nameWithOwner
$notes = Join-Path $PSScriptRoot "dist\notes-$Version.md"
if (-not (Test-Path $notes)) {
  $previous = try { git describe --tags --abbrev=0 2>$null } catch { $null }
  $range = if ($previous) { "$previous..HEAD" } else { 'HEAD' }
  $titles = git log $range --no-merges --format='- %s' | Where-Object { $_ -notmatch '^- Version \d' }
  New-Item -ItemType Directory -Force (Split-Path $notes) | Out-Null
  [IO.File]::WriteAllLines($notes, [string[]](@($titles) + '' + 'Every file is listed with its SHA-256 in `manifest.json`, signed in `manifest.sig`.'))
}

# 1. The version, as GitHub will build it.
if (-not $Resume) {
git commit -qam "Version $Version"
if ($LASTEXITCODE -ne 0) { throw 'Could not commit the version.' }
git tag "v$Version"
git push -q origin main "v$Version"
if ($LASTEXITCODE -ne 0) { throw "Could not push. The version is committed and tagged here: push it (git push origin main v$Version)." }
Write-Host "Pushed v$Version. GitHub is building it: https://github.com/$repo/actions" -ForegroundColor Green
}
elseif ((gh release view "v$Version" --repo $repo --json isDraft -q .isDraft) -ne 'true') { throw "v$Version is not a draft on GitHub: there is nothing to go on with." }

# 2. The draft release with the zip and manifest.json.
Write-Host 'Waiting for the build (10-20 minutes). If SignPath asks, approve signing Messiah.exe and Messiah.Core.exe.'
$ErrorActionPreference = 'Continue'
$deadline = (Get-Date).AddHours(3)
do {
  if (-not $Resume) { Start-Sleep -Seconds 30 }
  $Resume = $false
  # Both files, and wholly there: manifest.json is up seconds before the big zip.
  $assets = @((gh release view "v$Version" --repo $repo --json assets 2>$null | ConvertFrom-Json).assets | Where-Object state -eq 'uploaded' | ForEach-Object name)
  $ready = $assets -contains 'manifest.json' -and $assets -contains "Messiah-$Version.zip"
  $state = gh run list --repo $repo --workflow release.yml --branch "v$Version" --json conclusion -q '.[0].conclusion' 2>$null
  if ($state -in 'failure', 'cancelled') { throw "The build on GitHub failed: https://github.com/$repo/actions" }
} until ($ready -or (Get-Date) -gt $deadline)
$ErrorActionPreference = 'Stop'
if (-not $ready) { throw 'No draft release after three hours.' }

# 3. What GitHub built, checked file by file, and signed here.
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
gh release download "v$Version" --repo $repo --pattern manifest.json --pattern "Messiah-$Version.zip" --dir $out
if ($LASTEXITCODE -ne 0) { throw 'Could not download the draft release.' }
dotnet run --project tools\Release -c Release -- sign $Key $out $Version
if ($LASTEXITCODE -ne 0) { throw 'Not signed (see above). Nothing is published; the draft release stays on GitHub.' }

# 4. GitHub takes it from here.
gh release edit "v$Version" --repo $repo --notes-file $notes | Out-Null
gh release upload "v$Version" "$out\manifest.sig" --repo $repo --clobber
if ($LASTEXITCODE -ne 0) { throw 'manifest.sig was not uploaded.' }
Write-Host 'manifest.sig is on GitHub. Waiting for the installer; if SignPath asks, approve signing Messiah-Setup.exe.'
$run = gh run list --repo $repo --workflow release.yml --branch "v$Version" --json databaseId -q '.[0].databaseId'
gh run watch $run --repo $repo --exit-status --interval 30 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "The release did not finish on GitHub: https://github.com/$repo/actions/runs/$run" }

# 5. Only the newest release carries the installer (Messiah-Setup-<version>.exe, on https://github.com/<repo>/releases/latest),
# and only the last 5 releases are kept: the updater needs only the newest; the others are for going back. Tags stay.
# gh writes to the error stream when something is not there; that must not stop the script after the release is out.
$ErrorActionPreference = 'Continue'
$tags = @((gh release list --repo $repo --limit 200 --exclude-drafts --json tagName,createdAt | ConvertFrom-Json) | Sort-Object createdAt -Descending | ForEach-Object tagName)
foreach ($tag in $tags | Where-Object { $_ -ne "v$Version" }) {
  $assets = (gh release view $tag --repo $repo --json assets | ConvertFrom-Json).assets.name
  foreach ($asset in @($assets) | Where-Object { $_ -like 'Messiah-Setup*.exe' }) {
    gh release delete-asset $tag $asset --repo $repo --yes
    if ($LASTEXITCODE -eq 0) { Write-Host "Removed $asset from $tag." }
  }
}
foreach ($tag in $tags | Select-Object -Skip 5) {
  gh release delete $tag --repo $repo --yes
  if ($LASTEXITCODE -eq 0) { Write-Host "Removed the old release $tag (its tag stays)." }
}
Write-Host ''
Write-Host "Released: https://github.com/$repo/releases/tag/v$Version" -ForegroundColor Green
