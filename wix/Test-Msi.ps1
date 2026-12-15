<#
.SYNOPSIS
  Installs the DHHPlanner MSI on a disposable Windows runner and measures folder
  permissions, certificates and drivers (fresh install, upgrade, uninstall).
.DESCRIPTION
  Cases: fresh, baseline, upgrade, upgrade-again, upgrade-mp, uninstall, update.
  Prints PASS/FAIL/INFO lines and exits non-zero on any FAIL.
  baseline is a negative control: it exits 0 only if the checks DO catch the
  old MSI's problems (Everyone ACE, Oborne certificate, writable by a plain user).
  Works on Windows PowerShell 5.1 and PowerShell 7.
  DO NOT run on a personal machine: it installs/uninstalls MSIs, creates a local
  user, and imports certificates.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('fresh', 'baseline', 'upgrade', 'upgrade-again', 'upgrade-mp', 'uninstall', 'update', 'upgrade-fail')][string]$Case,
    [string]$NewMsi,
    [string]$FailMsi,            # new MSI with a custom action that always fails (upgrade-fail case)
    [string]$ZipFile,            # DHHPlanner.zip of the same build (update case)
    [string]$NewMsi2,            # second build of the same wix output, different ProductCode
    [string]$OldMsi,
    [string]$ChecksumsFile,
    [string]$Net461Dir,
    [string]$LogDir = (Join-Path $PWD 'msi-logs'),
    [string]$InstallDir = (Join-Path ${env:ProgramFiles(x86)} 'DHHPlanner')
)

$ErrorActionPreference = 'Stop'
$script:Fails = 0
$script:Caught = @{}          # baseline control flags
$WorkDir = 'C:\msi-check-work'
$LandmarkDir = 'C:\msi-check-landmark'
$TestUser = 'dhhtest'

# SIDs allowed to hold write/delete/change-permission rights and to own files
$SidSystem = 'S-1-5-18'
$SidAdmins = 'S-1-5-32-544'
$SidTrustedInstaller = 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'
$AllowedSids = @($SidSystem, $SidAdmins, $SidTrustedInstaller)
# WriteData, AppendData, WriteEA, DeleteChild, WriteAttributes, Delete, ChangePermissions,
# TakeOwnership, GenericAll, GenericWrite
$WriteMask = 0x2 -bor 0x4 -bor 0x10 -bor 0x40 -bor 0x100 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x10000000 -bor 0x40000000

# ---------- output helpers ----------
function Write-Result {
    param([ValidateSet('PASS', 'FAIL', 'INFO')][string]$Status, [string]$Message)
    if ($Status -eq 'FAIL') { $script:Fails++ }
    Write-Host ("{0} {1}" -f $Status, $Message)
}

function Get-SidName {
    param([string]$Sid)
    try { return ([System.Security.Principal.SecurityIdentifier]$Sid).Translate([System.Security.Principal.NTAccount]).Value }
    catch { return $Sid }
}

# ---------- ACL checks (read-only, SID based) ----------
# Returns a list of strings describing every problem found on one path.
function Get-AclProblems {
    param([string]$Path)
    $problems = @()
    $acl = Get-Acl -LiteralPath $Path
    foreach ($ace in $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])) {
        if ($ace.AccessControlType -ne 'Allow') { continue }
        # inherit-only ACEs do not apply to this object; children are checked on their own
        if (([int]$ace.PropagationFlags -band 2) -ne 0) { continue }
        $sid = $ace.IdentityReference.Value
        if ($AllowedSids -contains $sid) { continue }
        $bad = [int]$ace.FileSystemRights -band $WriteMask
        if ($bad -ne 0) {
            $problems += ("ACE {0} ({1}) allows {2}" -f $sid, (Get-SidName $sid), $ace.FileSystemRights)
        }
    }
    $owner = $acl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value
    if ($AllowedSids -notcontains $owner) {
        $problems += ("owner {0} ({1}) can change permissions" -f $owner, (Get-SidName $owner))
    }
    return , $problems
}

# Checks one path and prints one PASS/FAIL line. Returns the problem list.
function Test-PathAcl {
    param([string]$Path, [string]$Label)
    if (-not (Test-Path -LiteralPath $Path)) {
        Write-Result FAIL "ACL $Label : missing ($Path)"
        return , @('missing')
    }
    $p = Get-AclProblems $Path
    if ($p.Count -eq 0) { Write-Result PASS "ACL $Label" }
    else { Write-Result FAIL ("ACL $Label : " + ($p -join '; ')) }
    return , $p
}

# Walks a tree without following reparse points (junctions, symlinks).
function Get-TreeEntries {
    param([string]$Root)
    $stack = New-Object System.Collections.Stack
    $stack.Push($Root)
    while ($stack.Count -gt 0) {
        $dir = $stack.Pop()
        foreach ($e in (Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue)) {
            $reparse = (($e.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
            [pscustomobject]@{ Path = $e.FullName; IsDir = $e.PSIsContainer; Reparse = $reparse }
            if ($e.PSIsContainer -and -not $reparse) { $stack.Push($e.FullName) }
        }
    }
}

function Test-InstallAcl {
    param([switch]$FullTree)
    $names = @('', 'MissionPlanner.exe', 'Updater.exe', 'tlogThumbnailHandler.dll', 'Plugins', 'Drivers')
    $everyone = $false
    foreach ($n in $names) {
        $path = if ($n) { Join-Path $InstallDir $n } else { $InstallDir }
        $label = if ($n) { $n } else { 'install dir' }
        $p = Test-PathAcl $path $label
        if ($p -match 'ACE S-1-1-0 ') { $everyone = $true }
    }
    if ($everyone) { $script:Caught['everyone'] = $true }
    if ($FullTree) {
        $count = 0; $bad = 0
        foreach ($e in (Get-TreeEntries $InstallDir)) {
            $count++
            $rel = $e.Path.Substring($InstallDir.Length).TrimStart('\')
            if ($e.Reparse) {
                Write-Result INFO "reparse point not followed and its own ACL not checked: $rel"
                continue
            }
            $p = Get-AclProblems $e.Path
            if ($p.Count -gt 0) {
                $bad++
                if ($bad -le 40) { Write-Result FAIL ("ACL tree $rel : " + ($p -join '; ')) }
                if ($p -match 'ACE S-1-1-0 ') { $script:Caught['everyone'] = $true }
            }
        }
        if ($bad -eq 0) { Write-Result PASS "ACL tree: $count entries, none bad" }
        elseif ($bad -gt 40) { Write-Result FAIL "ACL tree: $bad of $count entries bad (first 40 shown)" }
        else { Write-Result INFO "ACL tree: $bad of $count entries bad" }
    }
}

# ---------- run as plain user ----------
function New-TestUser {
    $bytes = New-Object byte[] 18
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    $plain = 'Aa1!' + [Convert]::ToBase64String($bytes)
    $script:SecurePw = ConvertTo-SecureString $plain -AsPlainText -Force
    $plain = $null
    New-LocalUser -Name $TestUser -Password $script:SecurePw -PasswordNeverExpires -AccountNeverExpires | Out-Null
    Add-LocalGroupMember -Group (Get-LocalGroup -SID 'S-1-5-32-545') -Member $TestUser
    New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
    & icacls.exe $WorkDir /grant "${TestUser}:(OI)(CI)M" | Out-Null
    Write-Result INFO "created local user $TestUser (password not printed)"
}

# Runs a script file as the plain user. Output goes to a file in $WorkDir that the user can write.
function Invoke-AsTestUser {
    param([string]$ScriptText, [string]$Arguments)
    $ps1 = Join-Path $WorkDir 'user-task.ps1'
    $out = Join-Path $WorkDir 'user-out.txt'
    Remove-Item -LiteralPath $out -Force -ErrorAction SilentlyContinue
    Set-Content -LiteralPath $ps1 -Value $ScriptText -Encoding ASCII
    $cred = New-Object System.Management.Automation.PSCredential("$env:COMPUTERNAME\$TestUser", $script:SecurePw)
    $argLine = "-NoProfile -ExecutionPolicy Bypass -File `"$ps1`" -Out `"$out`" $Arguments"
    $proc = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" `
        -ArgumentList $argLine -Credential $cred -LoadUserProfile -WorkingDirectory $WorkDir -PassThru
    if (-not $proc.WaitForExit(180000)) { try { $proc.Kill() } catch {}; throw 'user task timed out' }
    if (-not (Test-Path -LiteralPath $out)) { throw "user task wrote no output (exit code $($proc.ExitCode))" }
    return , @(Get-Content -LiteralPath $out)
}

$UserProbe = @'
param($Out, $Dirs, $Exe)
$lines = @()
function T($sb) { try { & $sb | Out-Null; 'ALLOWED' } catch { 'DENIED' } }
foreach ($d in ($Dirs -split '\|')) {
    $lines += "$d|create|" + (T { [IO.File]::WriteAllText((Join-Path $d 'probe-new.txt'), 'x') })
    $lines += "$d|mkdir|" + (T { [IO.Directory]::CreateDirectory((Join-Path $d 'probe-dir')) })
    $lines += "$d|modify|" + (T { [IO.File]::AppendAllText((Join-Path $d 'canary-modify.txt'), 'x') })
    $lines += "$d|rename|" + (T { [IO.File]::Move((Join-Path $d 'canary-rename.txt'), (Join-Path $d 'canary-renamed.txt')) })
    $lines += "$d|delete|" + (T { [IO.File]::Delete((Join-Path $d 'canary-delete.txt')); if (Test-Path -LiteralPath (Join-Path $d 'canary-delete.txt')) { throw 'still there' } })
}
$lines += "$Exe|read|" + (T { $s = [IO.File]::OpenRead($Exe); $null = $s.ReadByte(); $s.Close() })
$lines += "$Exe|write|" + (T { $s = [IO.File]::Open($Exe, 'Open', 'Write', 'ReadWrite'); $s.Close() })
Set-Content -LiteralPath $Out -Value $lines -Encoding ASCII
'@

function Test-UserAccess {
    $dirs = @($InstallDir, (Join-Path $InstallDir 'Plugins'), (Join-Path $InstallDir 'Drivers')) | Where-Object { Test-Path -LiteralPath $_ }
    foreach ($d in $dirs) {
        foreach ($c in 'canary-modify.txt', 'canary-rename.txt', 'canary-delete.txt') { Set-Content -LiteralPath (Join-Path $d $c) -Value 'canary' }
    }
    $exe = Join-Path $InstallDir 'MissionPlanner.exe'
    $anyWritable = $false
    try {
        $res = Invoke-AsTestUser $UserProbe ("-Dirs `"{0}`" -Exe `"$exe`"" -f ($dirs -join '|'))
        foreach ($l in $res) {
            $f = $l -split '\|'
            if ($f.Count -lt 3) { continue }
            $target, $op, $verdict = $f[0], $f[1], $f[2]
            if ($op -eq 'read') {
                if ($verdict -eq 'ALLOWED') { Write-Result PASS 'user can read MissionPlanner.exe' }
                else { Write-Result FAIL 'user cannot read MissionPlanner.exe' }
            }
            elseif ($verdict -eq 'DENIED') { Write-Result PASS "user cannot $op in $target" }
            else { $anyWritable = $true; Write-Result FAIL "user CAN $op in $target" }
        }
    }
    catch { Write-Result FAIL "plain-user probe did not run: $($_.Exception.Message)" }
    finally {
        foreach ($d in $dirs) {
            foreach ($n in 'probe-new.txt', 'canary-modify.txt', 'canary-rename.txt', 'canary-renamed.txt', 'canary-delete.txt') {
                Remove-Item -LiteralPath (Join-Path $d $n) -Force -ErrorAction SilentlyContinue
            }
            Remove-Item -LiteralPath (Join-Path $d 'probe-dir') -Force -Recurse -ErrorAction SilentlyContinue
        }
    }
    if ($anyWritable) { $script:Caught['userwrite'] = $true }
}

# ---------- certificates and drivers ----------
function Get-OborneCerts {
    foreach ($store in 'Root', 'TrustedPublisher') {
        Get-ChildItem "Cert:\LocalMachine\$store" | Where-Object { $_.Subject -match 'Oborne' } |
            ForEach-Object { [pscustomobject]@{ Store = $store; Thumbprint = $_.Thumbprint; Subject = $_.Subject } }
    }
}

function Write-OborneCerts {
    param([string]$When)
    $c = @(Get-OborneCerts)
    if ($c.Count -eq 0) { Write-Result INFO "Oborne certificates $When : none" }
    foreach ($x in $c) { Write-Result INFO "Oborne certificate $When : $($x.Store) $($x.Thumbprint) $($x.Subject)" }
    return , $c
}

# Lists installed driver packages signed by Oborne (pnputil is read-only here).
function Write-OborneDrivers {
    param([string]$When)
    $raw = (& pnputil.exe /enum-drivers) -join "`n"
    $blocks = $raw -split "(?:\r?\n){2,}" | Where-Object { $_ -match 'Oborne' }
    if (-not $blocks) { Write-Result INFO "Oborne-signed drivers $When : none"; return }
    foreach ($b in $blocks) {
        $pub = if ($b -match '(oem\d+\.inf)') { $Matches[1] } else { '?' }
        $orig = if ($b -match 'Original Name:\s*(\S+)') { $Matches[1] } else { '?' }
        Write-Result INFO "Oborne-signed driver $When : $pub ($orig)"
    }
}

# ---------- MSI ----------
function Get-MsiVersion {
    param([string]$Path, [string]$Property = 'ProductVersion')
    try {
        $inst = New-Object -ComObject WindowsInstaller.Installer
        $db = $inst.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $inst, @($Path, 0))
        $view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @("SELECT Value FROM Property WHERE Property='$Property'"))
        $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
        $rec = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
        return $rec.GetType().InvokeMember('StringData', 'GetProperty', $null, $rec, @(1))
    }
    catch { return '?' }
}

function Invoke-Msi {
    param([ValidateSet('i', 'x')][string]$Mode, [string]$Msi, [string]$LogName, [switch]$Old, [int]$TimeoutSec = 600, [int]$Expect = -1)
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    $log = Join-Path $LogDir $LogName
    $p = Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -PassThru -NoNewWindow `
        -ArgumentList "/$Mode", "`"$Msi`"", '/qn', '/norestart', '/l*v', "`"$log`""
    $null = $p.Handle   # keeps the exit code readable on Windows PowerShell 5.1
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $seen = @{}         # DPInst pid -> seconds when first seen
    while (-not $p.WaitForExit(2000)) {
        # the old MSI runs DPInst, which waits for a UI nobody can click; with Return='ignore' the install goes on once it ends
        foreach ($d in @(Get-Process -Name 'DPInstx64', 'DPInstx86' -ErrorAction SilentlyContinue)) {
            if (-not $seen.ContainsKey($d.Id)) {
                $seen[$d.Id] = $clock.Elapsed.TotalSeconds
                if (-not $Old) { Write-Result FAIL "$($d.ProcessName) is running during the new MSI install" }
            }
            elseif ($clock.Elapsed.TotalSeconds - $seen[$d.Id] -gt 30) {
                $title = try { $d.MainWindowTitle } catch { '' }
                $kids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($d.Id)" -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }) -join ','
                Write-Result INFO "$($d.ProcessName) pid $($d.Id) stuck over 30 s (window title '$title', child processes '$kids'); ending it"
                Write-Result INFO 'driver install was cut short, so driver lists in this case say nothing about the real driver install'
                Stop-Process -Id $d.Id -Force -ErrorAction SilentlyContinue
            }
        }
        if ($clock.Elapsed.TotalSeconds -gt $TimeoutSec) {
            Write-Result FAIL "msiexec /$Mode $(Split-Path $Msi -Leaf) timed out after $TimeoutSec s"
            if (Test-Path -LiteralPath $log) { Write-Host '--- last 80 lines of msiexec log ---'; Get-Content -LiteralPath $log -Tail 80 | ForEach-Object { Write-Host $_ }; Write-Host '--- end ---' }
            Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
            throw 'msiexec timed out; ending the case'
        }
    }
    $code = $p.ExitCode
    if ($Expect -ge 0) {
        # a failure is the point of this run: the exit code must be exactly the expected one
        $st = if ($code -eq $Expect) { 'PASS' } else { 'FAIL' }
        Write-Result $st "msiexec /$Mode $(Split-Path $Msi -Leaf) exit $code (expected $Expect)"
        if (Test-Path -LiteralPath $log) {
            Write-Host '--- msiexec log: failing and rollback lines ---'
            Select-String -LiteralPath $log -Pattern 'Return value 3|ForceFail|[Rr]ollback|1603|Action ended.*value 3' | Select-Object -First 25 |
                ForEach-Object { Write-Host $_.Line.Trim() }
            Write-Host '--- end ---'
        }
        return $code
    }
    if ($code -eq 0 -or $code -eq 3010) { Write-Result PASS "msiexec /$Mode $(Split-Path $Msi -Leaf) exit $code" }
    else {
        Write-Result FAIL "msiexec /$Mode $(Split-Path $Msi -Leaf) exit $code"
        if (Test-Path -LiteralPath $log) { Write-Host '--- last 80 lines of msiexec log ---'; Get-Content -LiteralPath $log -Tail 80 | ForEach-Object { Write-Host $_ }; Write-Host '--- end ---' }
    }
    return $code
}

function Get-ArpCount {
    $n = 0
    foreach ($root in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall') {
        foreach ($k in @(Get-ChildItem $root -ErrorAction SilentlyContinue)) {
            if ((Get-ItemProperty -LiteralPath $k.PSPath -ErrorAction SilentlyContinue).DisplayName -eq 'DHHPlanner') { $n++ }
        }
    }
    return $n
}

# ---------- Updater.exe checks (f) ----------
function Get-ChecksumFor {
    param([string]$File, [string]$Name)
    $best = $null; $bestDepth = 999
    foreach ($line in (Get-Content -LiteralPath $File)) {
        if ($line -notmatch '\b([0-9a-fA-F]{32})\b') { continue }
        $hash = $Matches[1]
        $rest = ($line -replace $hash, '').Trim(' ', "`t", '*')
        $rest = ($rest -replace '\\', '/') -replace '^\./', ''
        if ($rest -ieq $Name -or $rest -like "*/$Name") {
            $depth = ($rest -split '/').Count
            if ($depth -lt $bestDepth) { $best = $hash; $bestDepth = $depth }
        }
    }
    return $best
}

function Test-Updater {
    param([switch]$InfoOnly)
    $level = if ($InfoOnly) { 'INFO' } else { $null }
    $upd = Join-Path $InstallDir 'Updater.exe'
    if (-not (Test-Path -LiteralPath $upd)) { Write-Result FAIL 'Updater.exe missing from install dir'; return }
    $text = [System.Text.Encoding]::GetEncoding(28591).GetString([System.IO.File]::ReadAllBytes($upd))
    # the manifest template's comments name every level; only the element outside them counts
    $text = [regex]::Replace($text, '(?s)<!--.*?-->', '')
    if ($text -match 'requestedExecutionLevel[^>]*level\s*=\s*["''](\w+)["'']') {
        $lvl = $Matches[1]
        $st = if ($lvl -eq 'asInvoker') { 'PASS' } elseif ($level) { $level } else { 'FAIL' }
        Write-Result $st "Updater.exe manifest requestedExecutionLevel=$lvl"
    }
    else {
        $st = if ($level) { $level } else { 'FAIL' }
        Write-Result $st 'Updater.exe has no requestedExecutionLevel in an embedded manifest'
    }
    $actual = (Get-FileHash -LiteralPath $upd -Algorithm MD5).Hash
    $expected = $null
    if ($ChecksumsFile -and (Test-Path -LiteralPath $ChecksumsFile)) { $expected = Get-ChecksumFor $ChecksumsFile 'Updater.exe' }
    if (-not $expected) {
        $st = if ($level) { $level } else { 'FAIL' }
        Write-Result $st 'Updater.exe not found in checksums.txt'
    }
    elseif ($expected -ieq $actual) {
        Write-Result PASS "Updater.exe MD5 matches checksums.txt ($actual)"
    }
    else {
        $st = if ($level) { $level } else { 'FAIL' }
        Write-Result $st "Updater.exe MD5 $actual differs from checksums.txt $expected"
    }
}

# ---------- landmark folder outside the install dir ----------
function Get-LandmarkState {
    $o = @()
    foreach ($p in $LandmarkDir, (Join-Path $LandmarkDir 'keep.txt')) {
        $a = Get-Acl -LiteralPath $p
        $o += ("{0}|{1}|{2}" -f $p, $a.Sddl, $a.GetOwner([System.Security.Principal.SecurityIdentifier]).Value)
    }
    $o += 'content|' + ((Get-Content -LiteralPath (Join-Path $LandmarkDir 'keep.txt') -Raw)) + '|' +
        ((Get-ChildItem -LiteralPath $LandmarkDir -Force | ForEach-Object { $_.Name }) -join ',')
    return , $o
}

# Items the plain user seeds in the install dir (relative paths); they must end up in the "old files" folder
$SeedItems = @('Plugins\x.dll.old', 'leftover.dll', 'userdir\inner.txt', 'landmark-link', 'version.dll',
    'evil.dll.new', 'Plugins\plugins-link', 'protected.dll')

# Product codes of the DHHPlanner entries in Uninstall (HKLM and WOW6432Node)
function Get-ArpKeys {
    foreach ($root in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall') {
        foreach ($k in @(Get-ChildItem $root -ErrorAction SilentlyContinue)) {
            if ((Get-ItemProperty -LiteralPath $k.PSPath -ErrorAction SilentlyContinue).DisplayName -eq 'DHHPlanner') { $k.PSChildName }
        }
    }
}

# relative path -> 'dir', 'link' or the file length, for the whole install tree (reparse points not followed)
function Get-InstallSnapshot {
    $h = @{}
    foreach ($e in (Get-TreeEntries $InstallDir)) {
        $rel = $e.Path.Substring($InstallDir.Length).TrimStart('\')
        $h[$rel] = if ($e.Reparse) { 'link' } elseif ($e.IsDir) { 'dir' } else { [string](Get-Item -LiteralPath $e.Path -Force).Length }
    }
    return $h
}

# "DHHPlanner old files" with or without a number after it
function Get-OldFilesDirs {
    @(Get-ChildItem -LiteralPath (Split-Path $InstallDir -Parent) -Directory -Force -Filter 'DHHPlanner old files*' -ErrorAction SilentlyContinue)
}

$UserSeed = @'
param($Out, $Install, $Landmark)
$lines = @()
function T($sb) { try { & $sb | Out-Null; 'ok' } catch { 'failed: ' + $_.Exception.Message } }
$lines += 'x.dll.old|' + (T { New-Item -ItemType Directory -Force -Path (Join-Path $Install 'Plugins') | Out-Null; [IO.File]::WriteAllText((Join-Path $Install 'Plugins\x.dll.old'), 'x') })
$lines += 'leftover.dll|' + (T { [IO.File]::WriteAllText((Join-Path $Install 'leftover.dll'), 'x') })
$lines += 'userdir\inner.txt|' + (T { New-Item -ItemType Directory -Force -Path (Join-Path $Install 'userdir') | Out-Null; [IO.File]::WriteAllText((Join-Path $Install 'userdir\inner.txt'), 'x') })
$lines += 'landmark-link|' + (T { $r = cmd.exe /c mklink /J "$(Join-Path $Install 'landmark-link')" "$Landmark" 2>&1; if ($LASTEXITCODE -ne 0) { throw "$r" } })
$lines += 'version.dll|' + (T { [IO.File]::WriteAllText((Join-Path $Install 'version.dll'), 'x') })
$lines += 'evil.dll.new|' + (T { [IO.File]::WriteAllText((Join-Path $Install 'evil.dll.new'), 'x') })
$lines += 'Plugins\plugins-link|' + (T { $r = cmd.exe /c mklink /J "$(Join-Path $Install 'Plugins\plugins-link')" "$Landmark" 2>&1; if ($LASTEXITCODE -ne 0) { throw "$r" } })
# a file owned by this user whose DACL is protected (no inheritance), so inherited ACL fixes cannot reach it
$lines += 'protected.dll|' + (T {
    $pf = Join-Path $Install 'protected.dll'
    [IO.File]::WriteAllText($pf, 'x')
    $me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl = Get-Acl -LiteralPath $pf
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($me, 'FullControl', 'Allow')))
    Set-Acl -LiteralPath $pf -AclObject $acl
})
Set-Content -LiteralPath $Out -Value $lines -Encoding ASCII
'@

# ---------- update case helpers ----------
# Local HTTP server for the update: GET and HEAD, single "bytes=a-b" ranges (what UpdateDownload sends).
# Serves only the names in -Map ("name=path;name=path"). Logs each request.
$RangeServer = @'
param($Map, $Port, $LogFile)
$files = @{}
foreach ($pair in ($Map -split ';')) { $i = $pair.IndexOf('='); if ($i -gt 0) { $files[$pair.Substring(0, $i)] = $pair.Substring($i + 1) } }
$l = New-Object System.Net.HttpListener
$l.Prefixes.Add("http://127.0.0.1:$Port/")
$l.Start()
while ($l.IsListening) {
    $ctx = $l.GetContext(); $req = $ctx.Request; $res = $ctx.Response
    $status = 500
    try {
        $name = [IO.Path]::GetFileName($req.Url.AbsolutePath)
        if (-not $name -or -not $files.ContainsKey($name)) { $status = 404; $res.StatusCode = 404; $res.Close(); continue }
        $len = (Get-Item -LiteralPath $files[$name]).Length
        $start = 0L; $end = $len - 1; $status = 200
        $range = $req.Headers['Range']
        if ($range -match '^bytes=(\d*)-(\d*)$') {
            if ($Matches[1] -ne '') { $start = [long]$Matches[1]; if ($Matches[2] -ne '') { $end = [Math]::Min([long]$Matches[2], $len - 1) } }
            elseif ($Matches[2] -ne '') { $start = [Math]::Max(0L, $len - [long]$Matches[2]) }
            if ($start -gt $end -or $start -ge $len) { $status = 416; $res.StatusCode = 416; $res.AddHeader('Content-Range', "bytes */$len"); $res.Close(); continue }
            $status = 206
        }
        $count = $end - $start + 1
        $res.StatusCode = $status
        $res.AddHeader('Accept-Ranges', 'bytes')
        if ($status -eq 206) { $res.AddHeader('Content-Range', "bytes $start-$end/$len") }
        $res.ContentType = 'application/octet-stream'
        $res.ContentLength64 = $count
        if ($req.HttpMethod -ne 'HEAD') {
            $fs = [IO.File]::Open($files[$name], 'Open', 'Read', 'ReadWrite')
            try {
                [void]$fs.Seek($start, 'Begin')
                $buf = New-Object byte[] 65536
                $left = $count
                while ($left -gt 0) {
                    $n = $fs.Read($buf, 0, [int][Math]::Min($buf.Length, $left))
                    if ($n -le 0) { break }
                    $res.OutputStream.Write($buf, 0, $n); $left -= $n
                }
            }
            finally { $fs.Dispose() }
        }
        $res.Close()
    }
    catch { try { $res.Abort() } catch {} }
    finally { Add-Content -LiteralPath $LogFile -Value ("{0} {1} {2} Range={3} -> {4}" -f (Get-Date -Format 'HH:mm:ss'), $req.HttpMethod, $req.Url.AbsolutePath, $range, $status) }
}
'@

function Initialize-WinInfo {
    if ('WinInfo' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class WinInfo
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int len, out int ret);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    // visible top-level windows of the given processes, as "pid:title"
    public static string[] Titles(int[] pids)
    {
        var found = new List<string>();
        var wanted = new HashSet<int>(pids);
        EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (wanted.Contains((int)pid) && IsWindowVisible(h))
            {
                var sb = new StringBuilder(256);
                GetWindowText(h, sb, 256);
                if (sb.Length > 0) found.Add(pid + ":" + sb);
            }
            return true;
        }, IntPtr.Zero);
        return found.ToArray();
    }

    // "elevated", "limited" or "unknown" for the token of a process
    public static string Elevation(System.Diagnostics.Process p)
    {
        IntPtr token;
        if (!OpenProcessToken(p.Handle, 8, out token)) return "unknown";
        try
        {
            int value, ret;
            if (!GetTokenInformation(token, 20, out value, 4, out ret)) return "unknown";
            return value != 0 ? "elevated" : "limited";
        }
        finally { CloseHandle(token); }
    }
}
'@
}

function Save-Screenshot {
    param([string]$Name)
    try {
        Add-Type -AssemblyName System.Windows.Forms
        Add-Type -AssemblyName System.Drawing
        $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
        $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
        $file = Join-Path $LogDir $Name
        $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
        $g.Dispose(); $bmp.Dispose()
        Write-Result INFO "screenshot saved: $Name"
    }
    catch { Write-Result INFO "screenshot failed: $($_.Exception.Message)" }
}

# Same parsing as UpdateDownload.ParseChecksums: hash, whitespace, "<folder>/" then the path.
function Get-ListedFiles {
    param([string]$File)
    $re = [regex]'([^\s]+)\s+[^/]+/(.*)'
    foreach ($line in (Get-Content -LiteralPath $File)) {
        $m = $re.Match($line)
        if ($m.Success -and $m.Groups[2].Value.Trim()) {
            [pscustomobject]@{ File = $m.Groups[2].Value.Trim(); Hash = $m.Groups[1].Value.Trim() }
        }
    }
}

function Get-Md5Lower {
    param([string]$Path)
    $md5 = [System.Security.Cryptography.MD5]::Create()
    $s = [System.IO.File]::OpenRead($Path)
    try { return ([BitConverter]::ToString($md5.ComputeHash($s))).Replace('-', '').ToLower() }
    finally { $s.Dispose(); $md5.Dispose() }
}

# Listed files (as the app compares them) that are missing or differ in the install dir.
function Get-StaleFiles {
    param($Listed)
    foreach ($i in $Listed) {
        if ($i.File.EndsWith('files.html', [StringComparison]::OrdinalIgnoreCase)) { continue }
        $p = Join-Path $InstallDir ($i.File -replace '/', '\')
        if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { $i.File; continue }
        if ((Get-Md5Lower $p) -cne $i.Hash) { $i.File }
    }
}

function Get-InstallProcs {
    @(Get-Process -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -and $_.Path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) } catch { $false } })
}

function Invoke-UpdateCase {
    Initialize-WinInfo
    $versionFile = Join-Path $Net461Dir 'version.txt'
    $listed = @(Get-ListedFiles $ChecksumsFile)
    Write-Result INFO "checksums.txt lists $($listed.Count) files"
    $cfgRel = 'MissionPlanner.exe.config'
    $cfg = Join-Path $InstallDir $cfgRel
    $inList = @($listed | Where-Object { $_.File -ieq $cfgRel }).Count -gt 0
    Write-Result INFO "$cfgRel is in checksums.txt: $inList"
    $cfgHash = Get-Md5Lower $cfg

    # 1. make some files stale: two small root dlls get an extra byte, one small file is deleted, Updater.exe is changed
    $rootDlls = @($listed | Where-Object { $_.File -notmatch '/' -and $_.File -like '*.dll' -and $_.File -notmatch '^(tlogThumbnailHandler|MissionPlanner)' } |
            Where-Object { Test-Path -LiteralPath (Join-Path $InstallDir $_.File) } |
            Sort-Object { (Get-Item -LiteralPath (Join-Path $InstallDir $_.File)).Length } | Select-Object -First 2)
    $small = @($listed | Where-Object { $_.File -notmatch '/' -and $_.File -match '\.(xml|png|json|ico)$' -and $_.File -notmatch 'files\.html' } |
            Where-Object { Test-Path -LiteralPath (Join-Path $InstallDir $_.File) } |
            Sort-Object { (Get-Item -LiteralPath (Join-Path $InstallDir $_.File)).Length } | Select-Object -First 1)
    foreach ($d in $rootDlls + @([pscustomobject]@{ File = 'Updater.exe' })) {
        $fs = [System.IO.File]::Open((Join-Path $InstallDir $d.File), 'Append', 'Write', 'None'); $fs.WriteByte(0); $fs.Close()
        Write-Result INFO "made stale (extra byte): $($d.File)"
    }
    foreach ($d in $small) { Remove-Item -LiteralPath (Join-Path $InstallDir $d.File) -Force; Write-Result INFO "made stale (deleted): $($d.File)" }

    # 2. point the app's update locations at the local server
    $port = 18765
    $xml = New-Object System.Xml.XmlDocument
    $xml.PreserveWhitespace = $true
    $xml.Load($cfg)
    foreach ($pair in @(@('UpdateLocationMD5', 'checksums.txt'), @('UpdateLocationZip', 'DHHPlanner.zip'))) {
        $node = $xml.SelectSingleNode("//appSettings/add[@key='$($pair[0])']")
        if (-not $node) { throw "no $($pair[0]) in $cfgRel" }
        $node.SetAttribute('value', "http://127.0.0.1:$port/$($pair[1])")
    }
    $xml.Save($cfg)

    $stale = @(Get-StaleFiles $listed)
    Write-Result INFO "files the update must fetch ($($stale.Count)): $((@($stale | Select-Object -First 15)) -join ', ')$(if ($stale.Count -gt 15) { ', ...' })"

    # 3. the server
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    $srvScript = Join-Path $WorkDir 'range-server.ps1'
    New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
    Set-Content -LiteralPath $srvScript -Value $RangeServer -Encoding ASCII
    $srvLog = Join-Path $LogDir 'update-server.log'
    $map = "checksums.txt=$ChecksumsFile;version.txt=$versionFile;DHHPlanner.zip=$ZipFile"
    $script:Server = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -PassThru -WindowStyle Hidden `
        -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$srvScript`" -Map `"$map`" -Port $port -LogFile `"$srvLog`""
    $ready = $false
    for ($i = 0; $i -lt 30 -and -not $ready; $i++) {
        Start-Sleep -Seconds 1
        $code = & curl.exe -s -o NUL -r 0-0 -w '%{http_code}' "http://127.0.0.1:$port/DHHPlanner.zip"
        $ready = ($code -eq '206')
    }
    if (-not $ready) { Write-Result FAIL "local update server did not answer a range request with 206 (got '$code')"; return }
    Write-Result PASS 'local update server answers range requests with 206'

    # 4. run the admin half of the update from the install dir; the pid is that of a process that has exited
    $plog = Join-Path $env:ProgramData 'DHHPlanner\MissionPlanner.log'
    $logExisted = Test-Path -LiteralPath $plog
    $gone = Start-Process -FilePath "$env:SystemRoot\System32\cmd.exe" -ArgumentList '/c exit' -PassThru -Wait -WindowStyle Hidden
    $started = Get-Date
    $upd = Start-Process -FilePath (Join-Path $InstallDir 'MissionPlanner.exe') -ArgumentList '/update', "--pid=$($gone.Id)" `
        -WorkingDirectory $InstallDir -PassThru
    Write-Result INFO "started MissionPlanner.exe /update --pid=$($gone.Id) as pid $($upd.Id)"
    $deadline = $started.AddMinutes(5)
    $lastTitles = ''
    $stuck = $false
    $checkedLog = $false
    $touchedDuring = $false
    while ($true) {
        $procs = @(Get-InstallProcs)
        $titles = @([WinInfo]::Titles(@($procs | ForEach-Object { $_.Id }))) -join ' | '
        if ($titles -ne $lastTitles) { Write-Result INFO "windows: $titles"; $lastTitles = $titles }
        # the file seen while /update was running both before and after the look can only be its doing
        if (-not $upd.HasExited) {
            $hit = (Test-Path -LiteralPath $plog) -and ((-not $logExisted) -or ((Get-Item -LiteralPath $plog).LastWriteTime -ge $started))
            if ($hit -and -not $upd.HasExited) { $touchedDuring = $true }
        }
        if ($upd.HasExited -and -not $checkedLog) {
            $checkedLog = $true
            Write-Result INFO "/update process exit code $($upd.ExitCode)"
        }
        $updaterRunning = @($procs | Where-Object { $_.ProcessName -eq 'Updater' }).Count -gt 0
        if ($upd.HasExited -and -not $updaterRunning -and ((Get-Date) -gt $started.AddSeconds(5))) { break }
        if ((Get-Date) -gt $deadline) { $stuck = $true; break }
        Start-Sleep -Seconds 2
    }
    if ($stuck) {
        Write-Result FAIL "update did not finish in 5 minutes; windows: $lastTitles"
        Save-Screenshot 'update-stuck.png'
        foreach ($p in @(Get-InstallProcs)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    }
    else { Write-Result PASS 'MissionPlanner /update and Updater.exe finished' }

    # 5. was the app opened again, and with what rights (information only)
    $again = $null
    for ($i = 0; $i -lt 20 -and -not $again; $i++) {
        $again = @(Get-InstallProcs | Where-Object { $_.ProcessName -eq 'MissionPlanner' -and $_.Id -ne $upd.Id }) | Select-Object -First 1
        if (-not $again) { Start-Sleep -Seconds 2 }
    }
    if ($again) {
        $cim = Get-CimInstance Win32_Process -Filter "ProcessId=$($again.Id)"
        $parent = Get-Process -Id $cim.ParentProcessId -ErrorAction SilentlyContinue
        $owner = Invoke-CimMethod -InputObject $cim -MethodName GetOwner
        Write-Result INFO ("app opened again: pid {0}, token {1}, owner {2}\{3}, session {4}, parent {5}" -f $again.Id, [WinInfo]::Elevation($again), $owner.Domain, $owner.User, $again.SessionId, $(if ($parent) { $parent.ProcessName } else { 'gone (Updater exited)' }))
    }
    else { Write-Result INFO 'app was not opened again within 40 s (Explorer may not run on the runner)' }
    Start-Sleep -Seconds 3

    # ProgramData\DHHPlanner\MissionPlanner.log must come from the reopened app, never from /update
    $logName = 'ProgramData\DHHPlanner\MissionPlanner.log'
    $logNow = Test-Path -LiteralPath $plog
    $created = if ($logNow) { (Get-Item -LiteralPath $plog).CreationTimeUtc } else { $null }
    $appStart = $null
    if ($again) { try { $appStart = $again.StartTime.ToUniversalTime() } catch { $appStart = $null } }
    if ($touchedDuring) { Write-Result FAIL "the /update process wrote $logName (seen while /update was running)" }
    elseif ($again -and $appStart -and $logNow -and -not $logExisted) {
        $when = "log created {0:HH:mm:ss.fff}Z, app started {1:HH:mm:ss.fff}Z" -f $created, $appStart
        if ($created -lt $appStart) { Write-Result FAIL "$logName was created before the reopened app started ($when)" }
        else { Write-Result PASS "$logName was created by the reopened app, not by /update ($when)" }
    }
    elseif ($again -and $logExisted) { Write-Result INFO "$logName existed before /update; cannot tell who wrote it" }
    elseif ($again) { Write-Result PASS "no $logName from /update (reopened app has not made it, or its start time is unreadable)" }
    elseif ($logNow) { Write-Result FAIL "$logName exists but the app was not reopened: /update wrote it" }
    else { Write-Result PASS "no ${logName}: /update did not write it" }

    foreach ($p in @(Get-InstallProcs)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2
    Stop-Process -Id $script:Server.Id -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $plog) {
        Copy-Item -LiteralPath $plog -Destination (Join-Path $LogDir 'MissionPlanner-programdata.log') -Force -ErrorAction SilentlyContinue
        $first = Get-Content -LiteralPath $plog -TotalCount 1 -ErrorAction SilentlyContinue
        Write-Result INFO "first line of $logName : $first"
    }

    # 6. the log and the result
    foreach ($n in 'MissionPlanner-update.log') {
        $f = Join-Path $InstallDir $n
        if (Test-Path -LiteralPath $f) {
            Copy-Item -LiteralPath $f -Destination (Join-Path $LogDir $n) -Force
            if ((Get-Item -LiteralPath $f).Length -gt 0) { Write-Result PASS "$n exists in the install dir and has content" }
            else { Write-Result FAIL "$n is empty" }
            $m = Select-String -LiteralPath $f -Pattern 'Update: (\d+) of (\d+) files differ' | Select-Object -First 1
            if ($m) {
                $n1 = [int]$m.Matches[0].Groups[1].Value
                if ($n1 -eq $stale.Count) { Write-Result PASS "update found exactly the $n1 stale files" }
                else { Write-Result FAIL "update found $n1 files differing, expected $($stale.Count)" }
            }
            else { Write-Result FAIL "no 'files differ' line in $n" }
        }
        else { Write-Result FAIL "$n missing from the install dir" }
    }
    $bad = @(Get-StaleFiles $listed)
    $tlog = @($bad | Where-Object { $_ -match '^tlogThumbnailHandler' })
    foreach ($b in $tlog) { Write-Result INFO "$b still differs: the Updater skips it when Explorer holds it" }
    $bad = @($bad | Where-Object { $_ -notmatch '^tlogThumbnailHandler' })
    if ($bad.Count -eq 0) { Write-Result PASS "every file in checksums.txt matches its MD5 after the update ($($listed.Count) listed)" }
    foreach ($b in ($bad | Select-Object -First 20)) { Write-Result FAIL "after the update $b is missing or differs from checksums.txt" }
    if ($bad.Count -gt 20) { Write-Result FAIL "... and $($bad.Count - 20) more" }
    $news = @(Get-TreeEntries $InstallDir | Where-Object { $_.Path -like '*.new' })
    if ($news.Count -eq 0) { Write-Result PASS 'no *.new file left' }
    foreach ($x in ($news | Select-Object -First 20)) { Write-Result FAIL "left over: $($x.Path.Substring($InstallDir.Length).TrimStart('\'))" }
    $olds = @(Get-TreeEntries $InstallDir | Where-Object { $_.Path -like '*.old' })
    Write-Result INFO "$($olds.Count) *.old file(s) left (the Updater only cleans the top folder after it has moved files)"
    $cfgNow = Get-Content -LiteralPath $cfg -Raw
    if ($cfgNow -match '127\.0\.0\.1') { Write-Result FAIL "$cfgRel still points at 127.0.0.1: the update did not restore it (in checksums.txt: $inList)" }
    elseif ((Get-Md5Lower $cfg) -ceq $cfgHash) { Write-Result PASS "$cfgRel restored to the original" }
    else { Write-Result FAIL "$cfgRel differs from the original after the update" }

    # 7. permissions after the update
    Test-InstallAcl -FullTree
    New-TestUser; Test-UserAccess
    Test-Updater
}

# ---------- cases ----------
function Remove-TestUser {
    if (Get-LocalUser -Name $TestUser -ErrorAction SilentlyContinue) { Remove-LocalUser -Name $TestUser }
}

function Invoke-Case {
    switch ($Case) {
        'fresh' {
            Write-OborneCerts 'before' | Out-Null
            Write-OborneDrivers 'before'
            Invoke-Msi i $NewMsi 'fresh-install.log' | Out-Null
            Test-InstallAcl
            New-TestUser; Test-UserAccess
            $c = Write-OborneCerts 'after install'
            if (@($c).Count -eq 0) { Write-Result PASS 'no Oborne certificate in LocalMachine\Root or TrustedPublisher' }
            else { Write-Result FAIL 'Oborne certificate present after fresh install' }
            Write-OborneDrivers 'after'
            Test-Updater
            $od = Get-OldFilesDirs
            if ($od.Count -eq 0) { Write-Result PASS 'no "DHHPlanner old files" folder after fresh install' }
            else { Write-Result FAIL ('unexpected old-files folder: ' + (($od | ForEach-Object { $_.Name }) -join ', ')) }
        }
        'baseline' {
            Invoke-Msi i $OldMsi 'baseline-install.log' -Old | Out-Null
            Test-InstallAcl
            New-TestUser; Test-UserAccess
            $c = Write-OborneCerts 'after install'
            if (@($c).Count -gt 0) { $script:Caught['cert'] = $true; Write-Result FAIL 'Oborne certificate present (expected for old MSI)' }
            else { Write-Result PASS 'no Oborne certificate' }
            Write-OborneDrivers 'after'
            Test-Updater -InfoOnly
            # negative control: the old MSI must trip the checks, else the script is blind
            $ok = $true
            foreach ($k in 'everyone', 'userwrite', 'cert') {
                if ($script:Caught[$k]) { Write-Host "PASS control: checks caught '$k' on the old MSI" }
                else { Write-Host "FAIL control: checks did NOT catch '$k' on the old MSI"; $ok = $false }
            }
            $script:Fails = if ($ok) { 0 } else { 1 }
        }
        'upgrade' {
            Write-Result INFO "MSI versions: old $(Get-MsiVersion $OldMsi), new $(Get-MsiVersion $NewMsi)"
            Invoke-Msi i $OldMsi 'upgrade-old-install.log' -Old | Out-Null
            Write-Result INFO "DHHPlanner Uninstall entries after old MSI: $(Get-ArpCount)"
            New-Item -ItemType Directory -Force -Path $LandmarkDir | Out-Null
            Set-Content -LiteralPath (Join-Path $LandmarkDir 'keep.txt') -Value 'landmark'
            $before = Get-LandmarkState
            New-TestUser
            $res = Invoke-AsTestUser $UserSeed ("-Install `"$InstallDir`" -Landmark `"$LandmarkDir`"")
            foreach ($l in $res) { Write-Result INFO "seed by plain user: $l" }
            Write-OborneCerts 'after old install' | Out-Null
            Invoke-Msi i $NewMsi 'upgrade-new-install.log' | Out-Null
            $arp = Get-ArpCount
            if ($arp -eq 1) { Write-Result PASS 'exactly one DHHPlanner entry in Uninstall (HKLM and WOW6432Node) after upgrade' }
            else { Write-Result FAIL "$arp DHHPlanner entries in Uninstall after upgrade, expected 1" }
            # seeded items must be gone from the install dir and kept in the one "old files" folder
            $od = Get-OldFilesDirs
            if ($od.Count -eq 1) { Write-Result PASS "exactly one old-files folder: $($od[0].Name)" }
            else { Write-Result FAIL ("expected one old-files folder, found {0}: {1}" -f $od.Count, (($od | ForEach-Object { $_.Name }) -join ', ')) }
            foreach ($rel in $SeedItems) {
                if (Test-Path -LiteralPath (Join-Path $InstallDir $rel)) { Write-Result FAIL "seeded item still in install dir: $rel" }
                else { Write-Result PASS "seeded item gone from install dir: $rel" }
                if ($od.Count -ge 1) {
                    if (Test-Path -LiteralPath (Join-Path $od[0].FullName $rel)) { Write-Result PASS "seeded item kept in old-files folder: $rel" }
                    else { Write-Result FAIL "seeded item LOST (not in old-files folder): $rel" }
                }
            }
            $rp = @(Get-TreeEntries $InstallDir | Where-Object { $_.Reparse })
            if ($rp.Count -eq 0) { Write-Result PASS 'no reparse point in the install tree' }
            foreach ($r in $rp) { Write-Result FAIL "reparse point in install tree: $($r.Path)" }
            Test-InstallAcl -FullTree
            Test-UserAccess
            $after = Get-LandmarkState
            if (($before -join "`n") -ceq ($after -join "`n")) { Write-Result PASS 'landmark folder outside the junctions: ACL, owner and content unchanged' }
            else { Write-Result FAIL ("landmark folder changed. before: {0} after: {1}" -f ($before -join ' / '), ($after -join ' / ')) }
            Write-OborneCerts 'after new install' | Out-Null
            Test-Updater
        }
        'upgrade-again' {
            # NewMsi2 has a different ProductCode, so installing it over NewMsi is a real upgrade, not maintenance mode
            $pc1 = Get-MsiVersion $NewMsi 'ProductCode'; $pc2 = Get-MsiVersion $NewMsi2 'ProductCode'
            Write-Result INFO "ProductCode 1 $pc1, ProductCode 2 $pc2; versions $(Get-MsiVersion $NewMsi) / $(Get-MsiVersion $NewMsi2)"
            if ($pc1 -eq $pc2) { Write-Result FAIL 'both MSIs have the same ProductCode (or unreadable): the second install would be maintenance mode' }
            Invoke-Msi i $NewMsi 'again-1-install.log' | Out-Null
            $plugin = Join-Path $InstallDir 'Plugins\my-plugin.dll'
            Set-Content -LiteralPath $plugin -Value 'my plugin'
            Invoke-Msi i $NewMsi2 'again-2-install.log' | Out-Null
            if ((Test-Path -LiteralPath $plugin) -and ((Get-Content -LiteralPath $plugin -Raw).Trim() -eq 'my plugin')) { Write-Result PASS 'Plugins\my-plugin.dll kept intact' }
            else { Write-Result FAIL 'Plugins\my-plugin.dll missing or changed after the second upgrade' }
            $od = Get-OldFilesDirs
            if ($od.Count -eq 0) { Write-Result PASS 'no "DHHPlanner old files" folder after the second upgrade' }
            else { Write-Result FAIL ('old-files folder created again: ' + (($od | ForEach-Object { $_.Name }) -join ', ')) }
            $arp = Get-ArpCount
            if ($arp -eq 1) { Write-Result PASS 'exactly one DHHPlanner entry in Uninstall' }
            else { Write-Result FAIL "$arp DHHPlanner entries in Uninstall, expected 1" }
            Test-InstallAcl -FullTree
            New-TestUser; Test-UserAccess
            Test-Updater
        }
        'upgrade-mp' {
            $cer = Join-Path $Net461Dir 'Drivers\signed.cer'
            $thumb = (New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cer)).Thumbprint
            & certutil.exe -addstore -f Root $cer | Out-Null
            & certutil.exe -addstore -f TrustedPublisher $cer | Out-Null
            function Write-SeedCert([string]$When) {
                foreach ($s in 'Root', 'TrustedPublisher') {
                    $has = Test-Path "Cert:\LocalMachine\$s\$thumb"
                    $state = if ($has) { 'PRESENT' } else { 'GONE' }
                    Write-Result INFO "signed.cer $thumb in $s : $state ($When)"
                }
            }
            Write-SeedCert 'after seeding, as original Mission Planner would leave it'
            Write-OborneDrivers 'before old install'
            Invoke-Msi i $OldMsi 'upmp-old-install.log' -Old | Out-Null
            Write-SeedCert 'after old MSI'
            Write-OborneDrivers 'after old MSI'
            Invoke-Msi i $NewMsi 'upmp-new-install.log' | Out-Null
            Write-SeedCert 'after new MSI'
            Write-OborneDrivers 'after new MSI'
            Test-InstallAcl
            Test-Updater
        }
        'upgrade-fail' {
            # old MSI, user files, a file as the in-app update adds; then an upgrade that fails after the copy
            Write-Result INFO "MSI versions: old $(Get-MsiVersion $OldMsi), failing $(Get-MsiVersion $FailMsi)"
            Invoke-Msi i $OldMsi 'fail-old-install.log' -Old | Out-Null
            New-Item -ItemType Directory -Force -Path $LandmarkDir | Out-Null
            Set-Content -LiteralPath (Join-Path $LandmarkDir 'keep.txt') -Value 'landmark'
            $landBefore = Get-LandmarkState
            New-TestUser
            $res = Invoke-AsTestUser $UserSeed ("-Install `"$InstallDir`" -Landmark `"$LandmarkDir`"")
            foreach ($l in $res) { Write-Result INFO "seed by plain user: $l" }
            $added = 'Plugins\added-by-update.dll'
            Set-Content -LiteralPath (Join-Path $InstallDir $added) -Value 'as added by an in-app update'
            $keep = @($SeedItems) + $added
            $snap = Get-InstallSnapshot
            $oldKeys = @(Get-ArpKeys)
            $oldCode = Get-MsiVersion $OldMsi 'ProductCode'
            Write-Result INFO "before: $($snap.Count) entries in the install dir; Uninstall entries: $($oldKeys -join ', ')"

            Invoke-Msi i $FailMsi 'fail-upgrade.log' -Expect 1603 | Out-Null

            # 1603 alone also fits an unrelated error, where nothing was moved and "restored" is trivially true.
            # The deferred script runs in order and stops at the first failing action, so ForceFail failing means
            # every action before it (the move) ran without error; the restore must then run after it.
            # Line forms taken from real logs: "Executing op: CustomActionSchedule(Action=X,...", "CustomAction X
            # returned actual error code N"; the rollback form (CustomActionRollback) is as 08 gave it, not yet seen.
            $mlog = Get-Content -LiteralPath (Join-Path $LogDir 'fail-upgrade.log')
            function Find-Line([string]$Pattern, [int]$After = 0) {
                for ($i = $After; $i -lt $mlog.Count; $i++) { if ($mlog[$i] -match $Pattern) { return $i } }
                return -1
            }
            $ff = Find-Line 'CustomAction ForceFail returned actual error code 1\b'
            $mv = Find-Line 'Executing op: CustomAction\w*\(Action=MoveOldInstallDir,'
            $errs = @($mlog | Select-String -Pattern 'CustomAction (\w+) returned actual error code (-?\d+)' |
                    Where-Object { $_.Matches[0].Groups[1].Value -ne 'ForceFail' -and $_.Line -notmatch 'translated to success' })
            if ($ff -ge 0) { Write-Result PASS 'log: ForceFail ran and returned error code 1' }
            else { Write-Result FAIL 'log: no "CustomAction ForceFail returned actual error code 1": the failure did not come from ForceFail' }
            if ($mv -ge 0 -and $ff -gt $mv) { Write-Result PASS 'log: MoveOldInstallDir was scheduled before ForceFail, which ran, so the move ran first' }
            else { Write-Result FAIL "log: MoveOldInstallDir not found before ForceFail (move line $mv, ForceFail line $ff): no move happened" }
            foreach ($x in $errs) { Write-Result FAIL "log: another custom action failed: $($x.Line.Trim())" }
            $rb = if ($ff -ge 0) { Find-Line 'Executing op: CustomAction\w*\(Action=RestoreOldInstallDir,' $ff } else { -1 }
            if ($rb -ge 0) { Write-Result PASS 'log: RestoreOldInstallDir ran after ForceFail failed (rollback)' }
            else { Write-Result FAIL 'log: no RestoreOldInstallDir executed after ForceFail: the rollback did not run' }
            if ($rb -ge 0 -and (Find-Line 'CustomAction RestoreOldInstallDir returned actual error code' $rb) -ge 0) { Write-Result FAIL 'log: RestoreOldInstallDir returned an error' }
            Write-Host '--- log evidence (MoveOldInstallDir / RestoreOldInstallDir / ForceFail) ---'
            $mlog | Select-String -Pattern 'MoveOldInstallDir|RestoreOldInstallDir|ForceFail' | Select-Object -First 20 |
                ForEach-Object { $s = $_.Line.Trim(); Write-Host ("{0}: {1}" -f $_.LineNumber, $s.Substring(0, [Math]::Min(220, $s.Length))) }
            Write-Host '--- end ---'

            $after = Get-InstallSnapshot
            $missing = @($snap.Keys | Where-Object { -not $after.ContainsKey($_) } | Sort-Object)
            $extra = @($after.Keys | Where-Object { -not $snap.ContainsKey($_) } | Sort-Object)
            $changed = @($snap.Keys | Where-Object { $after.ContainsKey($_) -and $after[$_] -ne $snap[$_] } | Sort-Object)
            if ($missing.Count -eq 0 -and $extra.Count -eq 0 -and $changed.Count -eq 0) { Write-Result PASS "install dir back as before: $($after.Count) entries, same names and sizes" }
            foreach ($m in ($missing | Select-Object -First 20)) { Write-Result FAIL "missing after the failed upgrade: $m" }
            foreach ($m in ($extra | Select-Object -First 20)) { Write-Result FAIL "extra after the failed upgrade: $m" }
            foreach ($m in ($changed | Select-Object -First 20)) { Write-Result FAIL "size changed after the failed upgrade: $m ($($snap[$m]) -> $($after[$m]))" }
            if ($missing.Count + $extra.Count + $changed.Count -gt 60) { Write-Result INFO "differences: $($missing.Count) missing, $($extra.Count) extra, $($changed.Count) changed (60 shown at most)" }
            foreach ($rel in $keep) {
                if (Test-Path -LiteralPath (Join-Path $InstallDir $rel)) { Write-Result PASS "user file kept: $rel" }
                else { Write-Result FAIL "user file LOST: $rel" }
            }
            if (Test-Path -LiteralPath (Join-Path $InstallDir 'MissionPlanner.exe')) { Write-Result PASS 'MissionPlanner.exe exists' }
            else { Write-Result FAIL 'MissionPlanner.exe missing' }
            $keys = @(Get-ArpKeys)
            if ($keys.Count -eq 1 -and $keys[0] -eq $oldCode) { Write-Result PASS "one Uninstall entry, the old product $oldCode" }
            else { Write-Result FAIL "Uninstall entries after the failed upgrade: [$($keys -join ', ')], expected only the old product $oldCode" }
            $od = Get-OldFilesDirs
            if ($od.Count -eq 0) { Write-Result PASS 'no "DHHPlanner old files" folder left' }
            else { Write-Result FAIL ('old-files folder left: ' + (($od | ForEach-Object { $_.Name }) -join ', ')) }
            $siblings = @(Get-ChildItem -LiteralPath (Split-Path $InstallDir -Parent) -Force -Filter 'DHHPlanner*' -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
            Write-Result INFO "DHHPlanner* next to the install dir: $($siblings -join ', ')"
            $landAfter = Get-LandmarkState
            if (($landBefore -join "`n") -ceq ($landAfter -join "`n")) { Write-Result PASS 'landmark folder outside the junctions unchanged' }
            else { Write-Result FAIL 'landmark folder changed' }
        }
        'update' {
            # runs the admin half of the in-app update against a local server; the runner is admin and has no UAC
            Invoke-Msi i $NewMsi 'update-install.log' | Out-Null
            Test-InstallAcl
            Invoke-UpdateCase
        }
        'uninstall' {
            Write-OborneDrivers 'before'
            Invoke-Msi i $NewMsi 'uninstall-install.log' | Out-Null
            Invoke-Msi x $NewMsi 'uninstall-remove.log' | Out-Null
            if (Test-Path -LiteralPath $InstallDir) {
                $left = @(Get-TreeEntries $InstallDir)
                Write-Result INFO "install dir still exists with $($left.Count) entries"
                foreach ($e in ($left | Select-Object -First 30)) { Write-Result INFO ("left over: " + $e.Path.Substring($InstallDir.Length).TrimStart('\')) }
            }
            else { Write-Result INFO 'install dir removed' }
            Write-OborneCerts 'after uninstall' | Out-Null
            Write-OborneDrivers 'after uninstall'
            foreach ($k in 'HKLM:\SOFTWARE\Classes\DHHPlanner.tlog', 'HKLM:\SOFTWARE\Classes\DHHPlanner.dfbin', 'HKLM:\SOFTWARE\Classes\DHHPlanner.log') {
                if (Test-Path $k) { Write-Result INFO "registry key left: $k" }
            }
            $menu = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\DHHPlanner'
            if (Test-Path -LiteralPath $menu) { Write-Result INFO "Start menu folder left: $menu" }
        }
    }
}

# ---------- main ----------
$needNew = $Case -in 'fresh', 'upgrade', 'upgrade-again', 'upgrade-mp', 'uninstall', 'update'
if ($Case -eq 'update') {
    foreach ($req in @(@('-ZipFile', $ZipFile), @('-ChecksumsFile', $ChecksumsFile), @('-Net461Dir\version.txt', $(if ($Net461Dir) { Join-Path $Net461Dir 'version.txt' })))) {
        if (-not $req[1] -or -not (Test-Path -LiteralPath $req[1])) { Write-Host "FAIL $($req[0]) missing: '$($req[1])'"; exit 2 }
    }
}
if ($Case -eq 'upgrade-again' -and -not (Test-Path -LiteralPath $NewMsi2)) { Write-Host "FAIL -NewMsi2 missing: '$NewMsi2'"; exit 2 }
$needOld = $Case -in 'baseline', 'upgrade', 'upgrade-mp', 'upgrade-fail'
if ($Case -eq 'upgrade-fail' -and -not (Test-Path -LiteralPath $FailMsi)) { Write-Host "FAIL -FailMsi missing: '$FailMsi'"; exit 2 }
if ($needNew -and -not (Test-Path -LiteralPath $NewMsi)) { Write-Host "FAIL -NewMsi missing: '$NewMsi'"; exit 2 }
if ($needOld -and -not (Test-Path -LiteralPath $OldMsi)) { Write-Host "FAIL -OldMsi missing: '$OldMsi'"; exit 2 }
if ($Case -eq 'upgrade-mp' -and -not (Test-Path -LiteralPath (Join-Path $Net461Dir 'Drivers\signed.cer'))) { Write-Host 'FAIL -Net461Dir\Drivers\signed.cer missing'; exit 2 }
if (Test-Path -LiteralPath $InstallDir) { Write-Result FAIL "install dir already exists before the case starts: $InstallDir" }

Write-Host "Case: $Case  PowerShell $($PSVersionTable.PSVersion)"
try { Invoke-Case }
catch { Write-Result FAIL "unexpected error: $($_.Exception.Message) at $($_.InvocationInfo.PositionMessage)" }
finally {
    if ($script:Server) { Stop-Process -Id $script:Server.Id -Force -ErrorAction SilentlyContinue }
    Remove-TestUser
}

Write-Host ("RESULT: {0} FAIL" -f $script:Fails)
if ($script:Fails -gt 0) { exit 1 }
exit 0
