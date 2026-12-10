import { beforeEach, describe, expect, it, vi } from 'vitest';
import { configureSettings, getRuntimeSettings, loadRuntimeSettings } from './settings';
import { ApiClient } from './api';

beforeEach(() => configureSettings({ ApiBaseUrl: '' }));
describe('runtime hostname settings', () => {
  it('loads defaults first, then merges the lower-case hostname file without rebuilding', async () => {
    const fetcher = vi.fn().mockResolvedValueOnce(Response.json({ ApiBaseUrl: '', Appearance: { Color: 'teal', Compact: false }, Name: 'default' })).mockResolvedValueOnce(Response.json({ ApiBaseUrl: 'https://api.example.com/', Appearance: { Compact: true } }));
    const settings = await loadRuntimeSettings('/dashboard/', 'Portal.Example.com', fetcher);
    expect(fetcher.mock.calls.map(call => call[0])).toEqual(['/dashboard/default.appsettings.json', '/dashboard/portal.example.com.appsettings.json']);
    expect(settings).toEqual({ ApiBaseUrl: 'https://api.example.com', Appearance: { Color: 'teal', Compact: true }, Name: 'default' });
    expect(fetcher).toHaveBeenCalledWith('/dashboard/default.appsettings.json', expect.objectContaining({ cache: 'no-store', credentials: 'omit' }));
  });
  it('continues with defaults only when the hostname file returns 404', async () => {
    const fetcher = vi.fn().mockResolvedValueOnce(Response.json({ ApiBaseUrl: 'https://default-api.example.com' })).mockResolvedValueOnce(new Response(null, { status: 404 }));
    expect((await loadRuntimeSettings('/dashboard', 'missing.example.com', fetcher)).ApiBaseUrl).toBe('https://default-api.example.com');
  });
  it('allows the hostname file to explicitly select same-origin API', async () => {
    const fetcher = vi.fn().mockResolvedValueOnce(Response.json({ ApiBaseUrl: 'https://default-api.example.com' })).mockResolvedValueOnce(Response.json({ ApiBaseUrl: '' }));
    expect((await loadRuntimeSettings('/dashboard/', 'localhost', fetcher)).ApiBaseUrl).toBe('');
  });
  it('fails clearly when required defaults are missing', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(null, { status: 404 }));
    await expect(loadRuntimeSettings('/dashboard/', 'localhost', fetcher)).rejects.toThrow('default.appsettings.json');
    expect(fetcher).toHaveBeenCalledTimes(1);
  });
  it('does not silently ignore server errors or malformed hostname JSON', async () => {
    const fetcher = vi.fn().mockResolvedValueOnce(Response.json({ ApiBaseUrl: '' })).mockResolvedValueOnce(new Response(null, { status: 500 }));
    await expect(loadRuntimeSettings('/dashboard/', 'localhost', fetcher)).rejects.toThrow('500');
    fetcher.mockResolvedValueOnce(Response.json({ ApiBaseUrl: '' })).mockResolvedValueOnce(new Response('<html>fallback</html>'));
    await expect(loadRuntimeSettings('/dashboard/', 'localhost', fetcher)).rejects.toThrow('JSON');
  });
  it.each([[], null, 'invalid'])('rejects invalid top-level settings: %j', async value => {
    const fetcher = vi.fn().mockResolvedValue(Response.json(value));
    await expect(loadRuntimeSettings('/dashboard/', 'localhost', fetcher)).rejects.toThrow('شیء');
  });
  it.each(['javascript:alert(1)', '//other.example.com', 'https://user:secret@example.com', 'https://api.example.com?key=secret', '/gateway?key=secret', 'file:///local'])('rejects unsafe API base URL: %s', api => {
    expect(() => configureSettings({ ApiBaseUrl: api })).toThrow();
  });
  it('rejects prototype keys and non-string API addresses', async () => {
    expect(() => configureSettings({ ApiBaseUrl: true })).toThrow();
    const fetcher = vi.fn().mockResolvedValueOnce(Response.json({ ApiBaseUrl: '' })).mockResolvedValueOnce(new Response('{"__proto__":{"polluted":true}}'));
    await expect(loadRuntimeSettings('/dashboard/', 'localhost', fetcher)).rejects.toThrow('کلید');
    expect(Object.prototype).not.toHaveProperty('polluted');
  });
  it('sends cookies and CSRF directly to the configured backend port', async () => {
    configureSettings({ ApiBaseUrl: 'http://localhost:5100/' });
    const fetcher = vi.fn().mockResolvedValueOnce(Response.json({ csrfToken: 'api-token' })).mockResolvedValueOnce(Response.json({}));
    vi.stubGlobal('fetch', fetcher);
    const client = new ApiClient(); await client.session(); await client.request('/roles', { name: 'Viewer' });
    expect(fetcher).toHaveBeenLastCalledWith('http://localhost:5100/api/dashboard/roles', expect.objectContaining({ credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'api-token' } }));
    expect(getRuntimeSettings().ApiBaseUrl).toBe('http://localhost:5100');
  });
});
