import { test, expect, type APIRequestContext, type Page } from '@playwright/test';
import { mkdir } from 'node:fs/promises';
import { resolve } from 'node:path';

const password = 'e2e-admin-password-2026';
let state: Awaited<ReturnType<APIRequestContext['storageState']>>;
let csrf = '';
async function token(api: APIRequestContext) { const response = await api.get('/api/dashboard/session'); return (await response.json()).csrfToken as string; }
async function post(api: APIRequestContext, path: string, data: unknown) { return api.post('/api/dashboard' + path, { data, headers: { 'X-CSRF-TOKEN': await token(api) } }); }
async function login(page: Page, username: string, secret: string) { await page.getByLabel('نام کاربری', { exact: true }).fill(username); await page.getByLabel('رمز عبور', { exact: true }).fill(secret); await page.getByRole('button', { name: 'ورود به داشبورد', exact: true }).click(); }
test.beforeAll(async ({ playwright, baseURL }) => {
  const api = await playwright.request.newContext({ baseURL });
  if (!(await post(api, '/login', { username: 'admin', password })).ok()) {
    expect((await post(api, '/login', { username: 'admin', password: 'admin' })).ok()).toBeTruthy();
    expect((await api.get('/api/dashboard/users')).status()).toBe(403);
    expect((await post(api, '/password', { currentPassword: 'admin', newPassword: password })).ok()).toBeTruthy();
    expect((await post(api, '/login', { username: 'admin', password })).ok()).toBeTruthy();
  }
  await mkdir(resolve('test-results'), { recursive: true });
  state = await api.storageState({ path: resolve('test-results/admin-state.json') }); csrf = await token(api); await api.dispose();
});
test.beforeEach(async ({ context }) => { await context.addCookies(state.cookies); });

test('all pages have independent URLs, direct navigation, reload and browser history', async ({ page }) => {
  const errors: string[] = []; page.on('pageerror', error => errors.push(error.message));
  for (const [route, title] of [['overview', 'نمای کلی'], ['queue', 'صف و تاریخچه'], ['services', 'سرویس‌های پس‌زمینه'], ['tests', 'آزمایش ارسال'], ['keys', 'کلیدهای API'], ['users', 'کاربران'], ['roles', 'نقش‌ها و دسترسی‌ها']]) {
    await page.goto('/dashboard/' + route); await expect(page.getByRole('heading', { name: title, exact: true }).first()).toBeVisible(); await page.reload(); await expect(page.getByRole('heading', { name: title, exact: true }).first()).toBeVisible();
  }
  await page.getByRole('link', { name: 'کاربران', exact: true }).click(); await expect(page).toHaveURL(/\/dashboard\/users$/);
  await page.goBack(); await expect(page).toHaveURL(/\/dashboard\/roles$/); await page.goForward(); await expect(page).toHaveURL(/\/dashboard\/users$/);
  expect(errors).toEqual([]);
});

test('security account exposes MFA setup, personal tokens, sessions and administrator policies', async ({ page }) => {
  await page.goto('/dashboard/overview');
  await page.getByRole('link', { name: 'امنیت حساب، تماس‌ها و نشست‌ها' }).click();
  await expect(page.getByRole('heading', { name: 'امنیت حساب و راه‌های بازیابی' })).toBeVisible();
  await page.getByRole('button', { name: 'دریافت کلید فعال‌سازی' }).click();
  await expect(page.getByLabel('کلید Authenticator')).toHaveValue(/[A-Z2-7]{32}/);
  await page.getByRole('button', { name: 'ساخت توکن', exact: true }).click();
  await expect(page.getByLabel('توکن شخصی')).toHaveValue(/^[^.]+\.[^.]+\.[^.]+$/);
  await expect(page.getByRole('button', { name: 'خروج از تمام دستگاه‌ها' })).toBeVisible();
  await page.setViewportSize({ width: 390, height: 844 });
  await page.screenshot({ path: 'test-results/account-mobile.png', fullPage: true });
  await page.getByRole('link', { name: 'بازگشت به داشبورد' }).click();
  await page.goto('/dashboard/users');
  await expect(page.getByRole('heading', { name: 'IPهای مسدودشده برای ورود' })).toBeVisible();
  await page.getByLabel('کاربر', { exact: true }).selectOption('1');
  await expect(page.getByLabel('حداکثر توکن فعال')).toHaveValue('5');
  await expect(page.getByLabel('عمر توکن به ساعت (خالی یعنی نامحدود)')).toHaveValue('24');
});
test('creates and edits roles in dialogs, preserves permission dependencies and escapes XSS', async ({ page }) => {
  await page.goto('/dashboard/roles'); await page.getByRole('button', { name: 'افزودن نقش' }).click();
  const dialog = page.getByRole('dialog'); await dialog.getByLabel('نام نقش').fill('ناظر <img src=x onerror=alert(1)>');
  await dialog.getByRole('checkbox', { name: 'کاربران / مدیریت' }).check(); await expect(dialog.getByRole('checkbox', { name: 'کاربران / مشاهده' })).toBeChecked();
  await dialog.getByRole('checkbox', { name: 'کاربران / مشاهده' }).uncheck(); await expect(dialog.getByRole('checkbox', { name: 'کاربران / مدیریت' })).not.toBeChecked();
  await dialog.getByRole('checkbox', { name: 'صف و تاریخچه / مشاهده' }).check(); await dialog.getByRole('button', { name: 'ذخیرهٔ نقش' }).click(); await expect(dialog).not.toBeVisible();
  const row = page.getByRole('row').filter({ hasText: 'ناظر <img src=x onerror=alert(1)>' }); await expect(row).toBeVisible(); await expect(row.locator('img')).toHaveCount(0);
  await row.getByRole('button', { name: 'ویرایش', exact: true }).click(); await expect(dialog.getByRole('checkbox', { name: 'صف و تاریخچه / مشاهده' })).toBeChecked(); await dialog.getByLabel('نام نقش').fill('ناظر صف'); await dialog.getByRole('button', { name: 'ذخیرهٔ نقش' }).click(); await expect(page.getByRole('row').filter({ hasText: 'ناظر صف' })).toBeVisible();
});
test('creates, edits and resets users with real SQLite persistence and server validation', async ({ page }) => {
  expect((await post(page.request, '/roles', { name: 'User test role', permissions: ['queue.view'] })).ok()).toBeTruthy();
  await page.goto('/dashboard/users'); await page.getByRole('button', { name: 'افزودن کاربر' }).click(); const dialog = page.getByRole('dialog');
  await dialog.getByLabel('نام کاربری').fill('operator'); await dialog.getByLabel('نقش', { exact: true }).selectOption({ label: 'User test role' }); await dialog.getByLabel('رمز اولیه (حداقل ۱۲ نویسه)').fill('operator-temporary-password'); await dialog.getByRole('button', { name: 'ذخیرهٔ کاربر' }).click(); await expect(dialog).not.toBeVisible();
  await page.reload(); const row = page.getByRole('row').filter({ hasText: 'operator' }); await expect(row).toBeVisible();
  await row.getByRole('button', { name: 'ویرایش', exact: true }).click(); await expect(dialog.getByLabel('نام کاربری')).toHaveValue('operator'); await dialog.getByLabel('نام کاربری').fill('operator2'); await dialog.getByRole('button', { name: 'ذخیرهٔ کاربر' }).click();
  await page.getByRole('row').filter({ hasText: 'operator2' }).getByRole('button', { name: 'بازنشانی رمز' }).click(); await dialog.getByLabel('رمز موقت جدید').fill('operator-reset-password'); await dialog.getByRole('button', { name: 'بازنشانی و ابطال نشست‌ها' }).click(); await expect(dialog).not.toBeVisible();
});
test('deep-link login enforces first password change, permissions and logout', async ({ browser, baseURL, page: admin }) => {
  expect((await post(admin.request, '/roles', { name: 'Login test role', permissions: ['queue.view'] })).ok()).toBeTruthy();
  const { roles } = await (await admin.request.get('/api/dashboard/roles')).json();
  const roleId = roles.find((role: { name: string }) => role.name === 'Login test role').id;
  expect((await post(admin.request, '/users', { username: 'firstlogin', roleId, enabled: true, password: 'operator-reset-password' })).ok()).toBeTruthy();
  const context = await browser.newContext({ baseURL }), page = await context.newPage();
  await page.goto('/dashboard/queue'); await expect(page).toHaveURL(/\/login$/); await login(page, 'firstlogin', 'operator-reset-password'); await expect(page).toHaveURL(/\/password$/);
  await page.getByLabel('رمز فعلی').fill('operator-reset-password'); await page.getByLabel('رمز جدید (۱۲ تا ۱۲۸ نویسه)').fill('operator-permanent-password'); await page.getByLabel('تکرار رمز جدید').fill('operator-permanent-password'); await page.getByRole('button', { name: 'ذخیرهٔ رمز و ورود مجدد' }).click(); await expect(page).toHaveURL(/\/login$/);
  await login(page, 'firstlogin', 'operator-permanent-password'); await expect(page).toHaveURL(/\/queue$/); await expect(page.getByRole('link', { name: 'کاربران', exact: true })).toHaveCount(0);
  await page.goto('/dashboard/users'); await expect(page.getByRole('heading', { name: 'دسترسی ندارید' })).toBeVisible(); expect((await context.request.get('/api/dashboard/users')).status()).toBe(403);
  await page.getByRole('button', { name: 'خروج از حساب' }).click(); await expect(page).toHaveURL(/\/login$/); await context.close();
});
test('creates, copies and revokes API keys while keeping the token out of the list', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']); await page.goto('/dashboard/keys'); await page.getByLabel('نام کلید').fill('e2e-key'); await page.getByRole('button', { name: 'ساخت ApiKey' }).click();
  const token = page.getByLabel('توکن جدید'); await expect(token).not.toHaveValue(''); await page.getByRole('button', { name: 'کپی توکن' }).click(); await expect(page.getByRole('status')).toContainText('توکن کپی شد.');
  const row = page.getByRole('row').filter({ hasText: 'e2e-key' }); await expect(row).not.toContainText(await token.inputValue()); await row.getByRole('button', { name: 'لغو دسترسی', exact: true }).click(); await page.getByRole('dialog').getByRole('button', { name: 'لغو دسترسی', exact: true }).click(); await expect(row).toContainText('لغوشده');
});
test('provider and Grafana tests use only the local destination; queue details are escaped', async ({ page }) => {
  await page.goto('/dashboard/tests?provider=http'); await page.getByLabel('عنوان پیام').fill('<img src=x onerror=alert(1)>'); await page.getByLabel('متن پیام').fill('<script>window.pwned=1</script>'); await page.getByRole('button', { name: 'ارسال واقعی به مقصدهای انتخاب‌شده' }).click(); await expect(page.getByText('پیام در صف پذیرفته شد').first()).toBeVisible();
  await page.getByRole('button', { name: 'ارسال واقعی هشدار نمونه' }).click(); await expect(page.getByText('پیام در صف پذیرفته شد')).toHaveCount(2);
  await page.getByRole('link', { name: 'صف و تاریخچه', exact: true }).click(); await page.getByRole('searchbox').fill('<img'); const row = page.getByRole('row').filter({ hasText: '<img src=x onerror=alert(1)>' }); await expect(row).toBeVisible(); await expect(row.locator('img')).toHaveCount(0); await row.getByRole('button', { name: 'جزئیات' }).click(); await expect(page.getByRole('dialog')).toContainText('<script>window.pwned=1</script>'); await expect(page.getByRole('dialog').locator('script')).toHaveCount(0);
});
test('credit reminder scenarios and log tests retain the previous behavior', async ({ page }) => {
  await page.goto('/dashboard/tests?check=0'); await page.getByLabel('شروع سناریوی جدید و پاک‌کردن یادآوری تست').check(); await page.getByRole('button', { name: 'بررسی اعتبار ساختگی' }).click(); await expect(page.getByText('اعتبار کمتر از آستانه است؛ هشدار وارد صف شد.')).toBeVisible();
  await expect(page.getByLabel('شروع سناریوی جدید و پاک‌کردن یادآوری تست')).not.toBeChecked(); await page.getByRole('button', { name: 'بررسی اعتبار ساختگی' }).click(); await expect(page.getByText('هنوز زمان یادآوری نرسیده است؛ هشدار تکراری ارسال نشد.')).toBeVisible();
  await page.getByLabel('جلو بردن ساعت تست (دقیقه)').fill('360'); await page.getByRole('button', { name: 'بررسی اعتبار ساختگی' }).click(); await expect(page.getByText('اعتبار کمتر از آستانه است؛ هشدار وارد صف شد.')).toBeVisible(); await expect(page.getByLabel('جلو بردن ساعت تست (دقیقه)')).toHaveValue('0');
  await page.getByRole('button', { name: 'تولید لاگ آزمایشی' }).click(); await expect(page.getByText('رویداد آزمایشی به مسیر لاگ فرستاده شد.')).toBeVisible();
});
test('CSRF, request size, security headers, unknown assets and unknown routes', async ({ page, request }) => {
  await page.goto('/dashboard/users'); const headers = await (await request.get('/dashboard/users')).headers(); expect(headers['content-security-policy']).toContain("script-src 'self'"); expect(headers['x-content-type-options']).toBe('nosniff');
  expect((await page.request.post('/api/dashboard/users', { data: { username: 'forged' } })).status()).toBe(400);
  expect((await page.request.post('/api/dashboard/users', { data: { username: 'x'.repeat(70000) }, headers: { 'X-CSRF-TOKEN': csrf } })).status()).toBe(413);
  expect((await request.get('/dashboard/assets/missing.js')).status()).toBe(404);
  await page.goto('/dashboard/not-a-page'); await expect(page.getByRole('heading', { name: 'صفحه پیدا نشد' })).toBeVisible();
});
test('responsive navigation and modal remain usable on a phone viewport', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 }); await page.goto('/dashboard/roles'); await page.getByRole('button', { name: 'افزودن نقش' }).click(); const dialog = page.getByRole('dialog'); await expect(dialog).toBeVisible(); await expect(dialog.getByLabel('نام نقش')).toBeFocused(); await dialog.getByLabel('نام نقش').press('Escape'); await expect(dialog).not.toBeVisible(); await page.getByRole('link', { name: 'کاربران', exact: true }).click(); await expect(page).toHaveURL(/\/users$/);
});
test('role changes apply to an open page and deactivation expires its session', async ({ browser, baseURL, page: admin }) => {
  expect((await post(admin.request, '/roles', { name: 'Live permissions', permissions: ['queue.view'] })).ok()).toBeTruthy();
  const { roles } = await (await admin.request.get('/api/dashboard/roles')).json();
  const roleId = roles.find((role: { name: string }) => role.name === 'Live permissions').id;
  expect((await post(admin.request, '/users', { username: 'liveuser', roleId, enabled: true, password: 'live-temporary-password' })).ok()).toBeTruthy();
  const { users } = await (await admin.request.get('/api/dashboard/users')).json();
  const id = users.find((user: { username: string }) => user.username === 'liveuser').id;
  const context = await browser.newContext({ baseURL });
  expect((await post(context.request, '/login', { username: 'liveuser', password: 'live-temporary-password' })).ok()).toBeTruthy();
  expect((await post(context.request, '/password', { currentPassword: 'live-temporary-password', newPassword: 'live-permanent-password' })).ok()).toBeTruthy();
  expect((await post(context.request, '/login', { username: 'liveuser', password: 'live-permanent-password' })).ok()).toBeTruthy();
  const page = await context.newPage(); await page.goto('/dashboard/queue'); await expect(page.getByRole('heading', { name: 'صف و تاریخچه', exact: true })).toBeVisible();
  expect((await post(admin.request, `/roles/${roleId}`, { name: 'Live permissions', permissions: ['services.view'] })).ok()).toBeTruthy();
  await expect(page.getByRole('heading', { name: 'دسترسی ندارید' })).toBeVisible(); await page.getByRole('link', { name: 'سرویس‌های پس‌زمینه', exact: true }).click(); await expect(page).toHaveURL(/\/services$/);
  expect((await post(admin.request, `/users/${id}`, { username: 'liveuser', roleId, enabled: false })).ok()).toBeTruthy();
  await expect(page).toHaveURL(/\/login$/); await context.close();
});
