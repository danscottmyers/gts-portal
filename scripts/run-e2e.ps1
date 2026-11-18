# run-e2e.ps1 — orchestrate the Playwright E2E suite against the live stack.
#
# The E2E suite (frontend/e2e, playwright.config.ts) assumes a RUNNING
# stack: this script starts whatever is missing, runs the suite, and stops
# the processes IT started (a compose stack that was already up stays up —
# it is the standing dev environment).
#
# Usage (from anywhere):
#   pwsh scripts/run-e2e.ps1                     # full matrix
#   pwsh scripts/run-e2e.ps1 -- --project=desktop-chromium
#   pwsh scripts/run-e2e.ps1 -- --headed --grep "role admin"
# (everything after -- goes to `npx playwright test` verbatim)
#
# Steps:
#   1. compose stack: `docker compose up -d` when not already running,
#      then wait for Keycloak's discovery endpoint.
#   2. API: `dotnet run --project backend/src/Portal.Api` when :5000 is
#      not listening (launch profile "http" — Development environment).
#   3. frontend: `npm run dev` when :5173 is not listening.
#   4. `npx playwright test <args>` in frontend/.
#   5. stop the API/frontend processes this script started; `docker compose
#      down` only if this script started the stack.
#
# Workstation PATH gotchas (Rancher Desktop / dotnet not inherited) are
# handled below the same way the README documents them.
#
# Interrupt semantics: Ctrl+C is safe - the finally blocks run and stop
# ONLY what this script started. A HARD terminal kill (window closed,
# machine sleep) leaves its servers orphaned, and the NEXT run's port
# probes (Test-PortListening) will then adopt whatever answers on :5000 /
# :5173 as "already listening - reusing it" - including a stale build.
# If a run misbehaves right after a hard kill, free the ports first
# (node.exe / dotnet.exe via Task Manager) so the probes start fresh.

param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$PlaywrightArgs
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$frontendDir = Join-Path $repoRoot 'frontend'
$logDir = Join-Path $env:TEMP 'gts-portal-e2e'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

function Test-PortListening([int]$Port) {
    # Try BOTH stacks: Vite's default host is `localhost`, which on this
    # workstation answers on ::1 only - 127.0.0.1 is refused while the
    # server is perfectly reachable (observed 2026-11-18).
    foreach ($target in @('127.0.0.1', '::1')) {
        $client = New-Object System.Net.Sockets.TcpClient
        try {
            $task = $client.ConnectAsync($target, $Port)
            if ($task.Wait(1000) -and $client.Connected) { return $true }
        } catch {
            # fall through to the next target
        } finally {
            $client.Dispose()
        }
    }
    return $false
}

function Wait-ForHttp([string]$Url, [int]$TimeoutSeconds, [string]$What) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            # ANY response counts (401 envelope included) — up is up.
            Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 5 | Out-Null
            Write-Host "$What is answering at $Url"
            return
        } catch {
            $status = $_.Exception.Response.StatusCode.value__
            if ($status) {
                Write-Host "$What is answering at $Url (HTTP $status)"
                return
            }
            Start-Sleep -Seconds 2
        }
    }
    throw "$What did not answer at $Url within ${TimeoutSeconds}s"
}

# --- PATH repair for this workstation's non-inherited tools ----------------
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    $rd = "$env:LOCALAPPDATA\Programs\Rancher Desktop\resources\resources\win32\bin"
    if (Test-Path $rd) {
        $env:Path = "$rd;$rd\..\docker-cli-plugins;$env:Path"
    }
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    $env:Path = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:Path"
}

$startedCompose = $false
$apiProcess = $null
$viteProcess = $null
$script:code = 1

try {
    # --- 1. compose stack ---------------------------------------------------
    $dbUp = (docker compose -f (Join-Path $repoRoot 'docker-compose.yml') ps --status running -q 2>$null)
    if (-not $dbUp) {
        Write-Host 'compose stack is down - starting it (docker compose up -d)...'
        Push-Location $repoRoot
        try { docker compose up -d; if ($LASTEXITCODE -ne 0) { throw 'docker compose up -d failed' } } finally { Pop-Location }
        $startedCompose = $true
    } else {
        Write-Host 'compose stack already running.'
    }

    Wait-ForHttp -Url 'http://localhost:8080/realms/gts-portal-dev/.well-known/openid-configuration' `
        -TimeoutSeconds 120 -What 'Keycloak'

    # --- 2. API -------------------------------------------------------------
    if (Test-PortListening 5000) {
        Write-Host 'API already listening on :5000 - reusing it.'
    } else {
        Write-Host 'starting the API (dotnet run, launch profile http)...'
        $apiLog = Join-Path $logDir 'api.log'
        $apiProcess = Start-Process -FilePath 'dotnet' `
            -ArgumentList @('run', '--project', 'backend/src/Portal.Api', '--launch-profile', 'http') `
            -WorkingDirectory $repoRoot -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput $apiLog -RedirectStandardError (Join-Path $logDir 'api.err.log')
        Wait-ForHttp -Url 'http://localhost:5000/api/v1/subapps' -TimeoutSeconds 120 -What 'API'
    }

    # --- 3. frontend dev server ---------------------------------------------
    if (Test-PortListening 5173) {
        Write-Host 'Vite already listening on :5173 - reusing it.'
    } else {
        Write-Host 'starting the frontend (npm run dev)...'
        $viteLog = Join-Path $logDir 'vite.log'
        $viteProcess = Start-Process -FilePath 'npm.cmd' -ArgumentList @('run', 'dev') `
            -WorkingDirectory $frontendDir -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput $viteLog -RedirectStandardError (Join-Path $logDir 'vite.err.log')
        $deadline = (Get-Date).AddSeconds(120)
        while (-not (Test-PortListening 5173) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 2
        }
        if (-not (Test-PortListening 5173)) { throw 'Vite did not listen on :5173 within 120s' }
    }

    # --- 4. the suite ---------------------------------------------------------
    Push-Location $frontendDir
    try {
        Write-Host 'running Playwright...'
        npx playwright test @PlaywrightArgs
        $script:code = $LASTEXITCODE
    } finally {
        Pop-Location
    }} finally {
    # --- 5. tear down ONLY what this script started --------------------------
    foreach ($p in @($apiProcess, $viteProcess)) {
        if ($p -and -not $p.HasExited) {
            # /T kills the process TREE (npm.cmd -> node -> vite/dotnet).
            taskkill /PID $p.Id /T /F 2>$null | Out-Null
        }
    }
    if ($startedCompose) {
        Write-Host 'stopping the compose stack this script started...'
        Push-Location $repoRoot
        try { docker compose down; } finally { Pop-Location }
    }
}

if ($script:code -ne 0) {
    Write-Host "Playwright exited with $script:code. Logs (if this script started servers): $logDir"
}
exit $script:code
