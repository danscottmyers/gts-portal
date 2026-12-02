import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      // Portal API host (backend/src/Portal.Api http profile binds
      // http://localhost:5000 — see backend launchSettings.json).
      '/api': {
        target: 'http://localhost:5000',
        changeOrigin: true,
      },
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: './src/test/setup.ts',
    include: ['src/**/*.{test,spec}.{ts,tsx}'],
    coverage: {
      // Measure ALL app source — unexecuted files show their real 0% (the
      // include set below is what makes that happen in vitest 5; there is
      // no separate `all` switch anymore). (Verified locally: the v8 and
      // istanbul providers produce identical aggregates here; v8 is kept
      // for speed. NOTE for future readers: the text reporter HIDES files
      // that are 100% on every metric (skipFull), so a file missing from
      // the table may be perfect, not dropped — check the JSON or the
      // summary line.)
      provider: 'v8',
      include: ['src/**/*.{ts,tsx}'],
      // Test infrastructure only. main.tsx is the createRoot bootstrap (no
      // logic to measure); routes.tsx/App.tsx/oidc.ts stay IN and are covered
      // by App.test.tsx / oidc.test.ts.
      exclude: ['src/**/*.test.{ts,tsx}', 'src/test/**', 'src/main.tsx', 'src/vite-env.d.ts'],
      // text prints the per-file table into the CI log; html is uploaded as
      // the PR coverage artifact.
      reporter: ['text', 'html'],
      // docs/design.md §10 floors (Ashley testing standards v2.0.0):
      // 80% statements/lines/functions, 75% branches. A failing threshold
      // exits non-zero, which is what gates the CI frontend job.
      thresholds: {
        statements: 80,
        branches: 75,
        functions: 80,
        lines: 80,
      },
    },
    // Vitest runs in mode 'test' and does NOT read .env.development; mirror
    // the dev values so the OIDC env FALLBACK behaves under test the same
    // way it does under `vite dev`. Precedence (lib/oidc.ts): the runtime
    // /api/v1/config endpoint wins; these env values are the fallback the
    // boot uses when the endpoint is unreachable (as in jsdom, where the
    // relative fetch fails) — production builds require NEITHER at build
    // time, because the runtime config is what serves every environment.
    env: {
      VITE_OIDC_AUTHORITY: 'http://localhost:8080/realms/gts-portal-dev',
      VITE_OIDC_CLIENT_ID: 'gts-portal',
    },
  },
})
