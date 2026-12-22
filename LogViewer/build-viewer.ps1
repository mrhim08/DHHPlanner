<#
.SYNOPSIS
  Builds the web log viewer (viewer.zip) from the fork commit pinned in LogViewer\UPSTREAM.

.DESCRIPTION
  Default: clones (or fetches) the fork into obj\logviewer-src, checks that the pinned SHA is an ancestor
  of the fork's origin/main (so a commit of some other fork in the GitHub fork network is refused), checks
  it out, initializes submodules, then runs "npm ci --ignore-scripts" and "npm run package". With -Source
  it builds from that local clone instead and changes nothing in it except node_modules, dist and viewer.zip*.
  Then it checks viewer.zip against viewer.zip.sha256 and copies it to LogViewer\viewer.zip.
  Exit code is 0 only when every step worked.

  The zip is deterministic for a given source, but its bytes depend on the Node (zlib) version and the
  operating system, so the build is pinned to Node 22.24.0 on Windows. CI builds it that way in its own
  job, and the release job compares the result with zipsha256= in LogViewer\UPSTREAM.

.PARAMETER Source
  Path of a local clone of the viewer to build from, instead of cloning. Warns when its HEAD is not the
  pinned SHA or its working tree is dirty, but still builds.

.PARAMETER Node
  Command prefix that runs a command line under Node 22.24.0, for example: -Node npx,-y,-p,node@22.24.0,-c
  The npm command line is appended as the last argument. Default: use the node on PATH when it is exactly
  the pinned version, otherwise npx -y -p node@22.24.0 -p npm@10 -c "<npm command>".
  Warns when the node it runs is not the pinned version (the zip hash may then differ from CI's).

.PARAMETER UpdatePin
  Needs -Source. Refuses a dirty working tree or a HEAD that is not an ancestor of the clone's origin/main
  (push first). Builds that HEAD, then writes its SHA to sha= and the SHA-256 of the zip to zipsha256= in
  LogViewer\UPSTREAM. Refuses when the node used is not the pinned version.
#>
[CmdletBinding()]
param(
    [string]$Source,
    [string[]]$Node,
    [switch]$UpdatePin
)

$ErrorActionPreference = 'Stop'

# Keep in step with node-version in the "viewer" job of .github\workflows\main.yml
$PinnedNode = '22.24.0'
# The commit pinned in LogViewer\UPSTREAM must be on main of the fork: it is checked below as an ancestor of origin/main
$LogViewerDir = $PSScriptRoot
$RepoRoot = Split-Path -Parent $LogViewerDir

function Invoke-Native {
    param([string]$Exe, [string[]]$Arguments, [string]$WorkDir)
    $label = $Exe + ' ' + ($Arguments -join ' ')
    Write-Host ">> $label"
    # Windows PowerShell 5.1 makes native stderr (git's progress lines) a terminating error under 'Stop'; the exit code decides
    $ErrorActionPreference = 'Continue'
    if ($WorkDir) { Push-Location -LiteralPath $WorkDir }
    try {
        & $Exe @Arguments 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code ${LASTEXITCODE}: $label" }
    }
    finally {
        if ($WorkDir) { Pop-Location }
    }
}

function Get-NativeText {
    param([string]$Exe, [string[]]$Arguments, [string]$WorkDir)
    $ErrorActionPreference = 'Continue'
    Push-Location -LiteralPath $WorkDir
    try {
        $out = & $Exe @Arguments 2>$null
        if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code ${LASTEXITCODE}: $Exe $($Arguments -join ' ')" }
        return (($out | ForEach-Object { "$_" }) -join "`n").Trim()
    }
    finally {
        Pop-Location
    }
}

# True when the git command exits 0; its output is dropped
function Test-Git {
    param([string[]]$Arguments, [string]$WorkDir)
    $ErrorActionPreference = 'Continue'
    Push-Location -LiteralPath $WorkDir
    try {
        & git @Arguments *> $null
        return ($LASTEXITCODE -eq 0)
    }
    finally {
        Pop-Location
    }
}

function Read-Upstream {
    $path = Join-Path $LogViewerDir 'UPSTREAM'
    if (-not (Test-Path -LiteralPath $path)) { throw "Missing $path" }
    $map = @{}
    foreach ($line in (Get-Content -LiteralPath $path)) {
        $t = $line.Trim()
        if ($t.Length -eq 0 -or $t.StartsWith('#')) { continue }
        $i = $t.IndexOf('=')
        if ($i -lt 1) { continue }
        $map[$t.Substring(0, $i).Trim()] = $t.Substring($i + 1).Trim()
    }
    foreach ($k in 'repo', 'sha') {
        if (-not $map.ContainsKey($k) -or [string]::IsNullOrWhiteSpace($map[$k])) { throw "LogViewer\UPSTREAM has no '$k=' line." }
    }
    return $map
}

# Decide how npm is run: through the -Node prefix, directly, or through npx with the pinned Node.
function Resolve-NodePrefix {
    if ($Node -and $Node.Count -gt 0) {
        Write-Host "Using the -Node prefix: $($Node -join ' ')"
        return , $Node
    }
    $current = $null
    try {
        $text = ("" + (& node --version)).Trim()
        if ($text -match '^v?(\d+\.\d+\.\d+)') { $current = $Matches[1] }
    }
    catch {
        $current = $null
    }
    if ($current -eq $PinnedNode) {
        Write-Host "Using node $current from PATH."
        return $null
    }
    if (-not (Get-Command npx -ErrorAction SilentlyContinue)) {
        throw "Node $PinnedNode is required and neither that node nor npx was found on PATH."
    }
    $shown = 'not found'
    if ($current) { $shown = $current }
    # npm@10 is added on purpose: the npm.cmd that ships with an old node runs that old node.exe, ignoring the node on PATH
    Write-Host "node on PATH is $shown (not $PinnedNode); running npm through: npx -y -p node@$PinnedNode -p npm@10 -c"
    return , @('npx', '-y', '-p', "node@$PinnedNode", '-p', 'npm@10', '-c')
}

# The version of the node that Invoke-Npm will run
function Get-NodeVersion {
    if ($script:NodePrefix) {
        $rest = @()
        if ($script:NodePrefix.Count -gt 1) { $rest = $script:NodePrefix[1..($script:NodePrefix.Count - 1)] }
        $out = Get-NativeText -Exe $script:NodePrefix[0] -Arguments ($rest + @('node --version')) -WorkDir $RepoRoot
    }
    else {
        $out = Get-NativeText -Exe 'node' -Arguments @('--version') -WorkDir $RepoRoot
    }
    return $out.Trim().TrimStart('v')
}

# Writes sha= and zipsha256= into LogViewer\UPSTREAM, keeping comments, other lines and the line endings
function Set-UpstreamPin {
    param([string]$Sha, [string]$ZipHash)
    $path = Join-Path $LogViewerDir 'UPSTREAM'
    $raw = [IO.File]::ReadAllText($path)
    $eol = "`n"
    if ($raw.Contains("`r`n")) { $eol = "`r`n" }
    $raw = [regex]::Replace($raw, '(?m)^sha=[^\r\n]*', "sha=$Sha")
    if ([regex]::IsMatch($raw, '(?m)^zipsha256=')) {
        $raw = [regex]::Replace($raw, '(?m)^zipsha256=[^\r\n]*', "zipsha256=$ZipHash")
    }
    else {
        $raw = [regex]::Replace($raw, '(?m)^(sha=[^\r\n]*)', ('$1' + $eol + "zipsha256=$ZipHash"))
    }
    [IO.File]::WriteAllText($path, $raw, (New-Object System.Text.UTF8Encoding($false)))
}

function Invoke-Npm {
    param([string]$NpmArgs, [string]$WorkDir)
    if ($script:NodePrefix) {
        $exe = $script:NodePrefix[0]
        $rest = @()
        if ($script:NodePrefix.Count -gt 1) { $rest = $script:NodePrefix[1..($script:NodePrefix.Count - 1)] }
        Invoke-Native -Exe $exe -Arguments ($rest + @("npm $NpmArgs")) -WorkDir $WorkDir
    }
    else {
        Invoke-Native -Exe 'npm' -Arguments ($NpmArgs -split ' ') -WorkDir $WorkDir
    }
}

try {
    $up = Read-Upstream
    $repoUrl = $up['repo']
    $pin = $up['sha']
    $pinIsReal = $pin -cmatch '^[0-9a-f]{40}$'
    if ($UpdatePin -and -not $Source) { throw "-UpdatePin needs -Source <path-to-the-fork-clone>." }

    if ($Source) {
        if (-not (Test-Path -LiteralPath (Join-Path $Source 'package.json'))) { throw "-Source '$Source' has no package.json." }
        $work = (Resolve-Path -LiteralPath $Source).Path
        if (-not $pinIsReal -and -not $UpdatePin) {
            Write-Warning "LogViewer\UPSTREAM sha is not a real commit yet ('$pin'); building from -Source anyway."
        }
        if (Test-Path -LiteralPath (Join-Path $work '.git')) {
            $head = Get-NativeText -Exe 'git' -Arguments @('rev-parse', 'HEAD') -WorkDir $work
            if ($pinIsReal -and $head -ne $pin -and -not $UpdatePin) { Write-Warning "-Source HEAD is $head, not the pinned $pin." }
            $dirty = Get-NativeText -Exe 'git' -Arguments @('status', '--porcelain') -WorkDir $work
            if ($UpdatePin) {
                if ($dirty) { throw "-UpdatePin: the working tree of $work is dirty; commit or stash first, so the pin names what is built." }
                if (-not (Test-Git -Arguments @('merge-base', '--is-ancestor', $head, 'origin/main') -WorkDir $work)) {
                    throw "-UpdatePin: HEAD $head is not an ancestor of origin/main in $work. Push it to main of the fork (and fetch) first; CI refuses any other commit."
                }
            }
            elseif ($dirty) { Write-Warning "-Source working tree is dirty (uncommitted changes); the zip may not match any commit." }
        }
        elseif ($UpdatePin) {
            throw "-UpdatePin: -Source is not a git clone."
        }
        else {
            Write-Warning "-Source is not a git clone; cannot compare with the pinned SHA."
        }
    }
    else {
        if (-not $pinIsReal) {
            throw ("LogViewer\UPSTREAM has no pinned commit yet (sha=$pin). Push the reviewed fork change, then set sha= to its 40-hex commit. " +
                "Until then build from a local clone: LogViewer\build-viewer.ps1 -Source <path-to-clone>")
        }
        $work = Join-Path $RepoRoot 'obj\logviewer-src'
        if (Test-Path -LiteralPath (Join-Path $work '.git')) {
            Invoke-Native -Exe 'git' -Arguments @('remote', 'set-url', 'origin', $repoUrl) -WorkDir $work
            Invoke-Native -Exe 'git' -Arguments @('fetch', '--tags', '--force', 'origin') -WorkDir $work
        }
        else {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $work) | Out-Null
            Invoke-Native -Exe 'git' -Arguments @('clone', $repoUrl, $work)
        }
        # The pin must be on the fork's main. There is deliberately no "git fetch origin <sha>": GitHub serves a commit
        # of any fork in the fork network by SHA, so that would accept code that is not in this fork at all.
        if (-not (Test-Git -Arguments @('merge-base', '--is-ancestor', $pin, 'origin/main') -WorkDir $work)) {
            throw "Pinned commit $pin is not an ancestor of origin/main of $repoUrl (it is missing there, or it lives on another branch or fork). Refusing to build it."
        }
        Write-Host "Pinned commit $pin is an ancestor of origin/main."
        Invoke-Native -Exe 'git' -Arguments @('checkout', '--detach', '--force', $pin) -WorkDir $work
        Invoke-Native -Exe 'git' -Arguments @('submodule', 'update', '--init', '--recursive') -WorkDir $work
    }

    $script:NodePrefix = Resolve-NodePrefix
    $nodeVersion = Get-NodeVersion
    Write-Host "Node used for the build: $nodeVersion"
    if ($nodeVersion -ne $PinnedNode) {
        if ($UpdatePin) { throw "-UpdatePin needs Node $PinnedNode (the version CI builds with), but the build would use $nodeVersion." }
        Write-Warning "The build uses node $nodeVersion, not the pinned $PinnedNode; the zip hash may differ from the one CI builds."
    }
    # --ignore-scripts: no install script of any dependency runs
    Invoke-Npm -NpmArgs 'ci --ignore-scripts' -WorkDir $work
    Invoke-Npm -NpmArgs 'run package' -WorkDir $work

    $zip = Join-Path $work 'viewer.zip'
    $shaFile = Join-Path $work 'viewer.zip.sha256'
    if (-not (Test-Path -LiteralPath $zip)) { throw "The build did not produce $zip" }
    if (-not (Test-Path -LiteralPath $shaFile)) { throw "The build did not produce $shaFile" }

    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $first = ((Get-Content -LiteralPath $shaFile -TotalCount 1) -split '\s+')[0].ToLowerInvariant()
    if ($first -ne $actual) { throw "viewer.zip.sha256 says $first but viewer.zip hashes to $actual." }

    $dest = Join-Path $LogViewerDir 'viewer.zip'
    Copy-Item -LiteralPath $zip -Destination $dest -Force
    $destHash = (Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($destHash -ne $actual) { throw "The copy at $dest does not match the build ($destHash vs $actual)." }

    if ($UpdatePin) {
        Set-UpstreamPin -Sha $head -ZipHash $actual
        Write-Host "LogViewer\UPSTREAM updated: sha=$head zipsha256=$actual"
    }

    Write-Host ""
    Write-Host "viewer.zip: $dest"
    Write-Host "SHA-256:    $actual"
    Write-Host "Size:       $((Get-Item -LiteralPath $dest).Length) bytes"
    exit 0
}
catch {
    [Console]::Error.WriteLine("ERROR: " + $_.Exception.Message)
    exit 1
}
