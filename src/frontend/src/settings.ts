export interface RuntimeSettings extends Record<string, unknown> { ApiBaseUrl: string }
let current: RuntimeSettings = { ApiBaseUrl: '' };
export const getRuntimeSettings = () => current;

function object(value: unknown): value is Record<string, unknown> { return value !== null && typeof value === 'object' && !Array.isArray(value); }
function merge(base: Record<string, unknown>, override: Record<string, unknown>, depth = 0): Record<string, unknown> {
  if (depth > 20) throw new Error('عمق تنظیمات بیش از حد مجاز است.');
  const result = { ...base };
  for (const [key, value] of Object.entries(override)) {
    if (['__proto__', 'constructor', 'prototype'].includes(key)) throw new Error('کلید نامعتبر در تنظیمات.');
    result[key] = object(value) ? merge(object(result[key]) ? result[key] : {}, value, depth + 1) : value;
  }
  return result;
}
export function configureSettings(settings: Record<string, unknown>): RuntimeSettings {
  if (typeof settings.ApiBaseUrl !== 'string') throw new Error('ApiBaseUrl در تنظیمات باید یک رشته باشد.');
  const api = settings.ApiBaseUrl.trim().replace(/\/+$/, '');
  if (api) {
    if (api.startsWith('/') && !api.startsWith('//')) {
      if (/[?#\\]/.test(api)) throw new Error('ApiBaseUrl معتبر نیست.');
    } else {
      let url: URL;
      try { url = new URL(api); } catch { throw new Error('ApiBaseUrl باید آدرس HTTP/HTTPS یا مسیر نسبی باشد.'); }
      if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password || url.search || url.hash)
        throw new Error('ApiBaseUrl معتبر نیست.');
    }
  }
  current = Object.freeze({ ...settings, ApiBaseUrl: api });
  return current;
}
export async function loadRuntimeSettings(base = import.meta.env.BASE_URL, hostname = window.location.hostname, fetcher: typeof fetch = fetch): Promise<RuntimeSettings> {
  async function read(file: string, optional: boolean) {
    const response = await fetcher(`${base.replace(/\/?$/, '/')}${file}`, { cache: 'no-store', credentials: 'omit', headers: { Accept: 'application/json' } });
    if (optional && response.status === 404) return {};
    if (!response.ok) throw new Error(`بارگذاری ${file} انجام نشد (${response.status}).`);
    let value: unknown;
    try { value = await response.json(); } catch { throw new Error(`فایل ${file} JSON معتبر نیست.`); }
    if (!object(value)) throw new Error(`فایل ${file} باید شامل یک شیء تنظیمات باشد.`);
    return value;
  }
  const defaults = await read('default.appsettings.json', false);
  const host = await read(`${encodeURIComponent(hostname.toLowerCase())}.appsettings.json`, true);
  return configureSettings(merge(defaults, host));
}
