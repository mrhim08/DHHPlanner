<#
.SYNOPSIS
  Checks that the DHHPlanner changes survive a merge from Titan (titan/development). Read-only: it changes
  nothing and fetches nothing. Prints PASS or FAIL for each check and exits 1 if any check failed.

.PARAMETER Viewer
  Optional path of the viewer fork clone. Adds check 5: the pinned SHA is an ancestor of the fork's HEAD,
  and the fork's dist, if it exists, passes scripts/check-dist.mjs.
#>
[CmdletBinding()]
param(
    [string]$Viewer
)

$ErrorActionPreference = 'Stop'

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$TitanRef = 'titan/development'
$MaxLogViewerWindowChange = 8
$script:Failed = 0

function Write-Result {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) { $tag = 'PASS' } else { $tag = 'FAIL'; $script:Failed++ }
    Write-Host ("{0} {1}: {2}" -f $tag, $Name, $Detail)
}

function Invoke-Git {
    param([string]$Dir, [string[]]$Arguments)
    # Windows PowerShell 5.1 turns native stderr into a terminating error under 'Stop'; the exit code is what counts here
    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $out = & git -C $Dir @Arguments 2>$null }
    finally { $ErrorActionPreference = $saved }
    return @{ Code = $LASTEXITCODE; Output = (($out | ForEach-Object { "$_" }) -join "`n") }
}

function Sum-Numstat {
    param([string]$Text)
    $total = 0
    foreach ($line in ($Text -split "`n")) {
        if ($line.Trim().Length -eq 0) { continue }
        $parts = $line -split "`t"
        if ($parts[0] -eq '-' -or $parts[1] -eq '-') { return -1 }
        $total += [int]$parts[0] + [int]$parts[1]
    }
    return $total
}

# 1. Controls/LogViewerWindow.cs stays within a few lines of Titan's
$name1 = '1 LogViewerWindow.cs vs Titan'
try {
    $rel = 'Controls/LogViewerWindow.cs'
    $full = Join-Path $Root $rel
    $ref = Invoke-Git $Root @('rev-parse', '--verify', '--quiet', "$TitanRef^{commit}")
    $exists = Invoke-Git $Root @('cat-file', '-e', "${TitanRef}:$rel")
    if (-not (Test-Path -LiteralPath $full)) {
        Write-Result $name1 $false "$rel is missing"
    }
    elseif ($ref.Code -ne 0) {
        Write-Result $name1 $false "ref $TitanRef not found (add the titan remote and fetch it first)"
    }
    elseif ($exists.Code -ne 0) {
        Write-Result $name1 $false "$rel does not exist in $TitanRef"
    }
    else {
        $tracked = Invoke-Git $Root @('ls-files', '--', $rel)
        if ($tracked.Output.Trim().Length -gt 0) {
            $d = Invoke-Git $Root @('diff', '--numstat', '--ignore-cr-at-eol', $TitanRef, '--', $rel)
        }
        else {
            $tmp = Join-Path ([IO.Path]::GetTempPath()) ('titan-LogViewerWindow-' + [Guid]::NewGuid().ToString('N') + '.cs')
            try {
                # cmd keeps the bytes as they are (a PowerShell redirect would re-encode them)
                & cmd /c "git -C `"$Root`" show ${TitanRef}:$rel > `"$tmp`""
                if ($LASTEXITCODE -ne 0) { throw "git show failed" }
                # --no-index exits 1 when the files differ, which is not an error here
                $d = Invoke-Git $Root @('diff', '--no-index', '--numstat', '--ignore-cr-at-eol', $tmp, $full)
            }
            finally {
                Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
            }
        }
        $sum = Sum-Numstat $d.Output
        if ($sum -lt 0) { Write-Result $name1 $false 'binary diff' }
        else { Write-Result $name1 ($sum -le $MaxLogViewerWindowChange) "$sum lines added+removed (max $MaxLogViewerWindowChange)" }
    }
}
catch { Write-Result $name1 $false $_.Exception.Message }

# 2. no C# source (outside ExtLibs, obj, bin and the tests that assert its absence) names a page Titan hosts (its log viewer, the TitanLRS flasher)
$name2 = '2 no Titan web page in C#'
try {
    $needle = 'titan-dynamics.github.io'
    $files = Invoke-Git $Root @('ls-files', '--cached', '--others', '--exclude-standard', '--', '*.cs')
    if ($files.Code -ne 0) { throw 'git ls-files failed' }
    $hits = @()
    foreach ($f in ($files.Output -split "`n")) {
        if ($f.Trim().Length -eq 0) { continue }
        if ($f -match '^(ExtLibs|MissionPlannerTests)/' -or $f -match '(^|/)(obj|bin)/') { continue }
        $p = Join-Path $Root $f
        if (-not (Test-Path -LiteralPath $p)) { continue }
        if (Select-String -LiteralPath $p -SimpleMatch -Pattern $needle -Quiet) { $hits += $f }
    }
    if ($hits.Count -eq 0) { Write-Result $name2 $true 'none found' }
    else { Write-Result $name2 $false ("found in: " + ($hits -join ', ')) }
}
catch { Write-Result $name2 $false $_.Exception.Message }

# 3. statistics stay off: OptOut is always true and ApiKey is empty
$name3 = '3 Tracking.cs opted out'
try {
    $tracking = Join-Path $Root 'ExtLibs/Utilities/Tracking.cs'
    if (-not (Test-Path -LiteralPath $tracking)) { throw 'ExtLibs/Utilities/Tracking.cs is missing' }
    $text = [IO.File]::ReadAllText($tracking)
    $optOut = [regex]::IsMatch($text, 'public\s+static\s+bool\s+OptOut\s*\{\s*get\s*=>\s*true\s*;')
    $apiKey = [regex]::IsMatch($text, 'const\s+string\s+ApiKey\s*=\s*""\s*;')
    $detail = "OptOut get => true: $optOut; ApiKey empty: $apiKey"
    Write-Result $name3 ($optOut -and $apiKey) $detail
}
catch { Write-Result $name3 $false $_.Exception.Message }

# 4. LogViewer/UPSTREAM pins a real commit
$name4 = '4 UPSTREAM has a 40-hex SHA'
$pin = $null
try {
    $upPath = Join-Path $Root 'LogViewer/UPSTREAM'
    if (-not (Test-Path -LiteralPath $upPath)) { throw 'LogViewer/UPSTREAM is missing' }
    foreach ($line in (Get-Content -LiteralPath $upPath)) {
        $t = $line.Trim()
        if ($t.StartsWith('sha=')) { $pin = $t.Substring(4).Trim() }
    }
    if ($pin -cmatch '^[0-9a-f]{40}$') { Write-Result $name4 $true $pin }
    else { Write-Result $name4 $false "sha is '$pin' (placeholder or not 40 lowercase hex)" }
}
catch { Write-Result $name4 $false $_.Exception.Message }

# 4b. LogViewer/viewer.zip hashes to the zipsha256 pinned in LogViewer/UPSTREAM (the release job makes the same comparison)
$name4b = '4b viewer.zip matches zipsha256'
try {
    $zipPin = $null
    foreach ($line in (Get-Content -LiteralPath (Join-Path $Root 'LogViewer/UPSTREAM'))) {
        $t = $line.Trim()
        if ($t.StartsWith('zipsha256=')) { $zipPin = $t.Substring(10).Trim() }
    }
    $zipPath = Join-Path $Root 'LogViewer/viewer.zip'
    if (-not $zipPin) {
        Write-Result $name4b $false 'LogViewer/UPSTREAM has no zipsha256= line'
    }
    elseif ($zipPin -cnotmatch '^[0-9a-f]{64}$') {
        Write-Result $name4b $false "zipsha256 is still a placeholder or not 64 lowercase hex ('$zipPin'); run LogViewer\build-viewer.ps1 -Source <clone> -UpdatePin"
    }
    elseif (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
        Write-Result $name4b $false 'LogViewer/viewer.zip is missing (build it, or download the viewer artifact of the CI run)'
    }
    else {
        $zipActual = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Result $name4b ($zipActual -eq $zipPin) "viewer.zip is $zipActual, UPSTREAM pins $zipPin"
    }
}
catch { Write-Result $name4b $false $_.Exception.Message }

# 5. optional: the fork contains the pinned commit, and its build has no outside connection strings
if ($Viewer) {
    $name5 = '5 viewer fork'
    try {
        if (-not (Test-Path -LiteralPath (Join-Path $Viewer '.git'))) { throw "-Viewer '$Viewer' is not a git clone" }
        $problems = @()
        $notes = @()
        if ($pin -cmatch '^[0-9a-f]{40}$') {
            $anc = Invoke-Git $Viewer @('merge-base', '--is-ancestor', $pin, 'HEAD')
            if ($anc.Code -eq 0) { $notes += 'pinned SHA is an ancestor of HEAD' }
            else { $problems += 'pinned SHA is not an ancestor of the fork HEAD (or not in the clone)' }
        }
        else {
            $problems += 'no valid pinned SHA to compare (see check 4)'
        }
        $dist = Join-Path $Viewer 'dist'
        $checker = Join-Path $Viewer 'scripts/check-dist.mjs'
        if ((Test-Path -LiteralPath $dist) -and (Test-Path -LiteralPath $checker)) {
            Push-Location -LiteralPath $Viewer
            try {
                $out = & node scripts/check-dist.mjs dist 2>&1
                if ($LASTEXITCODE -eq 0) { $notes += 'check-dist passed' }
                else { $problems += ('check-dist failed: ' + (($out | ForEach-Object { "$_" }) -join ' ')) }
            }
            finally { Pop-Location }
        }
        else {
            $notes += 'no dist or no check-dist.mjs, dist check skipped'
        }
        if ($problems.Count -eq 0) { Write-Result $name5 $true ($notes -join '; ') }
        else { Write-Result $name5 $false (($problems + $notes) -join '; ') }
    }
    catch { Write-Result $name5 $false $_.Exception.Message }
}

if ($script:Failed -gt 0) {
    Write-Host "$($script:Failed) check(s) failed."
    exit 1
}
Write-Host 'All checks passed.'
exit 0
