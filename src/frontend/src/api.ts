import type { Session } from './types';
import { getRuntimeSettings } from './settings';

export class ApiError extends Error { constructor(public status: number, message: string) { super(message); } }
export class ApiClient {
  private csrf = '';
  private sessionRequest = 0;
  constructor(private onAuthError: (status: number) => void = () => {}, private readonly baseUrl = getRuntimeSettings().ApiBaseUrl) {}
  async session(signal?: AbortSignal): Promise<Session> {
    const request = ++this.sessionRequest;
    const state = await this.request<Session>('/session', undefined, signal);
    if (request === this.sessionRequest) this.csrf = state.csrfToken;
    return state;
  }
  async request<T = void>(path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
    const response = await fetch(`${this.baseUrl}/api/dashboard${path}`, {
      method: body === undefined ? 'GET' : 'POST', credentials: 'include', cache: 'no-store', signal,
      headers: body === undefined ? {} : { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': this.csrf },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    const text = await response.text();
    let data: unknown;
    try { data = text ? JSON.parse(text) : undefined; } catch { data = undefined; }
    if (!response.ok) {
      if (path !== '/login' && path !== '/session' && (response.status === 401 || response.status === 403)) this.onAuthError(response.status);
      const error = data && typeof data === 'object' && 'error' in data ? String(data.error) :
        response.status === 401 ? 'جلسهٔ ورود پایان یافته؛ دوباره وارد شوید.' :
        response.status === 403 ? 'اجازهٔ دسترسی به این بخش را ندارید.' :
        response.status === 429 ? 'تعداد تلاش‌ها زیاد است؛ یک دقیقه صبر کنید.' : `درخواست انجام نشد (${response.status}).`;
      throw new ApiError(response.status, error);
    }
    return data as T;
  }
}
