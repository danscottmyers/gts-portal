import { expect, test } from '@playwright/test';
import { checkA11y, signIn } from './helpers';

/**
 * Portal shell surfaces: the signed-out gate, the signed-in Home ("My
 * Apps"), the unknown-route 404, and the shell's responsive behavior —
 * the surfaces every user touches before any sub-app.
 */

test.describe('signed out', () => {
  test('the portal boots to the sign-in overlay, not chrome', async ({ page }) => {
    await page.goto('/');

    await expect(page.getByRole('heading', { name: 'Sign in required' })).toBeVisible();
    await expect(page.getByText('You need to sign in to access the portal.')).toBeVisible();

    // The shell renders INSTEAD of the Outlet while unauthenticated — no
    // app bar, and therefore no screen that could fire an unauthorized
    // fetch (the Task 10 contract, now proven in a real browser).
    await expect(page.getByTestId('portal-navbar')).toHaveCount(0);
  });
});

test.describe('signed in (dev-admin)', () => {
  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('Home lists the Weather card with the caller\u2019s role', async ({ page }, testInfo) => {
    await expect(page.getByRole('heading', { name: 'My Apps' })).toBeVisible();

    const weatherCard = page.getByTestId('subapp-card-weather');
    await expect(weatherCard).toBeVisible();
    await expect(weatherCard).toContainText('Weather');
    // dev-admin holds viewer on weather — the card badges the real role.
    await expect(weatherCard).toContainText('Viewer');

    await checkA11y(page, 'home-signed-in', testInfo);
  });

  test('an unknown route shows the 404 page and the way back', async ({ page }, testInfo) => {
    await page.goto('/definitely-not-a-page');

    await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
    await expect(page.getByText('The page you were looking for does not exist.')).toBeVisible();
    await checkA11y(page, 'not-found', testInfo);

    await page.getByRole('link', { name: 'Back to the portal' }).click();
    await expect(page.getByRole('heading', { name: 'My Apps' })).toBeVisible();
  });

  test('the mobile shell collapses the nav behind the hamburger', async ({ page }, testInfo) => {
    test.skip(!testInfo.project.name.startsWith('mobile'), 'desktop renders the links inline');

    const toggle = page.getByTestId('navbar-toggle');
    const nav = page.getByTestId('portal-navbar');
    const links = nav.locator('.ads-navbar__links');

    await expect(toggle).toBeVisible();
    await expect(links).toBeHidden();

    await toggle.click();
    await expect(links).toBeVisible();
    await expect(nav.getByRole('link', { name: 'Weather' })).toBeVisible();

    // Route change closes the menu (the recorded iteration-one dismissal).
    await nav.getByRole('link', { name: 'Weather' }).click();
    await expect(page.getByRole('heading', { name: 'Weather', exact: true })).toBeVisible();
    await expect(links).toBeHidden();
  });

  test('the desktop shell shows the nav links inline', async ({ page }, testInfo) => {
    test.skip(testInfo.project.name.startsWith('mobile'), 'mobile renders behind the hamburger');

    const nav = page.getByTestId('portal-navbar');
    await expect(page.getByTestId('navbar-toggle')).toBeHidden();
    await expect(nav.getByRole('link', { name: 'Weather' })).toBeVisible();
  });
});
