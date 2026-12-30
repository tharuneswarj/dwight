# WP-5 (Phase 7.0): assemble the Dwight Yak distribution folder and DRY-RUN `yak build` locally.
# This does NOT publish - `yak push` to the Rhino package server is a launch action (Phase 10), by hand.
#
#   Usage:  powershell -File packaging/build-yak.ps1 [-Rhino 8|7|9] [-DryRun] [-NoDeploy]
#
# -Rhino 7 (the Rhino 7 port, phase 2, 12 December) builds the net48 leg instead, runs Rhino 7's own Yak.exe and deploys to
#   packages\7.0. Rhino 7's Yak cannot inspect a .gha when its Grasshopper.dll is not where it expects it ("Inspection failed
#   (couldn't load Grasshopper.dll)", McNeel forum 143299) and then names the package -any-win, which would offer it to every
#   Rhino. So the Rhino 7 package is renamed to the tag Dwight supports, rh7_38-win (Rhino 7.38's Eto has the WebView2 handler);
#   McNeel's distributions note says a package file may be renamed by hand to set its tag.
#
# It builds the Release .gha, copies it plus the required loose dependency DLLs, the manifest and its icon into
# artifacts/yak/, stamps the manifest version from Dwight.csproj, and runs `yak build` from the Rhino 8
# that is installed. With -DryRun it prints every path and command it would use and runs none of them
# (no build, no copy, no Yak), so it can be checked while Rhino is open.
#
# LAST STEP, THE DEPLOY: unless -NoDeploy is given, the assembled .gha and DLLs are also copied into Rhino 8's own
#   package folder, %APPDATA%\McNeel\Rhinoceros\packages\8.0\Dwight\<version>-dev\, with its manifest.yml and the package's
#   manifest.txt naming that version, and each copy is printed. (Not Grasshopper's Libraries folder: Rhino 7 reads it
#   too, so a Rhino 8 build there loads in the wrong Rhino - the Rhino 7 spike, 12 December.) The csproj's own post-build copy is gated off when
# the CI environment variable is 'true' (the gate runs every dotnet command with CI=true), so under CI=true the build
# packaged the .gha and left the Libraries folder stale; this step does not read CI. A CI runner has no Grasshopper and
# must not write to a user profile, so it passes -NoDeploy. A locked .gha (Rhino open) is an error here, not a skip.
#
# TWO TRAPS THIS SCRIPT IS BUILT AROUND (both found the hard way while building the first package):
#   1. Rhino is not always under C:\Program Files. It is found from the registry
#      (HKLM:\SOFTWARE\McNeel\Rhinoceros\8.0\Install\Path), then C:\Program Files\Rhino 8, then RHINO8_DIR.
#   2. THE 2>&1 TRAP. Under Windows PowerShell 5.1, a runner that redirects stderr with 2>&1 turns every line a
#      native command writes to stderr into an ErrorRecord, and with $ErrorActionPreference = 'Stop' the first
#      one ends the script - after a build that had succeeded. So a native command's stderr is never treated
#      as failure here. Only $LASTEXITCODE of `dotnet build` and of Yak.exe is.

# -Rhino 9 (v1.1, 19 December) runs the same net8.0-windows build through Rhino 9's own Yak.exe and deploys to packages\9.0. MEASURED
#   in the v1.1 release gate (v1.1-release-gate-2026-12-19.md, C5): Rhino 9's Yak tags it rh8_24-win, the same file name as the
#   Rhino 8 package, and Rhino 9's Package Manager lists rh8_24 packages. So the rh8_24 package installs in both, but food4Rhino then lists
#   only Rhino 8 (22 December: Dwight 1.1.1 showed 7 and 8; Terra, which has an rh9_0 package, showed 9).
#   -Rhino 9 is for measuring that tag and deploying to Rhino 9, never for a push.
#
# THREE PACKAGES PER RELEASE (Tharun, 22 December): rh7_38 from -Rhino 7, rh8_24 from -Rhino 8, and rh9_0, which -Rhino 8 also writes to
#   artifacts\yak9 as a byte-for-byte copy of the rh8_24 file with the tag changed, McNeel's way to mark a package for another Rhino.
#   Push all three.
#
# THE PLATFORM LINE: the manifest's last sentence names Rhino 8.24+. The Rhino 7 and Rhino 9 packages say their own Rhino instead
#   (the "Manifest wording for Rhino 7" tracker row); the rest of the text is the same in all three. The rh8 package's "Rhino 8.24+."
#   covers Rhino 9 too.

param([ValidateSet(7, 8, 9)][int]$Rhino = 8, [switch]$DryRun, [switch]$NoDeploy)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $root 'Dwight\Dwight.csproj'
$dist = Join-Path $root $(if ($Rhino -eq 8) { 'artifacts\yak' } else { "artifacts\yak$Rhino" })
$rhinoKey = "$Rhino.0"
$rhinoDirVar = "RHINO$($Rhino)_DIR"

# Run a native command so its stderr cannot stop the script. Cmdlets elsewhere keep the preference above.
function Invoke-Native {
  param([string]$File, [string[]]$Arguments)
  $saved = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try { & $File @Arguments | ForEach-Object { Write-Host "$_" } }
  finally { $ErrorActionPreference = $saved }
  return $LASTEXITCODE
}

# Rhino's folder, in the order of trust: the registry, the default install, then RHINO8_DIR.
# Each candidate may be the install root or its System folder (the registry value is the System folder).
function Find-Yak {
  $candidates = @()
  $regPath = "HKLM:\SOFTWARE\McNeel\Rhinoceros\$rhinoKey\Install"
  try {
    $reg = (Get-ItemProperty $regPath -ErrorAction Stop).Path
    if ($reg) { $candidates += [pscustomobject]@{ Source = "registry $regPath\Path"; Dir = $reg } }
  } catch { }
  $candidates += [pscustomobject]@{ Source = "default C:\Program Files\Rhino $Rhino"; Dir = "C:\Program Files\Rhino $Rhino" }
  $envDir = [Environment]::GetEnvironmentVariable($rhinoDirVar)
  if ($envDir) { $candidates += [pscustomobject]@{ Source = $rhinoDirVar; Dir = $envDir } }

  foreach ($c in $candidates) {
    foreach ($rel in @('Yak.exe', 'System\Yak.exe')) {
      $p = Join-Path $c.Dir $rel
      if (Test-Path -LiteralPath $p) { return [pscustomobject]@{ Exe = $p; Source = $c.Source } }
    }
  }
  $envText = if ($envDir) { $envDir } else { 'not set' }
  throw "Could not find System\Yak.exe: looked in the registry ($regPath\Path), in C:\Program Files\Rhino $Rhino, and in $rhinoDirVar ($envText)."
}

# 1. version from the csproj (the single source of truth).
[xml]$proj = Get-Content $csproj
$version = ($proj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw "Could not read <Version> from $csproj" }
Write-Host "Dwight version $version"

# 2. find Yak before building anything, so a missing Rhino costs seconds and not a Release build.
$found = Find-Yak
Write-Host "Yak: $($found.Exe)   (found by $($found.Source))"

$framework = if ($Rhino -eq 7) { 'net48' } else { 'net8.0-windows' }
$binDir = Join-Path $root "Dwight\bin\Release\$framework"
$packageDir = Join-Path $env:APPDATA "McNeel\Rhinoceros\packages\$rhinoKey\Dwight"
$yakTag = if ($Rhino -eq 7) { 'rh7_38-win' } else { $null }   # null: Rhino 8's Yak inspects the .gha and tags it rh8_24-win itself
# The dev version sorts above the release it builds on (1.0.2 -> 1.0.3-dev): the Package Manager read 1.0.2-dev as older
# than an installed 1.0.2 and swapped the release back in at startup (12 December).
$v = [version]$version
$devVersion = "$($v.Major).$($v.Minor).$($v.Build + 1)-dev"
$deployDir = Join-Path $packageDir $devVersion

if ($DryRun) {
  Write-Host '-DryRun: nothing below is run.'
  Write-Host "  would run:      dotnet build `"$csproj`" -c Release -f $framework"
  Write-Host "  would clean:    $dist"
  Write-Host "  would copy:     $binDir\*.gha and $binDir\*.dll  ->  $dist"
  Write-Host "  would stamp:    version: $version  into  $(Join-Path $PSScriptRoot 'manifest.yml')  ->  $(Join-Path $dist 'manifest.yml')"
  Write-Host "  would copy:     $(Join-Path $PSScriptRoot 'icon.png')  ->  $(Join-Path $dist 'icon.png')"
  Write-Host "  would run:      `"$($found.Exe)`" build --platform win   (in $dist)"
  if ($Rhino -eq 8) { Write-Host "  would copy:     the built .yak  ->  $(Join-Path $root 'artifacts\yak9'), with the tag rh9_0-win" }
  if ($yakTag) { Write-Host "  would rename:   the built .yak to the tag $yakTag" }
  if ($NoDeploy) { Write-Host '  would NOT deploy: -NoDeploy.' } else { Write-Host "  would deploy:   $dist\*.gha and $dist\*.dll  ->  $deployDir" }
  Write-Host '  would NOT push: `yak push` is a launch step, by hand.'
  return
}

# 3. clean Release build. Only the exit code counts.
$code = Invoke-Native 'dotnet' @('build', $csproj, '-c', 'Release', '-f', $framework)
if ($code -ne 0) { throw "Release build failed (dotnet build exit code $code)" }

# 4. assemble the distribution folder: the .gha + the loose runtime DLLs it deploys alongside.
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Path $dist | Out-Null
Copy-Item (Join-Path $binDir '*.gha') $dist
Copy-Item (Join-Path $binDir '*.dll') $dist   # GhJSON + System.Text.Json etc. (Costura embeds the rest)

# 5. the manifest, with the version stamped from the csproj, and the icon its `icon:` line names, beside it.
$manifest = Get-Content (Join-Path $PSScriptRoot 'manifest.yml') -Raw
$manifest = $manifest -replace '(?m)^version:.*$', "version: $version"
$platformLine = @{ 7 = 'Windows, Rhino 7.38+.'; 8 = 'Windows, Rhino 8.24+ and Rhino 9.'; 9 = 'Windows, Rhino 9.' }[$Rhino]
if ($manifest -notmatch 'Windows, Rhino 8\.24\+\.') { throw "manifest.yml no longer holds 'Windows, Rhino 8.24+.'; update the platform line in build-yak.ps1" }
$manifest = $manifest -replace 'Windows, Rhino 8\.24\+\.', $platformLine
Set-Content -Path (Join-Path $dist 'manifest.yml') -Value $manifest -Encoding utf8
Copy-Item (Join-Path $PSScriptRoot 'icon.png') $dist

Write-Host "Assembled Yak distribution folder: $dist"
Get-ChildItem $dist | ForEach-Object { Write-Host "  $($_.Name)" }

# 6. `yak build --platform win`: the distribution tag is rh8_24-win, not -any. Dwight is Windows only (WebView2, WinForms);
# 1.0.0 and 1.0.1 were built as -any, so the package server and food4Rhino listed them for Rhino 8 Mac too (7 November).
# Only the exit code counts.
Write-Host "Running: `"$($found.Exe)`" build --platform win   (in $dist)"
Push-Location $dist
try { $code = Invoke-Native $found.Exe @('build', '--platform', 'win') } finally { Pop-Location }
if ($code -ne 0) { throw "yak build failed (Yak.exe exit code $code)" }
$built = @(Get-ChildItem $dist -Filter '*.yak')
if ($built.Count -ne 1) { throw "expected one .yak in $dist, found $($built.Count)" }
if ($yakTag) {
  $tagged = $built[0].Name -replace '-[^-]+-[^-]+\.yak$', "-$yakTag.yak"
  if ($tagged -ne $built[0].Name) { Rename-Item -LiteralPath $built[0].FullName -NewName $tagged; Write-Host "Renamed $($built[0].Name) -> $tagged" }
  $built = @(Get-ChildItem $dist -Filter '*.yak')
}
if ($built[0].Name -match '-any\.yak$|-any-') { throw "the package is tagged for any Rhino or platform ($($built[0].Name)); Dwight is Windows only and per Rhino" }
Write-Host "Package: $($built[0].Name)"
if ($Rhino -eq 8) {
  $dist9 = Join-Path $root 'artifacts\yak9'
  if (Test-Path $dist9) { Remove-Item $dist9 -Recurse -Force }
  New-Item -ItemType Directory -Path $dist9 | Out-Null
  $name9 = $built[0].Name -replace '-[^-]+-[^-]+\.yak$', '-rh9_0-win.yak'
  Copy-Item -LiteralPath $built[0].FullName -Destination (Join-Path $dist9 $name9)
  Write-Host "Package: $name9 (the same file, for Rhino 9) in $dist9"
}
Write-Host "yak build complete - the .yak package is in $dist. NOT pushed (publish is a launch step)."

# 7. the deploy: put the built .gha and its loose DLLs where Grasshopper loads them from, and say what was copied.
if ($NoDeploy) {
  Write-Host "-NoDeploy: the Rhino $Rhino package folder was not touched."
} else {
  if (-not (Test-Path -LiteralPath $deployDir)) { New-Item -ItemType Directory -Path $deployDir | Out-Null }
  foreach ($f in Get-ChildItem $dist -File | Where-Object { $_.Extension -in '.gha', '.dll' }) {
    $target = Join-Path $deployDir $f.Name
    Copy-Item -LiteralPath $f.FullName -Destination $target -Force -ErrorAction Stop
    $h = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.Substring(0, 16)
    Write-Host ("Deployed {0}  ({1} bytes, sha256 {2})  ->  {3}" -f $f.Name, $f.Length, $h, $deployDir)
  }
  $devManifest = $manifest -replace '(?m)^version:.*$', "version: $devVersion"
  Set-Content -Path (Join-Path $deployDir 'manifest.yml') -Value $devManifest -Encoding utf8
  Set-Content -Path (Join-Path $packageDir 'manifest.txt') -Value $devVersion -NoNewline -Encoding ascii
  Write-Host "Active version for Rhino $($Rhino): $devVersion  ($packageDir\manifest.txt)"
  $old = Join-Path $env:APPDATA 'Grasshopper\Libraries\Dwight\Dwight.gha'
  if (Test-Path -LiteralPath $old) { Write-Warning "A Dwight.gha is still in $(Split-Path $old). Rhino 7 and Rhino 8 both load that folder, so Dwight would load twice. Move that folder out." }
}
