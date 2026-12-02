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
    # Dual-stack wait: Vite binds ::1 (IPv6) only on this workstation, and
    # Windows PowerShell 5.1's HTTP stack does NOT fall back from IPv4 to
    # IPv6 (observed 2026-12-01: Vite ready on localhost:5173 while the
    # probe kept failing to the 120s deadline). Probe the IPv6 literal form
    # as a fallback whenever the URL uses "localhost".
    $candidates = @($Url)
    if ($Url -match 'localhost') { $candidates += ($Url -replace 'localhost', '[::1]') }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($candidate in $candidates) {
            try {
                # ANY response counts (401 envelope included) - up is up.
                Invoke-WebRequest -Uri $candidate -UseBasicParsing -TimeoutSec 5 | Out-Null
                Write-Host "$What is answering at $candidate"
                return
            } catch {
                $status = $_.Exception.Response.StatusCode.value__
                if ($status) {
                    Write-Host "$What is answering at $candidate (HTTP $status)"
                    return
                }
            }
        }
        Start-Sleep -Seconds 2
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
# dotnet: a PATH hit is NOT proof of a usable SDK. This workstation can carry
# C:\Program Files\dotnet\dotnet.exe with NO SDKs installed, which passes
# Get-Command and then fails `dotnet run` with "No .NET SDKs were found"
# (observed 2026-12-01: the API never came up and the run died silently).
# The documented workstation SDK lives in LOCALAPPDATA - prefer it whenever
# it exists, exactly as the README's gotcha note says.
if (Test-Path "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe") {
    $env:Path = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:Path"
} elseif (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    # Nothing to repair; dotnet's own error will surface if it is missing.
}

function Start-HeldProcess {
    # Start a long-lived child with an OPEN stdin that THIS script holds for
    # its whole lifetime. WHY: the Vite dev server exits when its stdin
    # reaches EOF (vite's own stdin watcher), so a non-interactive host -
    # a CI step, an agent harness, `Start-Process` with no console - hands
    # the child a closed stdin and the dev server dies silently MID-SUITE
    # (observed 2026-12-01: 12 tests passed, then 26 'Could not connect'
    # failures after Vite vanished; interactive terminal runs never hit it
    # because the console's stdin never closes). Draining stdout/stderr to
    # the same log files `Start-Process` used keeps the debugging surface.
    param(
        [string]$FilePath,
        [string[]]$ArgumentList,
        [string]$WorkingDirectory,
        [string]$StdoutLog,
        [string]$StderrLog
    )

    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $FilePath
    # 5.1 compatibility: Windows PowerShell runs on .NET Framework, where
    # ProcessStartInfo has NO ArgumentList (added in .NET Core 2.1). Under
    # 5.1, $psi.ArgumentList is $null and .Add() throws "cannot call a
    # method on a null-valued expression" (observed 2026-12-01). Join into
    # .Arguments there; the argument shapes this script uses (cmd /c npm,
    # dotnet run) carry no embedded quotes.
    if ($null -ne $psi.ArgumentList) {
        foreach ($argument in $ArgumentList) { [void]$psi.ArgumentList.Add($argument) }
    } else {
        $psi.Arguments = ($ArgumentList | ForEach-Object {
            if ($_ -match '\s') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
        }) -join ' '
    }
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $psi
    [void]$process.Start()

    # Drain the output pipes line-by-line into the log files (an undrained
    # full pipe would block the child) - same files Start-Process wrote.
    $outHandler = [System.Diagnostics.DataReceivedEventHandler] {
        param($sender, $eventArgs)
        if ($null -ne $eventArgs.Data) {
            Add-Content -Path $StdoutLog -Value $eventArgs.Data -ErrorAction SilentlyContinue
        }
    }
    $errHandler = [System.Diagnostics.DataReceivedEventHandler] {
        param($sender, $eventArgs)
        if ($null -ne $eventArgs.Data) {
            Add-Content -Path $StderrLog -Value $eventArgs.Data -ErrorAction SilentlyContinue
        }
    }
    $process.add_OutputDataReceived($outHandler)
    $process.add_ErrorDataReceived($errHandler)
    [void]$process.BeginOutputReadLine()
    [void]$process.BeginErrorReadLine()

    # Hold the stdin StreamWriter in script scope for the script's lifetime:
    # if it were finalized, the pipe would close and Vite would see EOF.
    $script:heldStdin = $process.StandardInput

    return $process
}

function Stop-HeldProcess {
    param($Process)
    if ($Process -and -not $Process.HasExited) {
        # Kill the whole tree (cmd.exe -> npm -> node -> vite/dotnet), the
        # same thing the previous taskkill /T did.
        try { $Process.Kill($true) | Out-Null } catch { }
    }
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
        $apiProcess = Start-HeldProcess -FilePath 'dotnet' `
            -ArgumentList @('run', '--project', 'backend/src/Portal.Api', '--launch-profile', 'http') `
            -WorkingDirectory $repoRoot `
            -StdoutLog $apiLog -StderrLog (Join-Path $logDir 'api.err.log')
        Wait-ForHttp -Url 'http://localhost:5000/api/v1/subapps' -TimeoutSeconds 120 -What 'API'
    }

    # --- 3. frontend dev server ---------------------------------------------
    if (Test-PortListening 5173) {
        Write-Host 'Vite already listening on :5173 - reusing it.'
    } else {
        Write-Host 'starting the frontend (npm run dev)...'
        $viteLog = Join-Path $logDir 'vite.log'
        # cmd /c npm: .cmd files are shell scripts; going through cmd keeps
        # the stdin chain (held open above) flowing down to node/vite.
        $viteProcess = Start-HeldProcess -FilePath "$env:COMSPEC" `
            -ArgumentList @('/c', 'npm run dev') `
            -WorkingDirectory $frontendDir `
            -StdoutLog $viteLog -StderrLog (Join-Path $logDir 'vite.err.log')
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
    Stop-HeldProcess -Process $apiProcess
    Stop-HeldProcess -Process $viteProcess
    $script:heldStdin = $null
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
