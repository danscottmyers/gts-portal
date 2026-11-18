import { expect, test } from '@playwright/test';
import { checkA11y, e2eGrantSub, navigateViaNav, signIn } from './helpers';

/**
 * Role Admin end to end: the portal admin opens the screen through the
 * app bar, the picker lists the administered sub-apps, and a grant is
 * written to the REAL database, read back, revoked, and read gone —
 * the optimistic row settles on the server's own returned assignment.
 *
 * The grant targets a synthetic `sub` string (`e2e-<project>-sub`): the
 * backend stores whatever sub is PUT (Keycloak knows nothing about it) —
 * no second Keycloak user is needed, and the sub is unique per project so
 * concurrent projects cannot race the same role row.
 */

test.describe('role admin (dev-admin is a portal admin)', () => {
  test('picker lists administered sub-apps; grant settles; revoke removes', async ({ page }, testInfo) => {
    const userSub = e2eGrantSub(testInfo.project.name);

    await signIn(page);
    await navigateViaNav(page, /Role Admin/);

    await expect(page.getByRole('heading', { name: 'Role Admin' })).toBeVisible();

    // Portal admin: the enabled sub-apps are all administered — weather
    // appears with the caller's own badge (viewer grant + portal admin).
    const weatherOption = page.getByTestId('role-admin-option-weather');
    await expect(weatherOption).toBeVisible();
    await expect(weatherOption).toContainText('Weather');

    await expect(page.getByRole('heading', { name: 'Weather roles' })).toBeVisible();
    await checkA11y(page, 'role-admin', testInfo);

    // Grant — an explicit role choice through the radio group, then the
    // optimistic row settles on the server's returned assignment.
    await page.getByLabel('User ID (Keycloak sub claim)').fill(userSub);
    await page.locator('input[name="role"][value="admin"]').check();
    await page.getByRole('button', { name: 'Grant role' }).click();

    const row = page.getByTestId(`role-admin-row-${userSub}`);
    await expect(row).toBeVisible();
    await expect(row).toContainText('Admin');

    // Revoke — the two-step confirm: arm ("Revoke"), then fire ("Confirm
    // revoke"). The row disappears on the confirm click.
    await row.getByRole('button', { name: `Revoke ${userSub}` }).click();
    await row.getByRole('button', { name: `Confirm revoke ${userSub}` }).click();
    await expect(row).toHaveCount(0);
  });
});
