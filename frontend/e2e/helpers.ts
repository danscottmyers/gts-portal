import type { Page, TestInfo } from '@playwright/test';
import { expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';

/**
 * Shared E2E helpers for the GTS Portal specs.
 *
 * The suite runs against the REAL stack — real Keycloak (PKCE in the
 * visible page), real API, real NWS/Census upstreams — so the helpers
 * model user journeys, not network stubs. The one seam the browser mocks
 * is geolocation (Playwright's context-level mock drives the app's
 * `useGeolocation`, which reads `navigator.geolocation` at call time).
 */

export const DEV_ADMIN = { username: 'dev-admin', password: 'dev-password' } as const;

/** Bentonville town square — the mocked "current location" the geolocation
    projects grant. Lives here so specs and the config share one value. */
export const BENTONVILLE = { latitude: 36.3525, longitude: -94.2188 };

/**
 * The full sign-in journey: portal → sign-in overlay → Keycloak login
 * page → PKCE callback → back on the portal, authenticated.
 *
 * Locators use the Keycloak theme's standard element ids (`#username`,
 * `#password`) with the accessible-name forms as first choice, per the
 * task brief (the dev realm is the only realm this suite ever touches).
 */
export async function signIn(page: Page, user = DEV_ADMIN): Promise<void> {
  await page.goto('/');

  // The portal's sign-in overlay (the shell renders it while signed out).
  const signInButton = page.getByRole('button', { name: 'Sign in' });
  await expect(signInButton).toBeVisible();
  await signInButton.click();

  // Keycloak's login page (redirect, not popup — the URL leaves the origin).
  // The image is pinned (26.8.2, compose) and the theme's element ids are
  // stable (`username` / `password`); the label text varies between theme
  // versions ("Username or email") and its "Show password" toggle shares the
  // substring, so the ids are the robust locator here.
  await page.waitForURL(/realms\/gts-portal-dev\/protocol\/openid-connect\/auth/);
  await page.locator('#username').fill(user.username);
  await page.locator('#password').fill(user.password);
  await page.getByRole('button', { name: /sign in/i }).click();

  // The callback completes and the app lands back on the portal. The
  // shell then renders chrome over whatever screen was requested.
  await page.waitForURL(/\/callback/);
  await expect(page.getByTestId('portal-navbar')).toBeVisible({ timeout: 20_000 });
}

/**
 * Runs axe against the page's current DOM and enforces the iteration-one
 * policy: ZERO critical violations. Any critical violation fails with the
 * rule id, impact and selectors in the message. All violations (any
 * impact) are attached to the test report as JSON, so non-critical debt
 * is visible without failing.
 *
 * Scans only the WCAG 2.x A/AA rules (the runbook's scan level); the
 * best-practice tag set is deliberately left out for iteration one
 * (recorded in the decision log) so the gate means exactly what design
 * §10 means by "accessibility": WCAG A/AA criticals.
 */
export async function checkA11y(page: Page, label: string, info: TestInfo): Promise<void> {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
    .analyze();

  const critical = results.violations.filter((v) => v.impact === 'critical');

  await info.attach(`axe-${label}`, {
    body: JSON.stringify(
      results.violations.map((v) => ({
        id: v.id,
        impact: v.impact,
        help: v.help,
        nodes: v.nodes.map((n) => n.target),
      })),
      null,
      2,
    ),
    contentType: 'application/json',
  });

  if (critical.length > 0) {
    const details = critical
      .map(
        (v) =>
          `  ${v.id} — ${v.help}\n    nodes: ${v.nodes
            .map((n) => JSON.stringify(n.target))
            .join(', ')}`,
      )
      .join('\n');
    throw new Error(
      `CRITICAL accessibility violations on "${label}" (${critical.length}):\n${details}`,
    );
  }
}

/** Grant/revoke target whose row the Role Admin spec asserts on. Unique
    PER PROJECT so two projects running concurrently can never race the
    same `user_sub_app_roles` row (the unique-index PUT race the
    real-Postgres suite pinned). */
export function e2eGrantSub(projectName: string): string {
  return `e2e-${projectName}-sub`;
}

/**
 * Navigates via the app bar's nav link, opening the mobile hamburger
 * first when the shell is at a phone viewport (the links are hidden
 * behind the toggle below 768px). Desktop clicks the link directly.
 */
export async function navigateViaNav(page: Page, linkName: RegExp): Promise<void> {
  const toggle = page.getByTestId('navbar-toggle');
  if (await toggle.isVisible()) {
    await toggle.click();
  }
  // Scope INSIDE the app bar: a Home card can carry the same name as a nav
  // link (the Weather card vs the Weather nav link) — the role link alone
  // is ambiguous there.
  await page.getByTestId('portal-navbar').getByRole('link', { name: linkName }).click();
}
