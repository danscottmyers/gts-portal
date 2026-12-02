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
    # server is perfectly reachable (observed 2026-11-18). The client is
    # built with the TARGET's address family because a DEFAULT TcpClient
    # under .NET Framework (Windows PowerShell 5.1) is IPv4-only and can
    # NEVER connect an IPv6 literal: the 2026-12-02 5.1 full-matrix run sat
    # out its whole 120s Vite wait while vite.log showed the banner and
    # live HMR reloads (probed: default client False, family-explicit True
    # against a live ::1 listener). .NET Core (pwsh) picks the family by
    # itself, which is why the original probe only ever failed on 5.1.
    foreach ($target in @('127.0.0.1', '::1')) {
        $family = [System.Net.Sockets.AddressFamily]::InterNetwork
        if ($target -match ':') { $family = [System.Net.Sockets.AddressFamily]::InterNetworkV6 }
        $client = New-Object System.Net.Sockets.TcpClient($family)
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
# it exists, exactly as the README's gotcha note says. Nothing is repaired
# otherwise; dotnet's own error will surface if it is missing.
if (Test-Path "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe") {
    $env:Path = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:Path"
}

function ConvertTo-ProcessArgument([string]$Value) {
    # Quoting rule for pieces of the raw cmd command line: quote only when
    # the value carries whitespace, and escape embedded double quotes the
    # way .NET Core's ArgumentList would. Nothing this script passes needs
    # either half today - the rule is written down so a future argument
    # that grows spaces cannot silently change how cmd sees the line.
    # Consumer note: the string feeds cmd.exe, NOT the CRT - cmd applies no
    # CRT backslash rules and expands %VAR% and treats ^/& specially, so a
    # future argument carrying spaces AND %/^/& needs cmd-level escaping,
    # not this helper. What keeps the space-containing repo path OUT of the
    # command line is -WorkingDirectory (the load-bearing design), not this
    # function.
    if ($Value -match '\s') { '"' + ($Value -replace '"', '\"') + '"' } else { $Value }
}

function Start-HeldProcess {
    # Start a long-lived child with an OPEN stdin that THIS script holds for
    # its whole lifetime. WHY: the Vite dev server exits when its stdin
    # reaches EOF (vite's own stdin watcher), so a non-interactive host -
    # a CI step, an agent harness, `Start-Process` with no console - hands
    # the child a closed stdin and the dev server dies silently MID-SUITE
    # (observed 2026-12-01: 12 tests passed, then 26 'Could not connect'
    # failures after Vite vanished; interactive terminal runs never hit it
    # because the console's stdin never closes).
    #
    # The child is ALWAYS run through `cmd /d /c`, and its output is
    # captured by CMD-LEVEL REDIRECTION ("> <log> 2>&1" appended to the
    # command), not by .NET streams. The first cut drained
    # RedirectStandardOutput/Error pipes with
    # [System.Diagnostics.DataReceivedEventHandler] scriptblocks - but .NET
    # raises those delegates on THREADPOOL threads, which carry no
    # PowerShell runspace, so the first line of child output threw "There
    # is no Runspace available to run scripts in this thread" and the
    # unhandled exception killed the whole harness (0xE0434352) before
    # Playwright ever started (reproduced deterministically under
    # pwsh -NoProfile -File, fixed 2026-12-02). RedirectStandardOutput/Error
    # therefore stay $false - no .NET pipes exist at all - and cmd owns the
    # log file handle as ordinary file redirection, identical on Windows
    # PowerShell 5.1 and PowerShell 7.
    #
    # The whole invocation is one raw .Arguments string: that is the form
    # ProcessStartInfo supports on BOTH hosts (.NET Framework has no
    # ArgumentList, which is what the 2026-12-01 fallback branch worked
    # around - with every child now a single cmd line there is nothing
    # left to fall back from, so that branch retired with this redesign;
    # the dual-stack Wait-ForHttp patch is untouched). Because no argument
    # joiner escapes this string, quoting the log path here is safe
    # (probed on both hosts 2026-12-02); the log dir lives under $env:TEMP.
    param(
        [string]$FilePath,
        [string[]]$ArgumentList,
        [string]$WorkingDirectory,
        [string]$OutputLog
    )

    $rawCommand = (@($FilePath) + $ArgumentList |
        ForEach-Object { ConvertTo-ProcessArgument $_ }) -join ' '

    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $env:COMSPEC
    $psi.Arguments = "/d /c $rawCommand > `"$OutputLog`" 2>&1"
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true    # THE held stdin (see above)
    $psi.RedirectStandardOutput = $false  # cmd-level redirection instead
    $psi.RedirectStandardError = $false   # (2>&1 merges stderr into the log)

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $psi
    [void]$process.Start()

    # Hold the stdin StreamWriters in script scope for the script's
    # lifetime: if one were finalized, its pipe would close and Vite would
    # see EOF. Both children are held (an array) so starting the second
    # cannot drop the first one's StreamWriter to the finalizer.
    $script:heldStdins = @($script:heldStdins) + $process.StandardInput

    return $process
}

function Stop-HeldProcess {
    param($Process)
    if ($Process -and -not $Process.HasExited) {
        # Kill the whole tree (cmd.exe -> npm -> node -> vite, and
        # cmd.exe -> dotnet run -> Portal.Api): with cmd in the chain for
        # both children the kill reaches the real servers.
        # Kill(entireProcessTree) is .NET Core 3.0+ ONLY - on Windows
        # PowerShell 5.1 (.NET Framework) it throws "Cannot find an
        # overload for Kill and the argument count: 1" (probed 2026-12-02)
        # and the old empty catch silently leaked the whole tree on every
        # 5.1 run, so fall back to the taskkill /T /F this replaced.
        try {
            $Process.Kill($true) | Out-Null
        } catch {
            taskkill /PID $Process.Id /T /F 2>$null | Out-Null
        }
    }
}

function Stop-StragglerListener([int]$Port) {
    # A tree kill walks live parent PIDs, and the cmd -> node(npm) ->
    # cmd -> node(vite) chain has been observed to shed its leaf mid-kill
    # (2026-12-02: a pwsh 7 run's Kill($true) took the API tree but left
    # Vite's node listening on :5173). Kill the port's OWNER directly so
    # teardown never leaves a started server behind.
    Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty OwningProcess -Unique |
        ForEach-Object { try { Stop-Process -Id $_ -Force -ErrorAction Stop } catch { } }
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
            -OutputLog $apiLog
        Wait-ForHttp -Url 'http://localhost:5000/api/v1/subapps' -TimeoutSeconds 120 -What 'API'
    }

    # --- 3. frontend dev server ---------------------------------------------
    if (Test-PortListening 5173) {
        Write-Host 'Vite already listening on :5173 - reusing it.'
    } else {
        Write-Host 'starting the frontend (npm run dev)...'
        $viteLog = Join-Path $logDir 'vite.log'
        # npm is a .cmd shim: Start-HeldProcess runs the child through cmd,
        # which both resolves it and keeps the held stdin chain flowing
        # down to node/vite.
        $viteProcess = Start-HeldProcess -FilePath 'npm' `
            -ArgumentList @('run', 'dev') `
            -WorkingDirectory $frontendDir `
            -OutputLog $viteLog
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
    }
} finally {
    # --- 5. tear down ONLY what this script started --------------------------
    Stop-HeldProcess -Process $apiProcess
    Stop-HeldProcess -Process $viteProcess
    $script:heldStdins = @()
    # The straggler sweep is GUARDED by the started-here variables: a server
    # this script merely ADOPTED (reused) must never be killed.
    Start-Sleep -Seconds 2   # give the tree kills a moment to land
    if ($apiProcess) { Stop-StragglerListener -Port 5000 }
    if ($viteProcess) { Stop-StragglerListener -Port 5173 }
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
