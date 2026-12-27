# Publishes the current version as a GitHub release: Windows installer, SHA-256 file and release notes.
# Run after bumping version.txt (and the other version files) and pushing the commit.
#
#   powershell -File scripts/publish-release.ps1              # builds the installer with ISCC first
#   powershell -File scripts/publish-release.ps1 -SkipBuild   # uses an existing installer
#
# Needs: Inno Setup 6 (ISCC.exe) and `gh` signed in (gh auth login). The tag v<version> must already exist.
param([switch]$SkipBuild)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$ver = (Get-Content version.txt -Raw).Trim()
$exe = "installer\ShipRight-Setup-$ver-win-x64.exe"

if (-not $SkipBuild) {
  $iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
  ) | Where-Object { Test-Path $_ } | Select-Object -First 1
  if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) not found" }
  & $iscc shipright.iss
  if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }
}
if (-not (Test-Path $exe)) { throw "Missing $exe. Build the installer first (iscc.exe shipright.iss)." }

$sha = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
$shaFile = "installer\ShipRight-Setup-$ver-win-x64.exe.sha256"
"$sha  ShipRight-Setup-$ver-win-x64.exe" | Set-Content $shaFile -Encoding ASCII

# Signed update manifest for installed copies (latest.json + latest.json.sig).
node scripts/sign-release.mjs
if ($LASTEXITCODE -ne 0) { throw "Signing the update manifest failed" }
$latest = "installer\latest.json"
$latestSig = "installer\latest.json.sig"
foreach ($f in @($latest, $latestSig)) { if (-not (Test-Path $f)) { throw "Missing $f after signing" } }

# Release notes = this version's section of docs/CHANGELOG.md.
$log = Get-Content docs\CHANGELOG.md -Raw
if ($log -match "(?ms)^## $([regex]::Escape($ver))[^\r\n]*\r?\n(.*?)(?=^## |\z)") { $notes = $Matches[1].Trim() } else { $notes = "ShipRight $ver" }
$notesFile = Join-Path ([System.IO.Path]::GetTempPath()) "shipright-release-notes-$ver.md"
Set-Content $notesFile ($notes + "`n`n**Installer:** ShipRight-Setup-$ver-win-x64.exe`n`n**SHA-256:** ``$sha```n") -Encoding UTF8

git rev-parse "v$ver" 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Tag v$ver does not exist. Create and push it first: git tag -a v$ver -m 'ShipRight $ver'; git push origin v$ver" }

gh release create "v$ver" $exe $shaFile $latest $latestSig --title "ShipRight $ver" --notes-file $notesFile --verify-tag
if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
Write-Host "Published v${ver}: $exe (sha256 $sha)."
