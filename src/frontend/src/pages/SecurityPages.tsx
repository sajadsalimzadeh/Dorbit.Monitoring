import { useEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { useAuth } from "../auth";
import { AsyncForm, Card, field, ResourceStatus, useResource } from "../ui";

interface Contact {
  email: string | null;
  emailVerified: boolean;
  mobile: string | null;
  mobileVerified: boolean;
  mfaEnabled: boolean;
}
interface Session {
  id: string;
  ip: string;
  device: string;
  createdAt: number;
  lastSeen: number;
  expiresAt: number | null;
}
interface Policy {
  allowedNetworks: string[];
  maxTokens: number;
  tokenHours: number | null;
  roleExpiresAt: string | null;
}
interface Ban {
  ip: string;
  failedAttempts: number;
  expiresAt: number;
}
const date = (seconds: number) =>
  new Date(seconds * 1000).toLocaleString("fa-IR");

// Polling reads never renew the idle timer. Only real input sends a throttled heartbeat.
export function ActivityTracker() {
  const { client, session } = useAuth();
  const last = useRef(0);
  useEffect(() => {
    if (!session?.authenticated || session.mustChangePassword) return;
    const activity = () => {
      if (Date.now() - last.current < 60000) return;
      last.current = Date.now();
      void client.request("/activity", {}).catch(() => {});
    };
    window.addEventListener("pointerdown", activity);
    window.addEventListener("keydown", activity);
    window.addEventListener("scroll", activity, true);
    return () => {
      window.removeEventListener("pointerdown", activity);
      window.removeEventListener("keydown", activity);
      window.removeEventListener("scroll", activity, true);
    };
  }, [client, session?.authenticated, session?.mustChangePassword]);
  return null;
}

export function AccountPage() {
  const { client, refresh } = useAuth();
  const account = useResource<Contact>("/account", false),
    sessions = useResource<Session[]>("/sessions");
  const [setup, setSetup] = useState<{ secret: string; uri: string } | null>(
    null,
  );
  const [challenge, setChallenge] = useState<{
    id: string;
    channel: string;
  } | null>(null);
  const [token, setToken] = useState("");
  return (
    <main className="account-view">
      <Link to="/">بازگشت به داشبورد</Link>
      <ResourceStatus {...account} />
      <Card title="امنیت حساب و راه‌های بازیابی">
        <p>
          ایمیل: {account.data?.email ?? "ثبت نشده"}{" "}
          {account.data?.emailVerified && "✓ تأییدشده"}
        </p>
        <p>
          موبایل: {account.data?.mobile ?? "ثبت نشده"}{" "}
          {account.data?.mobileVerified && "✓ تأییدشده"}
        </p>
        <AsyncForm
          onSubmit={async (data) => {
            const channel = field(data, "channel");
            const result = await client.request<{ challengeId: string }>(
              "/contacts/request",
              { channel, destination: field(data, "destination") },
            );
            setChallenge({ id: result.challengeId, channel });
          }}
        >
          <label>
            نوع تماس
            <select name="channel">
              <option value="email">ایمیل</option>
              <option value="mobile">شماره موبایل</option>
            </select>
          </label>
          <label>
            آدرس ایمیل یا شماره با کد کشور
            <input name="destination" dir="ltr" required maxLength={254} />
          </label>
          <button className="primary">ارسال کد تأیید</button>
        </AsyncForm>
        {challenge && (
          <AsyncForm
            onSubmit={async (data) => {
              await client.request("/contacts/confirm", {
                channel: challenge.channel,
                challengeId: challenge.id,
                code: field(data, "code"),
              });
              setChallenge(null);
              account.reload();
            }}
          >
            <label>
              کد تأیید
              <input
                name="code"
                required
                pattern="[0-9]{6}"
                autoComplete="one-time-code"
              />
            </label>
            <button className="primary">تأیید تماس</button>
          </AsyncForm>
        )}
      </Card>
      <Card
        title="Google Authenticator"
        note="پس از فعال‌سازی یا غیرفعال‌سازی، همه نشست‌ها باطل می‌شوند. ساعت دستگاه باید دقیق باشد."
      >
        <p>
          {account.data?.mfaEnabled
            ? "احراز هویت دومرحله‌ای فعال است."
            : "احراز هویت دومرحله‌ای غیرفعال است."}
        </p>
        {!account.data?.mfaEnabled && (
          <AsyncForm
            onSubmit={async () =>
              setSetup(await client.request("/mfa/setup", {}))
            }
          >
            <button className="secondary">دریافت کلید فعال‌سازی</button>
          </AsyncForm>
        )}
        {setup && (
          <>
            <p>
              در Google Authenticator گزینه ورود دستی کلید را انتخاب کنید؛ نوع
              کلید زمان‌محور است.
            </p>
            <input
              aria-label="کلید Authenticator"
              readOnly
              value={setup.secret}
              dir="ltr"
            />
            <p dir="ltr">{setup.uri}</p>
            <AsyncForm
              onSubmit={async (data) => {
                await client.request("/mfa/confirm", {
                  code: field(data, "code"),
                });
                await refresh();
              }}
            >
              <label>
                کد فعال‌سازی
                <input name="code" pattern="[0-9]{6}" required />
              </label>
              <button className="primary">فعال‌سازی</button>
            </AsyncForm>
          </>
        )}
        {account.data?.mfaEnabled && (
          <AsyncForm
            onSubmit={async (data) => {
              await client.request("/mfa/disable", {
                code: field(data, "code"),
              });
              await refresh();
            }}
          >
            <label>
              کد Authenticator
              <input name="code" pattern="[0-9]{6}" required />
            </label>
            <button className="secondary">غیرفعال‌سازی MFA</button>
          </AsyncForm>
        )}
      </Card>
      <Card title="نشست‌ها و توکن‌های فعال">
        <ResourceStatus {...sessions} />
        {sessions.data?.map((s) => (
          <div key={s.id}>
            <p dir="ltr">
              {s.ip} — {s.device}
            </p>
            <p>
              ساخت: {date(s.createdAt)}؛ آخرین فعالیت: {date(s.lastSeen)}؛
              انقضا: {s.expiresAt ? date(s.expiresAt) : "بدون انقضای مطلق"}
            </p>
            <AsyncForm
              onSubmit={async () => {
                await client.request("/sessions/revoke", { id: s.id });
                sessions.reload();
                await refresh();
              }}
            >
              <button className="secondary">لغو این نشست</button>
            </AsyncForm>
          </div>
        ))}
        <AsyncForm
          onSubmit={async () => {
            await client.request("/sessions/revoke", { id: null });
            await refresh();
          }}
        >
          <button className="primary">خروج از تمام دستگاه‌ها</button>
        </AsyncForm>
      </Card>
      <Card
        title="ساخت توکن شخصی"
        note="عمر و سقف تعداد توکن را مدیر تعیین می‌کند. توکن فقط همین‌جا نمایش داده می‌شود."
      >
        <AsyncForm
          onSubmit={async (data) => {
            const result = await client.request<{ token: string }>("/tokens", {
              totpCode: field(data, "code"),
            });
            setToken(result.token);
            sessions.reload();
          }}
        >
          <label>
            کد Authenticator (در صورت فعال بودن)
            <input name="code" pattern="[0-9]{6}" />
          </label>
          <button className="primary">ساخت توکن</button>
        </AsyncForm>
        {token && (
          <textarea aria-label="توکن شخصی" readOnly value={token} dir="ltr" />
        )}
      </Card>
    </main>
  );
}

export function UserPolicyEditor({ id }: { id: number }) {
  const { client } = useAuth();
  const policy = useResource<Policy>(`/users/${id}/policy`, false);
  const [saved, setSaved] = useState(false);
  return (
    <>
      <ResourceStatus {...policy} />
      {policy.data && (
        <AsyncForm
          key={id}
          onSubmit={async (data) => {
            await client.request(`/users/${id}/policy`, {
              allowedNetworks: field(data, "networks")
                .split(/[\n,]+/)
                .map((x) => x.trim())
                .filter(Boolean),
              maxTokens: Number(field(data, "maxTokens")),
              tokenHours: field(data, "hours")
                ? Number(field(data, "hours"))
                : null,
              roleExpiresAt: field(data, "expires")
                ? new Date(field(data, "expires")).toISOString()
                : null,
            });
            setSaved(true);
            policy.reload();
          }}
        >
          <p>تغییر این تنظیمات، نشست‌ها و توکن‌های فعلی کاربر را لغو می‌کند.</p>
          <label>
            IP یا CIDRهای مجاز (هر خط یک مورد؛ خالی یعنی بدون محدودیت)
            <textarea
              name="networks"
              defaultValue={policy.data.allowedNetworks.join("\n")}
              dir="ltr"
            />
          </label>
          <label>
            حداکثر توکن فعال
            <input
              name="maxTokens"
              type="number"
              min={1}
              max={1000}
              defaultValue={policy.data.maxTokens}
              required
            />
          </label>
          <label>
            عمر توکن به ساعت (خالی یعنی نامحدود)
            <input
              name="hours"
              type="number"
              min={0.01}
              step="any"
              max={87600}
              defaultValue={policy.data.tokenHours ?? ""}
            />
          </label>
          <label>
            انقضای نقش (زمان محلی؛ خالی یعنی نامحدود)
            <input
              name="expires"
              type="datetime-local"
              defaultValue={
                policy.data.roleExpiresAt
                  ? new Date(
                      new Date(policy.data.roleExpiresAt).getTime() -
                        new Date().getTimezoneOffset() * 60000,
                    )
                      .toISOString()
                      .slice(0, 16)
                  : ""
              }
            />
          </label>
          <button className="primary">ذخیره تنظیمات امنیتی</button>
          {saved && <p role="status">ذخیره شد.</p>}
        </AsyncForm>
      )}
    </>
  );
}

export function LoginBans() {
  const { client, can } = useAuth();
  const bans = useResource<Ban[]>("/login-bans");
  return (
    <Card title="IPهای مسدودشده برای ورود">
      <ResourceStatus {...bans} />
      {bans.data?.length === 0 && <p>IP مسدودشده‌ای وجود ندارد.</p>}
      {bans.data?.map((b) => (
        <div key={b.ip}>
          <p>
            {b.ip}؛ {b.failedAttempts} تلاش؛ پایان: {date(b.expiresAt)}
          </p>
          {can("users.manage") && (
            <AsyncForm
              onSubmit={async () => {
                await client.request("/login-bans/release", { ip: b.ip });
                bans.reload();
              }}
            >
              <button className="secondary">آزادسازی IP</button>
            </AsyncForm>
          )}
        </div>
      ))}
    </Card>
  );
}

export function RecoveryPage() {
  const { client } = useAuth();
  const [challenge, setChallenge] = useState(""),
    [done, setDone] = useState(false);
  return (
    <section className="password-view">
      <Card title="بازیابی رمز عبور">
        <p>کد فقط به شماره یا ایمیل تأییدشده حساب ارسال می‌شود.</p>
        <AsyncForm
          onSubmit={async (data) => {
            await client.session();
            const result = await client.request<{ challengeId: string }>(
              "/recovery/request",
              {
                username: field(data, "username"),
                channel: field(data, "channel"),
              },
            );
            setChallenge(result.challengeId);
          }}
        >
          <label>
            نام کاربری
            <input name="username" maxLength={64} required />
          </label>
          <label>
            روش بازیابی
            <select name="channel">
              <option value="email">ایمیل</option>
              <option value="mobile">پیامک</option>
            </select>
          </label>
          <button className="primary">درخواست کد</button>
        </AsyncForm>
        {challenge && (
          <AsyncForm
            onSubmit={async (data) => {
              await client.request("/recovery/confirm", {
                challengeId: challenge,
                code: field(data, "code"),
                newPassword: field(data, "password"),
              });
              setDone(true);
              setChallenge("");
            }}
          >
            <p>اگر حساب و تماس تأییدشده موجود باشد، کد ارسال می‌شود.</p>
            <label>
              کد بازیابی
              <input
                name="code"
                pattern="[0-9]{6}"
                required
                autoComplete="one-time-code"
              />
            </label>
            <label>
              رمز جدید
              <input
                name="password"
                type="password"
                minLength={12}
                maxLength={128}
                required
                autoComplete="new-password"
              />
            </label>
            <button className="primary">تغییر رمز</button>
          </AsyncForm>
        )}
        {done && <p role="status">رمز تغییر کرد.</p>}
        <Link to="/login">بازگشت به ورود</Link>
      </Card>
    </section>
  );
}
