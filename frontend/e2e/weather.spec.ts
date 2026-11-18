import { expect, test } from '@playwright/test';
import { BENTONVILLE, checkA11y, signIn } from './helpers';

/**
 * The Weather sub-app end to end — the geolocation path (browser-level
 * mock driving the app's real `useGeolocation` seam) and the search
 * fallback path, against the REAL backend and its REAL NWS/Census
 * upstreams. This is the suite that proves the full stack: SPA → Keycloak
 * token → API → Postgres roles → NWS feed.
 */

const grantedGeo = {
  geolocation: BENTONVILLE,
  permissions: ['geolocation'],
};

test.describe('weather report via the mocked browser geolocation', () => {
  test.use(grantedGeo);

  test('"Use my location" renders the live report', async ({ page }, testInfo) => {
    await signIn(page);

    await page.getByTestId('subapp-card-weather').click();
    await expect(page.getByRole('heading', { name: 'Weather', exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Use my location' })).toBeVisible();

    await page.getByRole('button', { name: 'Use my location' }).click();

    // The report: the heading becomes the geocoded location label, the
    // hero carries a temperature, the "As of" marker stamps the feed
    // instant, and the hourly strip has periods.
    await expect(page.getByRole('heading', { level: 1 })).toContainText('Bentonville');
    await expect(page.locator('.ads-weather-hero__temp')).toHaveText(/\d+°F/);
    await expect(page.getByTestId('weather-as-of')).toContainText('As of');
    await expect(page.locator('.ads-hourly__item').first()).toBeVisible();
    await expect(page.getByLabel("Today's forecast")).toBeVisible();

    await checkA11y(page, 'weather-report', testInfo);
  });
});

test.describe('weather search fallback (geolocation denied)', () => {
  // No geolocation permission granted: Chromium and WebKit deny the
  // position request outright — the same shape a real denial produces.
  //
  // Firefox needs help: with nothing granted its geolocation prompt PENDS
  // inside the headless run (no deny API in Playwright for Firefox), so
  // getCurrentPosition never resolves and the page hangs in `locating`.
  // For that engine the denial is forced through the same seam the app
  // reads (`navigator.geolocation`, read at call time) with a stub whose
  // error callback carries PERMISSION_DENIED.
  test.beforeEach(async ({ page }, testInfo) => {
    if (testInfo.project.name.includes('firefox')) {
      await page.addInitScript(() => {
        const denied: Geolocation = {
          getCurrentPosition: (_success, error) =>
            error?.({
              code: 1,
              message: 'permission denied (e2e mock)',
              PERMISSION_DENIED: 1,
              POSITION_UNAVAILABLE: 2,
              TIMEOUT: 3,
            }),
          watchPosition: () => {
            throw new Error('not used by the app under test');
          },
          clearWatch: () => {},
        };
        Object.defineProperty(navigator, 'geolocation', {
          configurable: true,
          value: denied,
        });
      });
    }
  });

  test('a denial lands in search; the picked address renders the report', async ({ page }, testInfo) => {
    await signIn(page);

    await page.getByTestId('subapp-card-weather').click();
    await page.getByRole('button', { name: 'Use my location' }).click();

    // Denial is never a dead end: the note routes the user into search.
    await expect(page.getByTestId('weather-search-note')).toContainText(
      /declined/i,
    );
    await expect(page.getByRole('combobox', { name: 'Search for a location' })).toBeVisible();

    // The Census onelineaddress geocoder matches STREET addresses only —
    // a bare city name is the no-results state, not a crash (observed
    // against the live geocoder; recorded in the decision log).
    const input = page.getByRole('combobox', { name: 'Search for a location' });
    await input.fill('Bentonville');
    await expect(page.locator('[role=status]').filter({ hasText: 'No matching locations' }))
      .toBeVisible();

    await input.fill('1400 SE Walton Blvd, Bentonville, AR');
    await page.getByRole('option').first().click();

    await expect(page.locator('.ads-weather-hero__temp')).toHaveText(/\d+°F/);
    await expect(page.getByTestId('weather-as-of')).toContainText('As of');
    await expect(page.locator('.ads-hourly__item').first()).toBeVisible();

    await checkA11y(page, 'weather-report-search', testInfo);
  });
});
