# run-lighthouse.ps1 — build the production bundle with the OIDC config
# baked in, then run Lighthouse CI's assertions against the static dist.
#
# WHY the env vars: `vite build` runs in production mode and loads
# .env.production/.env — NOT the committed .env.development. Without the
# two OIDC values the built app hits lib/oidc's loud-guard throw at boot
# and renders NOTHING, and Lighthouse would measure a blank page. The
# values are the committed dev defaults (non-secrets, see
# frontend/.env.development); CI sets the same two on its build step.
#
# The measured surface is the app's honest static shape: the signed-out
# shell (sign-in overlay) — the app boots with no backend and fires no
# API call (pinned by app/__tests__/App.test.tsx), so the auth gate is
# the whole page.
#
# Usage (from anywhere): pwsh scripts/run-lighthouse.ps1
# Scores are asserted per frontend/lighthouserc.json (>=90 in
# performance/accessibility/best-practices, blocking).

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$frontendDir = Join-Path $repoRoot 'frontend'

if (-not (Get-Command node -ErrorAction SilentlyContinue)) {
    throw 'node is not on PATH - install Node 24 or fix your PATH first.'
}

$env:VITE_OIDC_AUTHORITY = 'http://localhost:8080/realms/gts-portal-dev'
$env:VITE_OIDC_CLIENT_ID = 'gts-portal'

Write-Host 'building the frontend (production, OIDC env baked in)...'
Push-Location $frontendDir
try {
    npm run build
    if ($LASTEXITCODE -ne 0) { throw 'npm run build failed' }

    Write-Host 'running Lighthouse CI (3 runs, mobile emulation)...'
    npx lhci autorun
    if ($LASTEXITCODE -ne 0) { throw "lhci autorun failed with $LASTEXITCODE" }
} finally {
    Pop-Location
}
