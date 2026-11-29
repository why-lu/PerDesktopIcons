# PerDesktopIcons one-click push
# Usage: powershell -ExecutionPolicy Bypass -File D:\Projects\PerDesktopIcons\push.ps1
# Note: GitHub access from this machine intermittently returns 502, so retry up to 15 times.
#       SSL backend and HTTP version are already set in repo-level .git/config.

$ErrorActionPreference = 'SilentlyContinue'
$maxRetry = 15
$success = $false

# Make sure git runs in the repo directory even when launched from elsewhere.
$repoDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $repoDir

# PowerShell PATH does not include PortableGit; use the absolute path.
$gitExe = 'C:\Users\LENOVO\AppData\Local\Programs\WorkBuddy\resources\vendor\PortableGit\mingw64\bin\git.exe'
if (-not (Test-Path $gitExe)) {
    $gitExe = 'git'
}

Write-Host "Pushing to GitHub from $repoDir ..."
for ($i = 1; $i -le $maxRetry; $i++) {
    $output = & $gitExe push origin main 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0) {
        Write-Host "Push OK (attempt $i)"
        Write-Host $output.Trim()
        $success = $true
        break
    }
    Write-Host "Attempt $i failed, retry in 2s..."
    Start-Sleep -Seconds 2
}

if (-not $success) {
    Write-Host "Push failed after $maxRetry attempts. Check network and retry."
    exit 1
}
