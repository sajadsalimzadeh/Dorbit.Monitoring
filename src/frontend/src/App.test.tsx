import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import App from './App';
import { authenticated, permissions, state } from './test/fixtures';
import type { Session } from './types';

let session: Session, failures: Record<string, number>, data: Record<string, unknown>, calls: { path: string; body: Record<string, unknown> }[];
beforeEach(() => {
  session = structuredClone(authenticated); failures = {}; calls = [];
  data = {
    '/login-bans': [],
    '/account': { email: null, emailVerified: false, mobile: null, mobileVerified: false, mfaEnabled: false },
    '/sessions': [],
    '/users/1/policy': { allowedNetworks: [], maxTokens: 5, tokenHours: 24, roleExpiresAt: null },
    '/users': { users: [{ id: 1, username: 'admin', roleId: 1, roleName: 'Administrator', enabled: true, mustChangePassword: false }], roles: [{ id: 1, name: 'Administrator' }, { id: 2, name: 'Viewer' }] },
    '/roles': { roles: [{ id: 1, name: 'Administrator', isSystem: true, permissions }, { id: 2, name: 'Viewer', isSystem: false, permissions: ['queue.view'] }], permissions },
    '/api-keys': [{ active: true, id: 'key-1', name: 'grafana', permissions: ['ingest'], createdAt: '2026-12-09', expiresAt: '2099-12-09', revokedAt: null }],
  };
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    const path = url.replace('/api/dashboard', '');
    if (failures[path]) return Response.json({ error: 'خطای آزمایشی' }, { status: failures[path] });
    if (init?.method === 'POST') {
      if (path === '/activity') return Response.json({});
      const body = JSON.parse(String(init.body)) as Record<string, unknown>; calls.push({ path, body });
      if (path === '/login') session = { ...authenticated, mustChangePassword: session.mustChangePassword };
      if (path === '/logout' || path === '/password') session = { ...session, authenticated: false, permissions: [] };
      if (path === '/contacts/request' || path === '/recovery/request') return Response.json({ challengeId: 'challenge-1' });
      if (path === '/mfa/setup') return Response.json({ secret: 'SECRET', uri: 'otpauth://totp/Dorbit' });
      if (path === '/tokens') return Response.json({ token: 'personal-token' });
      if (path === '/api-keys') return Response.json({ token: 'new-secret-token' });
      if (path === '/test/credit') return Response.json({ status: 'Suppressed', credit: 150, threshold: 200, evaluatedAt: '2026-12-09', nextReminderAt: null, notificationId: null });
      if (path.startsWith('/test/')) return Response.json({ id: 'item-1', enabled: true });
      return Response.json({});
    }
    return Response.json(path === '/session' ? session : path.startsWith('/state?') ? state : data[path] ?? {});
  }));
});
function Location() { const location = useLocation(); return <output data-testid="location">{location.pathname}{location.search}</output>; }
function open(path: string) { render(<MemoryRouter initialEntries={[path]}><Location/><App/></MemoryRouter>); return userEvent.setup(); }

describe('routing and authentication', () => {
  it.each([['overview', 'جریان صف'], ['queue', 'صف و تاریخچهٔ ارسال'], ['services', 'MeliPayamakCredit'], ['tests', 'تست مسیر لاگ'], ['keys', 'مدیریت ApiKey'], ['users', 'کاربران'], ['roles', 'نقش‌ها']])('opens the %s page directly', async (path, title) => {
    open('/' + path); await screen.findByRole('heading', { name: title }); expect(screen.getByTestId('location')).toHaveTextContent('/' + path);
  });
  it('redirects an anonymous deep link to login, then returns to that page', async () => {
    session.authenticated = false; session.permissions = [];
    const user = open('/users'); await screen.findByRole('heading', { name: 'خوش آمدید' });
    await user.type(screen.getByLabelText('نام کاربری'), 'admin'); await user.type(screen.getByLabelText('رمز عبور', { exact: true }), 'password'); await user.click(screen.getByRole('button', { name: 'ورود به داشبورد' }));
    await screen.findByRole('button', { name: 'افزودن کاربر' }); expect(screen.getByTestId('location')).toHaveTextContent('/users');
  });
  it('forces password change before rendering a protected page', async () => {
    session.mustChangePassword = true; open('/roles'); await screen.findByRole('heading', { name: 'تغییر رمز عبور' });
    expect(screen.getByTestId('location')).toHaveTextContent('/password'); expect(screen.queryByRole('button', { name: 'افزودن نقش' })).not.toBeInTheDocument();
    expect(fetch).not.toHaveBeenCalledWith('/api/dashboard/roles', expect.anything());
  });
  it('rejects mismatched password confirmation without sending a mutation', async () => {
    const user = open('/password'); await screen.findByLabelText('رمز فعلی');
    await user.type(screen.getByLabelText('رمز فعلی'), 'old'); await user.type(screen.getByLabelText('رمز جدید (۱۲ تا ۱۲۸ نویسه)'), 'new-password-123'); await user.type(screen.getByLabelText('تکرار رمز جدید'), 'other-password-123');
    await user.click(screen.getByRole('button', { name: 'ذخیرهٔ رمز و ورود مجدد' })); await screen.findByRole('alert'); expect(calls).toHaveLength(0);
  });
  it('redirects to login after changing the password', async () => {
    const user = open('/password'); await screen.findByLabelText('رمز فعلی');
    await user.type(screen.getByLabelText('رمز فعلی'), 'old'); await user.type(screen.getByLabelText('رمز جدید (۱۲ تا ۱۲۸ نویسه)'), 'new-password-123'); await user.type(screen.getByLabelText('تکرار رمز جدید'), 'new-password-123');
    await user.click(screen.getByRole('button', { name: 'ذخیرهٔ رمز و ورود مجدد' })); await screen.findByRole('heading', { name: 'خوش آمدید' }); expect(calls[0].path).toBe('/password');
  });
  it('hides unauthorized navigation and blocks a direct forbidden route', async () => {
    session.permissions = ['queue.view']; open('/users'); await screen.findByRole('heading', { name: 'دسترسی ندارید' });
    expect(screen.queryByRole('link', { name: 'کاربران' })).not.toBeInTheDocument(); expect(fetch).not.toHaveBeenCalledWith('/api/dashboard/users', expect.anything());
  });
  it('selects the first permitted route and supports accounts with no permissions', async () => {
    session.permissions = []; open('/'); await screen.findByRole('heading', { name: 'دسترسی ندارید' }); expect(screen.getByTestId('location')).toHaveTextContent('/no-access');
  });
  it('shows a not-found page for unknown client routes', async () => { open('/unknown'); await screen.findByRole('heading', { name: 'صفحه پیدا نشد' }); });
  it('logs out and removes protected content', async () => { const user = open('/users'); await screen.findByRole('button', { name: 'افزودن کاربر' }); await user.click(screen.getByRole('button', { name: 'خروج از حساب' })); await screen.findByRole('heading', { name: 'خوش آمدید' }); expect(screen.queryByRole('button', { name: 'افزودن کاربر' })).not.toBeInTheDocument(); });
});

describe('management dialogs', () => {
  it('creates users from a modal and closes it only after success', async () => {
    const user = open('/users'); await user.click(await screen.findByRole('button', { name: 'افزودن کاربر' })); const dialog = screen.getByRole('dialog', { name: 'افزودن کاربر' });
    await user.type(within(dialog).getByLabelText('نام کاربری'), 'operator'); await user.selectOptions(within(dialog).getByLabelText('نقش', { exact: true }), '2'); await user.type(within(dialog).getByLabelText('رمز اولیه (حداقل ۱۲ نویسه)'), 'temporary-password');
    await user.click(within(dialog).getByRole('button', { name: 'ذخیرهٔ کاربر' })); await waitFor(() => expect(dialog).not.toBeInTheDocument());
    expect(calls[0]).toEqual({ path: '/users', body: { username: 'operator', roleId: 2, enabled: true, password: 'temporary-password' } });
  });
  it('edits existing users without exposing a password field', async () => {
    const user = open('/users'); await user.click(await screen.findByRole('button', { name: 'ویرایش' })); const dialog = screen.getByRole('dialog', { name: 'ویرایش admin' });
    expect(within(dialog).queryByLabelText('رمز اولیه (حداقل ۱۲ نویسه)')).not.toBeInTheDocument(); await user.click(within(dialog).getByRole('button', { name: 'ذخیرهٔ کاربر' })); await waitFor(() => expect(calls[0].body.password).toBeNull());
  });
  it('keeps failed mutations inside the dialog and displays the server error', async () => {
    failures['/users/1'] = 400; const user = open('/users'); await user.click(await screen.findByRole('button', { name: 'ویرایش' })); await user.click(screen.getByRole('button', { name: 'ذخیرهٔ کاربر' })); await screen.findByRole('alert'); expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
  it('cancels without saving or retaining entered passwords', async () => {
    const user = open('/users'); await user.click(await screen.findByRole('button', { name: 'افزودن کاربر' })); await user.type(screen.getByLabelText('رمز اولیه (حداقل ۱۲ نویسه)'), 'private-password'); await user.click(screen.getByRole('button', { name: 'انصراف' })); await user.click(screen.getByRole('button', { name: 'افزودن کاربر' })); expect(screen.getByLabelText('رمز اولیه (حداقل ۱۲ نویسه)')).toHaveValue(''); expect(calls).toHaveLength(0);
  });
  it('resets a user password from its own modal', async () => {
    const user = open('/users'); await user.click(await screen.findByRole('button', { name: 'بازنشانی رمز' })); await user.type(screen.getByLabelText('رمز موقت جدید'), 'reset-password-123'); await user.click(screen.getByRole('button', { name: 'بازنشانی و ابطال نشست‌ها' })); await waitFor(() => expect(calls[0]).toEqual({ path: '/users/1/reset-password', body: { password: 'reset-password-123' } }));
  });
  it('automatically requires view access for operations, and removes operations when view is unchecked', async () => {
    const user = open('/roles'); await user.click(await screen.findByRole('button', { name: 'افزودن نقش' }));
    const manage = screen.getByRole('checkbox', { name: 'کاربران / مدیریت' }), view = screen.getByRole('checkbox', { name: 'کاربران / مشاهده' });
    await user.click(manage); expect(view).toBeChecked(); await user.click(view); expect(manage).not.toBeChecked();
    await user.type(screen.getByLabelText('نام نقش'), 'Viewer'); await user.click(screen.getByRole('checkbox', { name: 'صف و تاریخچه / مشاهده' })); await user.click(screen.getByRole('button', { name: 'ذخیرهٔ نقش' })); await waitFor(() => expect(calls[0]).toEqual({ path: '/roles', body: { name: 'Viewer', permissions: ['queue.view'] } }));
  });
  it('loads the selected role for editing and protects the system role', async () => {
    const user = open('/roles'); await screen.findByText('محافظت‌شده'); expect(screen.getAllByRole('button', { name: 'ویرایش' })).toHaveLength(1); await user.click(screen.getByRole('button', { name: 'ویرایش' })); expect(screen.getByLabelText('نام نقش')).toHaveValue('Viewer'); expect(screen.getByRole('checkbox', { name: 'صف و تاریخچه / مشاهده' })).toBeChecked();
  });
  it('does not render mutation controls for view-only users', async () => { session.permissions = ['users.view']; open('/users'); await screen.findByRole('table'); expect(screen.queryByRole('button', { name: 'افزودن کاربر' })).not.toBeInTheDocument(); expect(screen.queryByRole('button', { name: 'ویرایش' })).not.toBeInTheDocument(); });
});

describe('monitoring, tests and API keys', () => {
  it('renders untrusted alert content as text in tables and details', async () => {
    const user = open('/queue'); await screen.findByText('<img src=x onerror=alert(1)>'); expect(document.querySelector('img')).toBeNull(); await user.click(screen.getByRole('button', { name: 'جزئیات' })); expect(within(screen.getByRole('dialog')).getByText('<script>danger()</script>')).toBeInTheDocument(); expect(document.querySelector('script')).toBeNull();
  });
  it('filters queue history by query and status', async () => { const user = open('/queue'); await screen.findByText('grafana'); await user.type(screen.getByRole('searchbox'), 'missing'); await screen.findByText('پیامی با این شرایط وجود ندارد.'); await user.clear(screen.getByRole('searchbox')); await user.selectOptions(screen.getByLabelText('وضعیت', { exact: true }), 'Failed'); await screen.findByText('پیامی با این شرایط وجود ندارد.'); });
  it('rejects malformed test JSON before sending to the API', async () => { const user = open('/tests'); await screen.findByLabelText('دادهٔ JSON (اختیاری)'); await user.clear(screen.getByLabelText('دادهٔ JSON (اختیاری)')); await user.type(screen.getByLabelText('دادهٔ JSON (اختیاری)'), 'invalid'); await user.click(screen.getByRole('button', { name: 'ارسال واقعی به مقصدهای انتخاب‌شده' })); await screen.findByText('دادهٔ JSON معتبر نیست.'); expect(calls).toHaveLength(0); });
  it('sends provider tests and displays their queued result', async () => { const user = open('/tests'); await screen.findByLabelText('عنوان پیام'); await user.click(screen.getByRole('button', { name: 'ارسال واقعی به مقصدهای انتخاب‌شده' })); await screen.findByText('پیام در صف پذیرفته شد'); expect(calls[0].path).toBe('/test/providers'); expect(calls[0].body.types).toEqual(['http']); });
  it('sends Grafana payloads through the shared endpoint', async () => { const user = open('/tests'); await user.click(await screen.findByRole('button', { name: 'ارسال واقعی هشدار نمونه' })); await waitFor(() => expect(calls[0].path).toBe('/test/grafana')); });
  it('resets credit scenario inputs after evaluation to avoid repeating a time jump', async () => { const user = open('/tests'); await screen.findByLabelText('جلو بردن ساعت تست (دقیقه)'); await user.clear(screen.getByLabelText('جلو بردن ساعت تست (دقیقه)')); await user.type(screen.getByLabelText('جلو بردن ساعت تست (دقیقه)'), '360'); await user.click(screen.getByLabelText('شروع سناریوی جدید و پاک‌کردن یادآوری تست')); await user.click(screen.getByRole('button', { name: 'بررسی اعتبار ساختگی' })); await screen.findByText('هنوز زمان یادآوری نرسیده است؛ هشدار تکراری ارسال نشد.'); expect(screen.getByLabelText('جلو بردن ساعت تست (دقیقه)')).toHaveValue(0); expect(screen.getByLabelText('شروع سناریوی جدید و پاک‌کردن یادآوری تست')).not.toBeChecked(); });
  it('generates identifiable log tests', async () => { const user = open('/tests'); await user.click(await screen.findByRole('button', { name: 'تولید لاگ آزمایشی' })); await screen.findByText('رویداد آزمایشی به مسیر لاگ فرستاده شد.'); expect(calls[0]).toEqual({ path: '/test/log', body: { level: 'Warning' } }); });
  it('creates a token then confirms revocation in a dialog', async () => { const user = open('/keys'); await screen.findByLabelText('نام کلید'); await user.type(screen.getByLabelText('نام کلید'), 'new-key'); await user.click(screen.getByRole('button', { name: 'ساخت ApiKey' })); expect(await screen.findByLabelText('توکن جدید')).toHaveValue('new-secret-token'); await user.click(screen.getByRole('button', { name: 'لغو دسترسی' })); await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'لغو دسترسی' })); await waitFor(() => expect(calls[1].path).toBe('/api-keys/key-1/revoke')); });
  it('displays API errors and can retry the failed resource', async () => { failures['/users'] = 500; const user = open('/users'); await screen.findByRole('alert'); delete failures['/users']; await user.click(screen.getByRole('button', { name: 'تلاش مجدد' })); await screen.findByRole('button', { name: 'افزودن کاربر' }); });
  it('redirects to login if a protected request is rejected as expired', async () => { failures['/users'] = 401; open('/users'); await screen.findByRole('heading', { name: 'خوش آمدید' }); });
  it('closes native dialogs on Escape without a mutation', async () => { const user = open('/roles'); await user.click(await screen.findByRole('button', { name: 'افزودن نقش' })); fireEvent(screen.getByRole('dialog'), new Event('cancel', { bubbles: true, cancelable: true })); expect(screen.queryByRole('dialog')).not.toBeInTheDocument(); expect(calls).toHaveLength(0); });
  it('manually refreshes the current page without navigating away', async () => {
    const user = open('/users'); await screen.findByRole('table');
    data['/users'] = { users: [], roles: [] }; await user.click(screen.getByRole('button', { name: 'به‌روزرسانی' }));
    await waitFor(() => expect(screen.queryByRole('cell', { name: 'admin' })).not.toBeInTheDocument()); expect(screen.getByTestId('location')).toHaveTextContent('/users');
  });
  it('paginates long queue history and returns to the first page after filtering', async () => {
    const original = vi.mocked(fetch).getMockImplementation()!;
    vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => url.includes('/state?') ? Response.json({ ...state, queue: { ...state.queue, items: Array.from({ length: 30 }, (_, index) => ({ ...state.queue!.items[0], id: `message-${index}`, title: `Title ${index}` })) } }) : original(url, init)));
    const user = open('/queue'); await screen.findByText('Title 0'); expect(screen.queryByText('Title 29')).not.toBeInTheDocument(); await user.click(screen.getByRole('button', { name: 'بعدی' })); await screen.findByText('Title 29'); expect(screen.queryByText('Title 0')).not.toBeInTheDocument(); await user.type(screen.getByRole('searchbox'), 'Title 0'); await screen.findByText('Title 0'); expect(screen.getByRole('button', { name: 'قبلی' })).toBeDisabled();
  });
  it('falls back to selecting the token when the clipboard API is unavailable', async () => {
    const user = open('/keys'); await screen.findByLabelText('نام کلید'); await user.type(screen.getByLabelText('نام کلید'), 'fallback'); await user.click(screen.getByRole('button', { name: 'ساخت ApiKey' })); await screen.findByLabelText('توکن جدید');
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: undefined }); await user.click(screen.getByRole('button', { name: 'کپی توکن' })); await screen.findByText('توکن را از کادر بالا انتخاب و با Ctrl+C کپی کنید.');
  });
});
