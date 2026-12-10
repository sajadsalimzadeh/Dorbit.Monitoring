import { useEffect, useId, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useAuth } from './auth';

export const fmt = (value: number | undefined | null) => new Intl.NumberFormat('fa-IR').format(value ?? 0);
export const when = (value: string | null | undefined) => value ? new Date(value).toLocaleString('fa-IR', { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' }) : '—';
export const providerNames: Record<string, string> = { http: 'HTTP', slack: 'Slack', email: 'Email' };
export const labels: Record<string, string> = { Queued: 'منتظر ارسال', Processing: 'در حال ارسال', Delivered: 'موفق', Failed: 'ناموفق', PartialFailure: 'موفقیت جزئی', Interrupted: 'متوقف‌شده', Pending: 'در انتظار', Sending: 'در حال ارسال', RetryScheduled: 'در انتظار تلاش مجدد', Skipped: 'غیرفعال؛ رد شد', Running: 'در حال بررسی', Success: 'بررسی موفق', Timeout: 'پایان مهلت', Stopped: 'متوقف', Healthy: 'اعتبار کافی', Suppressed: 'مهار هشدار تکراری' };
export function Badge({ status }: { status: string }) {
  const tone = ['Delivered', 'Success', 'Healthy'].includes(status) ? 'good' : ['Failed', 'PartialFailure', 'Interrupted', 'Timeout'].includes(status) ? 'bad' : ['Processing', 'Sending', 'Running'].includes(status) ? 'working' : ['Queued', 'RetryScheduled', 'Suppressed'].includes(status) ? 'pending' : 'neutral';
  return <span className={`chip ${tone}`}>{labels[status] ?? status}</span>;
}
export function Empty({ children }: { children: ReactNode }) { return <div className="empty-state"><div className="empty-icon">☷</div>{children}</div>; }
export function ErrorMessage({ error }: { error: string }) { return error ? <div className="banner danger" role="alert">{error}</div> : null; }
export function Card({ title, note, action, children, className = '' }: { title: string; note?: string; action?: ReactNode; children?: ReactNode; className?: string }) { return <section className={`card ${className}`}><div className="card-heading"><div><h2>{title}</h2>{note && <p className="muted">{note}</p>}</div>{action}</div>{children}</section>; }
export function Modal({ title, onClose, wide, children }: { title: string; onClose: () => void; wide?: boolean; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  useEffect(() => {
    const dialog = ref.current!;
    const previous = document.activeElement as HTMLElement | null;
    dialog.showModal();
    (dialog.querySelector<HTMLElement>('input:not([type="hidden"]), select, textarea') ?? dialog.querySelector('button'))?.focus();
    return () => { dialog.close(); if (previous?.isConnected) previous.focus(); };
  }, []);
  return <dialog ref={ref} className={`management-dialog ${wide ? 'role-dialog' : ''}`} aria-labelledby={titleId} onCancel={e => { e.preventDefault(); onClose(); }}>
    <div className="dialog-header"><h2 id={titleId}>{title}</h2><button className="text-button" type="button" onClick={onClose} aria-label={`بستن ${title}`}>بستن</button></div><div className="dialog-body">{children}</div>
  </dialog>;
}
export function AsyncForm({ onSubmit, children, className }: { onSubmit: (data: FormData) => Promise<void>; children: ReactNode; className?: string }) {
  const [busy, setBusy] = useState(false), [error, setError] = useState('');
  const pending = useRef(false);
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); if (pending.current) return;
    const data = new FormData(event.currentTarget);
    pending.current = true; setBusy(true); setError('');
    try { await onSubmit(data); } catch (e) { setError(e instanceof Error ? e.message : 'درخواست انجام نشد.'); }
    finally { pending.current = false; setBusy(false); }
  }
  return <form onSubmit={submit} className={className} aria-busy={busy}><fieldset disabled={busy}>{children}</fieldset>{error && <p className="form-result error" role="alert">{error}</p>}</form>;
}
export const field = (data: FormData, name: string) => String(data.get(name) ?? '');
export function Actions({ submit, onCancel }: { submit: string; onCancel?: () => void }) { return <div className="dialog-actions"><button className="primary" type="submit">{submit}</button>{onCancel && <button className="secondary" type="button" onClick={onCancel}>انصراف</button>}</div>; }
export function useResource<T>(path: string, poll = true) {
  const { client, reloadKey } = useAuth();
  const [data, setData] = useState<T>(), [error, setError] = useState(''), [revision, setRevision] = useState(0);
  useEffect(() => {
    const controller = new AbortController(); let timer: ReturnType<typeof setTimeout>;
    async function load() {
      try { const result = await client.request<T>(path, undefined, controller.signal); if (!controller.signal.aborted) { setData(result); setError(''); } }
      catch (e) { if (!controller.signal.aborted) setError(e instanceof Error ? e.message : 'ارتباط برقرار نشد.'); }
      finally { if (poll && !controller.signal.aborted) timer = setTimeout(() => { if (!document.hidden) void load(); else timer = setTimeout(load, 3000); }, 3000); }
    }
    void load(); return () => { controller.abort(); clearTimeout(timer); };
  }, [client, path, poll, revision, reloadKey]);
  return { data, error, reload: () => setRevision(value => value + 1) };
}
export function ResourceStatus({ data, error, reload }: { data: unknown; error: string; reload: () => void }) { return <>{error && <><ErrorMessage error={error}/><button className="secondary" onClick={reload}>تلاش مجدد</button></>}{!data && !error && <p role="status">در حال دریافت اطلاعات…</p>}</>; }
export function Icon({ name }: { name: string }) {
  const paths: Record<string, ReactNode> = {
    overview: <><rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/><rect x="14" y="14" width="7" height="7"/></>,
    tests: <><path d="m22 2-7 20-4-9-9-4Z"/><path d="M22 2 11 13"/></>,
    queue: <><path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/></>,
    services: <><circle cx="12" cy="12" r="9"/><path d="M12 6v6l4 2"/></>,
    keys: <><circle cx="8" cy="8" r="5"/><path d="m11.5 11.5 9 9M16 16l3-3m0 6 3-3"/></>,
    users: <><circle cx="9" cy="8" r="3"/><path d="M3 21v-2a6 6 0 0 1 12 0v2M16 5a3 3 0 0 1 0 6M21 21v-2a6 6 0 0 0-4-5.65"/></>,
    roles: <><path d="m12 3 8 3v6c0 5-8 9-8 9s-8-4-8-9V6Z"/><path d="m8.5 12 2.5 2.5 4.5-5"/></>,
  };
  return <span className="nav-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round">{paths[name]}</svg></span>;
}
