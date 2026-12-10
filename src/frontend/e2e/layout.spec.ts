import { test, expect, type APIRequestContext } from '@playwright/test';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { existsSync } from 'node:fs';

const directory = resolve('../../artifacts/ui-review', process.env.VISUAL_STAGE ?? 'after');
async function post(api: APIRequestContext, path: string, data: unknown) {
  const session = await (await api.get('/api/dashboard/session')).json();
  return api.post('/api/dashboard' + path, { data, headers: { 'X-CSRF-TOKEN': session.csrfToken } });
}
test('reviews every page and management dialog at desktop, tablet and phone sizes', async ({ browser, baseURL }) => {
  test.setTimeout(120000);
  const savedState = resolve('test-results/admin-state.json');
  const context = await browser.newContext({ baseURL, storageState: existsSync(savedState) ? savedState : undefined });
  const api = context.request, password = 'e2e-admin-password-2026';
  const session = await (await api.get('/api/dashboard/session')).json();
  if (!session.authenticated && !(await post(api, '/login', { username: 'admin', password })).ok()) {
    expect((await post(api, '/login', { username: 'admin', password: 'admin' })).ok()).toBeTruthy();
    expect((await post(api, '/password', { currentPassword: 'admin', newPassword: password })).ok()).toBeTruthy();
    expect((await post(api, '/login', { username: 'admin', password })).ok()).toBeTruthy();
  }
  expect((await post(api, '/roles', { name: 'ناظر بررسی ظاهری', permissions: ['queue.view'] })).ok()).toBeTruthy();
  const { roles } = await (await api.get('/api/dashboard/roles')).json();
  const roleId = roles.find((role: { name: string }) => role.name === 'ناظر بررسی ظاهری').id;
  expect((await post(api, '/users', { username: 'visual-reviewer', roleId, enabled: true, password: 'visual-review-password' })).ok()).toBeTruthy();
  expect((await post(api, '/api-keys', { name: 'کلید بررسی ظاهری', permissions: ['ingest'], days: 30 })).ok()).toBeTruthy();
  expect((await post(api, '/test/providers', { title: 'هشدار آزمایشی سرویس', message: 'نمایش متن پیام و جزئیات ارسال در داشبورد.', types: ['http'] })).ok()).toBeTruthy();
  const page = await context.newPage();
  const observations: unknown[] = [];
  for (const [size, width, height] of [['desktop', 1440, 1000], ['tablet', 1024, 900], ['mobile', 390, 844]] as const) {
    await page.setViewportSize({ width, height }); await mkdir(resolve(directory, size), { recursive: true });
    for (const route of ['overview', 'queue', 'services', 'tests', 'keys', 'users', 'roles', 'password']) {
      await page.goto('/dashboard/' + route);
      await expect(page.getByRole('heading', { name: route === 'password' ? 'تغییر رمز عبور' : { overview: 'نمای کلی', queue: 'صف و تاریخچه', services: 'سرویس‌های پس‌زمینه', tests: 'آزمایش ارسال', keys: 'کلیدهای API', users: 'کاربران', roles: 'نقش‌ها و دسترسی‌ها' }[route], exact: true }).first()).toBeVisible();
      await expect(page.getByText('در حال دریافت اطلاعات…')).toHaveCount(0);
      await page.evaluate(() => document.fonts.ready);
      const measure = await page.evaluate(() => ({
        overflow: document.documentElement.scrollWidth > window.innerWidth,
        fonts: Array.from(document.querySelectorAll('h1,h2,.nav-item,button,a.secondary,.top-actions .text-button,input:not([type=checkbox])')).filter(element => element.getClientRects().length).map(element => {
          const style = getComputedStyle(element), box = element.getBoundingClientRect();
          return { text: element.textContent?.trim().slice(0, 45), tag: element.tagName, font: style.fontSize, weight: style.fontWeight, height: box.height, width: box.width };
        }),
      }));
      observations.push({ size, route, ...measure });
      if (process.env.VISUAL_STAGE !== 'before') expect(measure.overflow, `${size}/${route} has page overflow`).toBe(false);
      if (process.env.VISUAL_STAGE !== 'before') {
        const buttons = await page.locator('a.secondary,a.text-button,button:not(.table-action):not(.revoke-button)').evaluateAll(elements => elements.filter(element => element.getClientRects().length).map(element => ({ height: element.getBoundingClientRect().height, overflow: element.scrollWidth > element.clientWidth + 1 })));
        for (const button of buttons) { expect(button.height).toBeGreaterThanOrEqual(36); expect(button.overflow).toBe(false); }
      }
      await page.screenshot({ path: resolve(directory, size, route + '.png'), fullPage: true });
      if (route === 'users' || route === 'roles') {
        await page.getByRole('button', { name: route === 'users' ? 'افزودن کاربر' : 'افزودن نقش', exact: true }).click();
        const dialog = page.getByRole('dialog'); await expect(dialog).toBeVisible();
        if (process.env.VISUAL_STAGE !== 'before') {
          const geometry = await dialog.evaluate(element => ({ width: element.clientWidth, content: element.scrollWidth, viewport: window.innerWidth }));
          expect(geometry.content).toBeLessThanOrEqual(geometry.width + 1);
          expect(geometry.width).toBeLessThan(geometry.viewport);
        }
        await page.screenshot({ path: resolve(directory, size, route + '-dialog.png') });
        await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
        const row = page.getByRole('row').filter({ hasText: route === 'users' ? 'visual-reviewer' : 'ناظر بررسی ظاهری' });
        await row.getByRole('button', { name: 'ویرایش', exact: true }).click();
        await page.screenshot({ path: resolve(directory, size, route + '-edit-dialog.png') });
        await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
        if (route === 'users') {
          await row.getByRole('button', { name: 'بازنشانی رمز', exact: true }).click();
          await page.screenshot({ path: resolve(directory, size, 'reset-password-dialog.png') });
          await dialog.getByRole('button', { name: 'انصراف', exact: true }).click();
        }
      }
      if (route === 'queue') {
        await page.getByRole('row').filter({ hasText: 'هشدار آزمایشی سرویس' }).getByRole('button', { name: 'جزئیات' }).click();
        await page.screenshot({ path: resolve(directory, size, 'message-dialog.png') });
        await page.getByRole('dialog').getByRole('button', { name: 'بستن جزئیات پیام' }).click();
      }
      if (route === 'keys') {
        await page.getByRole('row').filter({ hasText: 'کلید بررسی ظاهری' }).getByRole('button', { name: 'لغو دسترسی', exact: true }).click();
        await page.screenshot({ path: resolve(directory, size, 'revoke-key-dialog.png') });
        await page.getByRole('dialog').getByRole('button', { name: 'انصراف', exact: true }).click();
      }
    }
    const anonymous = await browser.newContext({ baseURL, viewport: { width, height } });
    const login = await anonymous.newPage(); await login.goto('/dashboard/login'); await expect(login.getByRole('heading', { name: 'خوش آمدید' })).toBeVisible(); await login.evaluate(() => document.fonts.ready);
    await login.screenshot({ path: resolve(directory, size, 'login.png'), fullPage: true }); await anonymous.close();
  }
  await writeFile(resolve(directory, 'measurements.json'), JSON.stringify(observations, null, 2));
  await context.close();
});
