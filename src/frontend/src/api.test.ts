import { describe, expect, it, vi } from 'vitest';
import { ApiClient, ApiError } from './api';

describe('API client', () => {
  it('uses the server CSRF token and same-origin cookies on mutations', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ csrfToken: 'server-token' })).mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetch);
    const client = new ApiClient(); await client.session(); await client.request('/roles', { name: 'Viewer' });
    expect(fetch).toHaveBeenLastCalledWith('/api/dashboard/roles', expect.objectContaining({ method: 'POST', credentials: 'include', cache: 'no-store', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'server-token' }, body: '{"name":"Viewer"}' }));
  });
  it.each([401, 403])('notifies authentication state on HTTP %i', async status => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json({ error: 'denied' }, { status })));
    const handler = vi.fn(); await expect(new ApiClient(handler).request('/users')).rejects.toMatchObject({ status, message: 'denied' }); expect(handler).toHaveBeenCalledWith(status);
  });
  it('keeps login failures in the form without expiring unrelated sessions', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json({ error: 'wrong password' }, { status: 401 })));
    const handler = vi.fn(); await expect(new ApiClient(handler).request('/login', {})).rejects.toBeInstanceOf(ApiError); expect(handler).not.toHaveBeenCalled();
  });
  it('handles non-JSON framework failures and rate limits', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('proxy error', { status: 429 })));
    await expect(new ApiClient().request('/login', {})).rejects.toThrow('تعداد تلاش‌ها زیاد است');
  });
  it('does not replace a newer CSRF token with a stale session response', async () => {
    let finish!: (value: Response) => void;
    const fetch = vi.fn().mockReturnValueOnce(new Promise<Response>(resolve => { finish = resolve; })).mockResolvedValueOnce(Response.json({ csrfToken: 'new' })).mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetch);
    const client = new ApiClient(), old = client.session(); await client.session(); finish(Response.json({ csrfToken: 'old' })); await old; await client.request('/roles', {});
    expect(fetch.mock.calls[2][1].headers['X-CSRF-TOKEN']).toBe('new');
  });
  it('forwards AbortSignal to cancel stale page requests', async () => {
    const fetch = vi.fn().mockResolvedValue(Response.json({})); vi.stubGlobal('fetch', fetch);
    const controller = new AbortController(); await new ApiClient().request('/users', undefined, controller.signal);
    expect(fetch).toHaveBeenCalledWith('/api/dashboard/users', expect.objectContaining({ signal: controller.signal, method: 'GET' }));
  });
});
