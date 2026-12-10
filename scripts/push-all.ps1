<#
.SYNOPSIS
    Pushes deps/lite changes to its remote, links the submodule commit in wyrmpdm-full,
    and pushes wyrmpdm-full in the correct order.

.DESCRIPTION
    Guarantees wyrmpdm-full never pushes a dangling submodule pointer:
      1. Optionally commits uncommitted changes inside deps/lite (when -LiteMessage is given)
         and pushes deps/lite to its configured remote branch (origin/wyrmpdm-lite).
      2. If deps/lite moved past wyrmpdm-full's recorded SHA, stages and commits the updated
         deps/lite gitlink in wyrmpdm-full.
      3. Pushes wyrmpdm-full to origin.

.EXAMPLE
    .\scripts\push-all.ps1
    Pushes any new deps/lite commits, commits the submodule bump in wyrmpdm-full if needed,
    and pushes wyrmpdm-full.

.EXAMPLE
    .\scripts\push-all.ps1 -LiteMessage "fix(core): handle empty directory" -FullMessage "feat: bump lite and update wrapper"
    Commits dirty deps/lite changes, pushes lite, commits staged wyrmpdm-full changes + submodule bump, and pushes full.
#>
[CmdletBinding()]
param(
    [string]$LiteMessage,
    [string]$FullMessage,
    [switch]$StageAllFull,
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Invoke-Git {
    param(
        [string[]]$GitArgs,
        [string]$RepoPath
    )
    if ($RepoPath) {
        & git -C $RepoPath @GitArgs
    }
    else {
        & git @GitArgs
    }
    if ($LASTEXITCODE -ne 0) {
        $where = if ($RepoPath) { " (in $RepoPath)" } else { "" }
        throw "git $($GitArgs -join ' ') failed with exit code $LASTEXITCODE$where"
    }
}

function Invoke-GitCapture {
    param(
        [string[]]$GitArgs,
        [string]$RepoPath
    )
    if ($RepoPath) {
        $out = & git -C $RepoPath @GitArgs
    }
    else {
        $out = & git @GitArgs
    }
    if ($LASTEXITCODE -ne 0) {
        $where = if ($RepoPath) { " (in $RepoPath)" } else { "" }
        throw "git $($GitArgs -join ' ') failed with exit code $LASTEXITCODE$where"
    }
    return ($out -join "`n").Trim()
}

function Test-GitExitCode {
    param(
        [string[]]$GitArgs,
        [string]$RepoPath
    )
    $prevPreference = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        if ($RepoPath) {
            & git -C $RepoPath @GitArgs 2>&1 | Out-Null
        }
        else {
            & git @GitArgs 2>&1 | Out-Null
        }
        return ($LASTEXITCODE -eq 0)
    }
    finally {
        $ErrorActionPreference = $prevPreference
    }
}

$repoRoot = Invoke-GitCapture -GitArgs @("rev-parse", "--show-toplevel")
$submoduleRel = "deps/lite"
$submodulePath = Join-Path $repoRoot "deps\lite"

if (-not (Test-Path (Join-Path $submodulePath ".git"))) {
    throw "Submodule '$submoduleRel' is not initialized. Run 'git submodule update --init --recursive' first."
}

$liteBranch = ""
try {
    $liteBranch = Invoke-GitCapture -RepoPath $repoRoot -GitArgs @("config", "--file", ".gitmodules", "--get", "submodule.$submoduleRel.branch")
}
catch {
    $liteBranch = "wyrmpdm-lite"
}
if ([string]::IsNullOrWhiteSpace($liteBranch)) {
    $liteBranch = "wyrmpdm-lite"
}

$fullBranch = Invoke-GitCapture -RepoPath $repoRoot -GitArgs @("rev-parse", "--abbrev-ref", "HEAD")
if ($fullBranch -eq "HEAD") {
    throw "wyrmpdm-full is in detached HEAD state. Checkout a branch (e.g. 'git checkout main') before pushing."
}

# ---------------------------------------------------------------------------
# Step 1: Commit (if requested) and push deps/lite
# ---------------------------------------------------------------------------
Write-Host "==> [1/3] Checking $submoduleRel..." -ForegroundColor Cyan

$liteStatus = Invoke-GitCapture -RepoPath $submodulePath -GitArgs @("status", "--porcelain")
$liteWouldCommit = $false
if (-not [string]::IsNullOrWhiteSpace($liteStatus)) {
    if ([string]::IsNullOrWhiteSpace($LiteMessage)) {
        Write-Host $liteStatus -ForegroundColor Yellow
        throw "$submoduleRel has uncommitted changes. Commit them inside $submoduleRel first, or pass -LiteMessage `"your commit message`"."
    }
    if ($DryRun) {
        Write-Host "[DryRun] Would stage all changes and commit in $submoduleRel with message: $LiteMessage" -ForegroundColor Yellow
        $liteWouldCommit = $true
    }
    else {
        Invoke-Git -RepoPath $submodulePath -GitArgs @("add", "-A")
        Invoke-Git -RepoPath $submodulePath -GitArgs @("commit", "-m", $LiteMessage)
    }
}

$liteHead = Invoke-GitCapture -RepoPath $submodulePath -GitArgs @("rev-parse", "HEAD")
$liteShort = Invoke-GitCapture -RepoPath $submodulePath -GitArgs @("rev-parse", "--short", "HEAD")
$liteCurrentBranch = Invoke-GitCapture -RepoPath $submodulePath -GitArgs @("rev-parse", "--abbrev-ref", "HEAD")

Invoke-Git -RepoPath $submodulePath -GitArgs @("fetch", "origin", $liteBranch)

$hasLiteRemoteBranch = Test-GitExitCode -RepoPath $submodulePath -GitArgs @("rev-parse", "--verify", "--quiet", "origin/$liteBranch")
$liteAlreadyPushed = $hasLiteRemoteBranch -and (Test-GitExitCode -RepoPath $submodulePath -GitArgs @("merge-base", "--is-ancestor", $liteHead, "origin/$liteBranch")) -and (-not $liteWouldCommit)

if (-not $liteAlreadyPushed) {
    if ($hasLiteRemoteBranch) {
        if (-not (Test-GitExitCode -RepoPath $submodulePath -GitArgs @("merge-base", "--is-ancestor", "origin/$liteBranch", $liteHead))) {
            throw "$submoduleRel ($liteShort) has diverged from origin/$liteBranch. Pull/rebase inside $submoduleRel first."
        }
    }

    if ($DryRun) {
        $label = if ($liteWouldCommit) { "new commit on $liteShort" } else { $liteShort }
        Write-Host "[DryRun] Would push $submoduleRel ($label) to origin/$liteBranch" -ForegroundColor Yellow
    }
    else {
        Write-Host "Pushing $submoduleRel ($liteShort) to origin/$liteBranch..." -ForegroundColor Green
        if ($liteCurrentBranch -eq $liteBranch) {
            Invoke-Git -RepoPath $submodulePath -GitArgs @("push", "origin", $liteBranch)
        }
        else {
            Invoke-Git -RepoPath $submodulePath -GitArgs @("push", "origin", "${liteHead}:refs/heads/${liteBranch}")
        }
    }
}
else {
    Write-Host "$submoduleRel ($liteShort) is already on origin/$liteBranch."
}

# ---------------------------------------------------------------------------
# Step 2: Link deps/lite in wyrmpdm-full (and commit Full changes if requested)
# ---------------------------------------------------------------------------
Write-Host "==> [2/3] Linking $submoduleRel in wyrmpdm-full..." -ForegroundColor Cyan

$linkedSha = Invoke-GitCapture -RepoPath $repoRoot -GitArgs @("rev-parse", "HEAD:$submoduleRel")
$submoduleChanged = ($linkedSha -ne $liteHead) -or $liteWouldCommit
$fullWouldCommit = $false

if ($StageAllFull) {
    if ($DryRun) {
        Write-Host "[DryRun] Would stage all changes in wyrmpdm-full" -ForegroundColor Yellow
    }
    else {
        Invoke-Git -RepoPath $repoRoot -GitArgs @("add", "-A")
    }
}

$stagedFull = Invoke-GitCapture -RepoPath $repoRoot -GitArgs @("diff", "--cached", "--name-only")
$anyFullChanges = -not [string]::IsNullOrWhiteSpace((Invoke-GitCapture -RepoPath $repoRoot -GitArgs @("status", "--porcelain")))

if ($submoduleChanged) {
    $commitMsg = if (-not [string]::IsNullOrWhiteSpace($FullMessage)) {
        $FullMessage
    }
    else {
        "chore(deps): bump $submoduleRel to $liteShort"
    }

    if ($DryRun) {
        $label = if ($liteWouldCommit) { "new commit" } else { $liteShort }
        Write-Host "[DryRun] Would link $submoduleRel -> $label and commit in wyrmpdm-full: $commitMsg" -ForegroundColor Yellow
        $fullWouldCommit = $true
    }
    else {
        Invoke-Git -RepoPath $repoRoot -GitArgs @("add", $submoduleRel)
        if (-not [string]::IsNullOrWhiteSpace($FullMessage) -or $StageAllFull) {
            Invoke-Git -RepoPath $repoRoot -GitArgs @("commit", "-m", $commitMsg)
        }
        else {
            # Only commit the submodule link if user had other unrelated staged files
            Invoke-Git -RepoPath $repoRoot -GitArgs @("commit", "--only", $submoduleRel, "-m", $commitMsg)
        }
    }
}
elseif (-not [string]::IsNullOrWhiteSpace($FullMessage) -and (-not [string]::IsNullOrWhiteSpace($stagedFull) -or ($DryRun -and $StageAllFull -and $anyFullChanges))) {
    if ($DryRun) {
        Write-Host "[DryRun] Would commit staged wyrmpdm-full changes: $FullMessage" -ForegroundColor Yellow
        $fullWouldCommit = $true
    }
    else {
        Invoke-Git -RepoPath $repoRoot -GitArgs @("commit", "-m", $FullMessage)
    }
}
else {
    Write-Host "wyrmpdm-full already points to $submoduleRel ($liteShort)."
}

# ---------------------------------------------------------------------------
# Step 3: Push wyrmpdm-full
# ---------------------------------------------------------------------------
Write-Host "==> [3/3] Pushing wyrmpdm-full ($fullBranch)..." -ForegroundColor Cyan

$hasRemoteBranch = Test-GitExitCode -RepoPath $repoRoot -GitArgs @("rev-parse", "--verify", "--quiet", "origin/$fullBranch")

$aheadCount = if ($hasRemoteBranch) {
    [int](Invoke-GitCapture -RepoPath $repoRoot -GitArgs @("rev-list", "--count", "origin/$fullBranch..HEAD"))
}
else {
    1
}
if ($fullWouldCommit) {
    $aheadCount += 1
}

if ($aheadCount -gt 0) {
    if ($DryRun) {
        Write-Host "[DryRun] Would push $aheadCount commit(s) from wyrmpdm-full ($fullBranch) to origin/$fullBranch" -ForegroundColor Yellow
    }
    else {
        # Step 1 already validated/pushed deps/lite (including detached HEAD); pass --recurse-submodules=no
        # so push.recurseSubmodules=on-demand cannot fail on a detached-HEAD submodule before pre-push runs.
        if ($hasRemoteBranch) {
            Invoke-Git -RepoPath $repoRoot -GitArgs @("push", "--recurse-submodules=no", "origin", $fullBranch)
        }
        else {
            Invoke-Git -RepoPath $repoRoot -GitArgs @("push", "--recurse-submodules=no", "-u", "origin", $fullBranch)
        }
    }
}
else {
    Write-Host "wyrmpdm-full ($fullBranch) is already up to date with origin/$fullBranch."
}

Write-Host "Done." -ForegroundColor Green
