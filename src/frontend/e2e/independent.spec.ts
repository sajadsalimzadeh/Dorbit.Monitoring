import { test, expect } from '@playwright/test';
import { existsSync } from 'node:fs';
import { readFile } from 'node:fs/promises';

test('independent frontend loads hostname settings at runtime and authenticates directly against the backend', async ({ browser, baseURL }) => {
  const origin = `http://127.0.0.1:${process.env.DORBIT_FRONTEND_E2E_PORT ?? '5300'}`;
  const context = await browser.newContext();
  const page = await context.newPage();
  const calls: string[] = [];
  page.on('request', request => { if (request.url().includes('/api/dashboard/session')) calls.push(request.url()); });
  await page.goto(origin + '/dashboard/users');
  await expect(page.getByRole('heading', { name: 'خوش آمدید' })).toBeVisible();
  expect(calls.length).toBeGreaterThan(0);
  expect(calls.every(url => url.startsWith(baseURL! + '/api/'))).toBe(true);
  const config = await page.request.get(origin + '/dashboard/127.0.0.1.appsettings.json');
  expect((await config.json()).ApiBaseUrl).toBe(baseURL);
  const session = await (await page.request.get(baseURL + '/api/dashboard/session')).json();
  // Reuse the administrator test session instead of adding extra login attempts to the shared rate limit.
  if (existsSync('test-results/admin-state.json')) {
    const { cookies } = JSON.parse(await readFile('test-results/admin-state.json', 'utf8'));
    await context.addCookies(cookies);
  }
  if (!(await (await context.request.get(baseURL + '/api/dashboard/session')).json()).authenticated) {
    async function post(path: string, data: unknown) {
      const state = await (await context.request.get(baseURL + '/api/dashboard/session')).json();
      return context.request.post(baseURL + '/api/dashboard' + path, { data, headers: { 'X-CSRF-TOKEN': state.csrfToken } });
    }
    if (!(await post('/login', { username: 'admin', password: 'e2e-admin-password-2026' })).ok()) {
      expect((await post('/login', { username: 'admin', password: 'admin' })).ok()).toBeTruthy();
      expect((await post('/password', { currentPassword: 'admin', newPassword: 'e2e-admin-password-2026' })).ok()).toBeTruthy();
      expect((await post('/login', { username: 'admin', password: 'e2e-admin-password-2026' })).ok()).toBeTruthy();
    }
  }
  const denied = await page.request.post(baseURL + '/api/dashboard/roles', { data: { name: 'forged' } });
  expect(denied.status()).toBe(400); // Credentialed CORS still requires the CSRF token.
  await page.reload();
  await expect(page.getByRole('button', { name: 'افزودن کاربر' })).toBeVisible();
  await page.getByRole('link', { name: 'نقش‌ها و دسترسی‌ها', exact: true }).click();
  await page.getByRole('button', { name: 'افزودن نقش' }).click();
  await page.getByLabel('نام نقش').fill('Independent frontend role');
  await page.getByRole('checkbox', { name: 'صف و تاریخچه / مشاهده' }).check();
  await page.getByRole('button', { name: 'ذخیرهٔ نقش', exact: true }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Independent frontend role' })).toBeVisible();
  expect(session.csrfToken).toBeTruthy();
  await context.close();
});
