<#
.SYNOPSIS
    Runs "git pull" in each folder given, for FastFind's right-click menu.

.DESCRIPTION
    FastFind right-click action (Settings > Right-click actions):
        Name:       Git Pull...
        Applies to: folder
        Program:    powershell.exe
        Arguments:  -NoProfile -ExecutionPolicy Bypass -File "<this file>" {paths}

    A folder anywhere inside a repository pulls that repository. A folder that is not in one is reported and skipped.
    The window stays open at the end so the result can be read.
#>
param([Parameter(ValueFromRemainingArguments)][string[]]$Paths)

$Host.UI.RawUI.WindowTitle = 'Git Pull'

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    Write-Host 'git was not found. Install Git for Windows, or add it to PATH.' -ForegroundColor Red
    Read-Host 'Press Enter to close' | Out-Null
    exit 1
}

$failed = 0
$seen = @{}
foreach ($path in $Paths) {
    $root = git -C $path rev-parse --show-toplevel 2>$null
    if ($LASTEXITCODE -ne 0) {
        Write-Host "`n$path" -ForegroundColor Yellow
        Write-Host '  Not in a git repository; skipped.' -ForegroundColor DarkGray
        continue
    }
    # Two selected folders in the same repository pull it once.
    $root = [IO.Path]::GetFullPath($root)
    if ($seen.ContainsKey($root)) { continue }
    $seen[$root] = $true

    $branch = git -C $root branch --show-current
    Write-Host "`n$root" -ForegroundColor Cyan -NoNewline
    Write-Host "  [$branch]" -ForegroundColor DarkGray
    git -C $root pull
    if ($LASTEXITCODE -ne 0) {
        $failed++
        Write-Host '  Pull failed.' -ForegroundColor Red
    }
}

Write-Host ''
if ($seen.Count -eq 0) { Write-Host 'Nothing to pull.' -ForegroundColor Yellow }
elseif ($failed -eq 0) { Write-Host 'Done.' -ForegroundColor Green }
else { Write-Host "$failed of $($seen.Count) failed." -ForegroundColor Red }
Read-Host 'Press Enter to close' | Out-Null
