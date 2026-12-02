# run-lighthouse.ps1 - build the production bundle with the OIDC config
# baked in, then run Lighthouse CI's assertions against the static dist.
#
# WHY the env vars: `vite build` runs in production mode and loads
# .env.production/.env - NOT the committed .env.development. Since the
# runtime-config change (decision log 2026-12-01) the SPA resolves its OIDC
# authority/client id from the public /api/v1/config endpoint at RUNTIME,
# with the VITE_* values as the FALLBACK for exactly this static-serving
# case: under `vite preview` the /config fetch fails (no API running), the
# env fallback decides, and the measured surface stays the honest signed-out
# shell. Without the env values the app would boot into the config-error
# surface (a build no longer crashes - it just has nothing to sign in
# against). The values are the committed dev defaults (non-secrets, see
# frontend/.env.development); CI sets the same two on its build step.
#
# The measured surface is the app's honest static shape: the signed-out
# shell (sign-in overlay) - the auth gate is the whole page.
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
