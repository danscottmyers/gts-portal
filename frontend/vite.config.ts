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
    // Vitest runs in mode 'test' and does NOT read .env.development; mirror
    // the dev values so modules that read import.meta.env at load time
    // (lib/oidc.ts) behave under test the same way they do under `vite dev`.
    env: {
      VITE_OIDC_AUTHORITY: 'http://localhost:8080/realms/gts-portal-dev',
      VITE_OIDC_CLIENT_ID: 'gts-portal',
    },
  },
})
