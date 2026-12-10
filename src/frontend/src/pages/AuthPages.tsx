import { Link, Navigate, useLocation, useNavigate } from "react-router-dom";
import { useAuth } from "../auth";
import { firstPage } from "../routes";
import { AsyncForm, ErrorMessage, field } from "../ui";

export function LoginPage() {
  const auth = useAuth(),
    location = useLocation(),
    navigate = useNavigate();
  const requested = (location.state as { from?: string } | null)?.from;
  const next =
    requested?.startsWith("/") &&
    !requested.startsWith("//") &&
    !["/login", "/password"].includes(requested)
      ? requested
      : firstPage(auth.session?.permissions ?? []);
  if (auth.session?.authenticated)
    return (
      <Navigate
        to={auth.session.mustChangePassword ? "/password" : next}
        replace
      />
    );
  return (
    <section className="login-view">
      <div className="login-intro">
        <span className="brand-mark">D</span>
        <p className="eyebrow">DORBIT / MONITORING</p>
        <h1>
          نبض ارسال‌ها،
          <br />
          در یک نگاه.
        </h1>
        <p>
          صف پیام‌ها را ببینید، مسیر ارسال را دنبال کنید و سرویس‌ها را با ورودی
          دلخواه آزمایش کنید.
        </p>
        <div className="intro-line">
          <span className="pulse" />
          صف، مقصدها و سرویس‌های پس‌زمینه
        </div>
      </div>
      <div className="login-panel">
        <AsyncForm
          className="login-card"
          onSubmit={async (data) => {
            const session = await auth.login(
              field(data, "username"),
              field(data, "password"),
              field(data, "totpCode"),
            );
            navigate(
              session.mustChangePassword
                ? "/password"
                : requested && next === requested
                  ? next
                  : firstPage(session.permissions),
              { replace: true },
            );
          }}
        >
          <span className="eyebrow">ورود به مرکز کنترل</span>
          <h2>خوش آمدید</h2>
          <p className="muted">با حساب کاربری خود وارد شوید.</p>
          <ErrorMessage error={auth.error} />
          {location.state?.passwordChanged && (
            <p role="status">رمز تغییر کرد؛ با رمز جدید وارد شوید.</p>
          )}
          <label htmlFor="username">نام کاربری</label>
          <input
            id="username"
            name="username"
            autoComplete="username"
            dir="ltr"
            required
            maxLength={64}
            autoFocus
          />
          <label htmlFor="password">رمز عبور</label>
          <input
            id="password"
            name="password"
            type="password"
            autoComplete="current-password"
            dir="ltr"
            required
            maxLength={128}
          />
          <label htmlFor="totp-code">
            کد Google Authenticator (اگر فعال کرده‌اید)
          </label>
          <input
            id="totp-code"
            name="totpCode"
            inputMode="numeric"
            autoComplete="one-time-code"
            pattern="[0-9]{6}"
            maxLength={6}
          />
          <button className="primary" type="submit">
            ورود به داشبورد
          </button>
          <Link to="/recovery">بازیابی رمز عبور</Link>
          <small>برای دریافت حساب با مدیر سامانه تماس بگیرید.</small>
        </AsyncForm>
      </div>
    </section>
  );
}
export function PasswordPage() {
  const auth = useAuth(),
    navigate = useNavigate();
  return (
    <section className="password-view">
      <AsyncForm
        className="login-card"
        onSubmit={async (data) => {
          if (field(data, "newPassword") !== field(data, "confirm"))
            throw new Error("تکرار رمز جدید یکسان نیست.");
          await auth.client.request("/password", {
            currentPassword: field(data, "currentPassword"),
            newPassword: field(data, "newPassword"),
          });
          await auth.refresh();
          navigate("/login", {
            replace: true,
            state: { passwordChanged: true },
          });
        }}
      >
        <h1>تغییر رمز عبور</h1>
        <ErrorMessage error={auth.error} />
        <p className="muted">
          {auth.session?.mustChangePassword
            ? "برای ادامه، رمز اولیه یا بازنشانی‌شده را تغییر دهید."
            : "پس از تغییر رمز، همهٔ نشست‌ها پایان می‌یابند و باید دوباره وارد شوید."}
        </p>
        <label htmlFor="current-password">رمز فعلی</label>
        <input
          id="current-password"
          name="currentPassword"
          type="password"
          autoComplete="current-password"
          required
          maxLength={128}
          autoFocus
        />
        <label htmlFor="new-password">رمز جدید (۱۲ تا ۱۲۸ نویسه)</label>
        <input
          id="new-password"
          name="newPassword"
          type="password"
          autoComplete="new-password"
          required
          minLength={12}
          maxLength={128}
        />
        <label htmlFor="confirm-password">تکرار رمز جدید</label>
        <input
          id="confirm-password"
          name="confirm"
          type="password"
          autoComplete="new-password"
          required
          minLength={12}
          maxLength={128}
        />
        <button className="primary" type="submit">
          ذخیرهٔ رمز و ورود مجدد
        </button>
        <div className="auth-actions">
          {!auth.session?.mustChangePassword && (
            <Link
              className="secondary"
              to={firstPage(auth.session?.permissions ?? [])}
            >
              بازگشت
            </Link>
          )}
          <button
            className="text-button"
            type="button"
            onClick={() =>
              void auth
                .logout()
                .then(() => navigate("/login"))
                .catch(() => {})
            }
          >
            خروج از حساب
          </button>
        </div>
      </AsyncForm>
    </section>
  );
}
