import { Component, type ReactNode } from "react";
import {
  Link,
  Navigate,
  NavLink,
  Outlet,
  Route,
  Routes,
  useLocation,
} from "react-router-dom";
import { AuthProvider, useAuth } from "./auth";
import { pages, firstPage, type Page } from "./routes";
import { ErrorMessage, Icon } from "./ui";
import { LoginPage, PasswordPage } from "./pages/AuthPages";
import { KeysPage, RolesPage, UsersPage } from "./pages/ManagementPages";
import { OverviewPage, QueuePage, ServicesPage } from "./pages/MonitoringPages";
import { TestsPage } from "./pages/TestsPage";
import {
  AccountPage,
  ActivityTracker,
  RecoveryPage,
} from "./pages/SecurityPages";

function Protected({
  permission,
  allowPassword = false,
  children,
}: {
  permission?: string;
  allowPassword?: boolean;
  children?: ReactNode;
}) {
  const { session, can } = useAuth(),
    location = useLocation();
  if (!session?.authenticated)
    return (
      <Navigate
        to="/login"
        state={{ from: location.pathname + location.search }}
        replace
      />
    );
  if (session.mustChangePassword && !allowPassword)
    return <Navigate to="/password" replace />;
  if (permission && !can(permission)) return <AccessDenied />;
  return children ?? <Outlet />;
}
function Landing() {
  const { session } = useAuth();
  return (
    <Navigate
      to={
        session?.authenticated
          ? session.mustChangePassword
            ? "/password"
            : firstPage(session.permissions)
          : "/login"
      }
      replace
    />
  );
}
function AccessDenied() {
  return (
    <section className="card">
      <h1>دسترسی ندارید</h1>
      <p>برای دریافت دسترسی به این صفحه با مدیر سامانه تماس بگیرید.</p>
      <Link className="text-button" to="/">
        بازگشت
      </Link>
    </section>
  );
}
function Layout() {
  const { session, can, logout, error, refresh, reloadData } = useAuth(),
    location = useLocation();
  const page = pages.find((page) => `/${page.path}` === location.pathname);
  return (
    <div className="app-layout">
      <aside className="sidebar">
        <Link to="/" className="brand">
          <span className="brand-mark">D</span>
          <div>
            <b>DORBIT</b>
            <small>مرکز مانیتورینگ</small>
          </div>
        </Link>
        <p className="nav-caption">فضای کاری</p>
        <nav aria-label="بخش‌های داشبورد">
          {pages
            .filter((page) => can(`${page.path}.view`))
            .map((page) => (
              <NavLink
                key={page.path}
                to={`/${page.path}`}
                className={({ isActive }) =>
                  `nav-item ${isActive ? "active" : ""}`
                }
              >
                <Icon name={page.path} />
                {page.title}
              </NavLink>
            ))}
        </nav>
        <div className="sidebar-foot">
          <span className="status-dot" />
          به‌روزرسانی خودکار هر ۳ ثانیه<p>تاریخچهٔ این اجرای برنامه</p>
        </div>
      </aside>
      <div className="workspace">
        <header className="topbar">
          <div className="breadcrumb">
            Dorbit <span>/</span>
            <b>{page?.title ?? "داشبورد"}</b>
          </div>
          <div className="top-actions">
            <span>{session?.username}</span>
            <Link className="text-button" to="/password">
              تغییر رمز
            </Link>
            <button
              className="text-button"
              onClick={() => void logout().catch(() => {})}
            >
              خروج از حساب
            </button>
          </div>
        </header>
        <main>
          <Link className="text-button" to="/account">
            امنیت حساب، تماس‌ها و نشست‌ها
          </Link>
          {page && (
            <div className="page-heading">
              <div>
                <p className="eyebrow">MONITORING WORKSPACE</p>
                <h1>{page.title}</h1>
                <p className="muted">{page.description}</p>
              </div>
              <div className="refresh-group">
                <span className="connection">به‌روزرسانی خودکار</span>
                <button className="secondary" onClick={reloadData}>
                  به‌روزرسانی
                </button>
              </div>
            </div>
          )}
          {error && (
            <>
              <ErrorMessage error={error} />
              <button
                className="secondary"
                onClick={() => void refresh().catch(() => {})}
              >
                تلاش مجدد
              </button>
            </>
          )}
          <Outlet />
          <footer className="page-footer">
            <span>DORBIT MONITORING</span>
            <span>مرکز مانیتورینگ</span>
          </footer>
        </main>
      </div>
    </div>
  );
}
function AppRoutes() {
  const { ready } = useAuth(),
    location = useLocation();
  if (!ready)
    return (
      <p className="startup" role="status">
        در حال اتصال…
      </p>
    );
  const components: Record<Page, ReactNode> = {
    overview: <OverviewPage />,
    tests: <TestsPage key={location.search} />,
    queue: <QueuePage />,
    services: <ServicesPage />,
    keys: <KeysPage />,
    users: <UsersPage />,
    roles: <RolesPage />,
  };
  return (
    <>
      <ActivityTracker />
      <Routes>
        <Route index element={<Landing />} />
        <Route path="login" element={<LoginPage />} />
        <Route path="recovery" element={<RecoveryPage />} />
        <Route
          path="account"
          element={
            <Protected>
              <AccountPage />
            </Protected>
          }
        />
        <Route
          path="password"
          element={
            <Protected allowPassword>
              <PasswordPage />
            </Protected>
          }
        />
        <Route
          element={
            <Protected>
              <Layout />
            </Protected>
          }
        >
          {pages.map((page) => (
            <Route
              key={page.path}
              path={page.path}
              element={
                <Protected permission={`${page.path}.view`}>
                  {components[page.path]}
                </Protected>
              }
            />
          ))}
          <Route path="no-access" element={<AccessDenied />} />
          <Route
            path="*"
            element={
              <section className="card">
                <h1>صفحه پیدا نشد</h1>
                <Link to="/">بازگشت به داشبورد</Link>
              </section>
            }
          />
        </Route>
      </Routes>
    </>
  );
}
class ErrorBoundary extends Component<
  { children: ReactNode },
  { failed: boolean }
> {
  state = { failed: false };
  static getDerivedStateFromError() {
    return { failed: true };
  }
  render() {
    return this.state.failed ? (
      <main>
        <h1>نمایش صفحه با خطا روبه‌رو شد.</h1>
        <button className="primary" onClick={() => window.location.reload()}>
          بارگذاری دوباره
        </button>
      </main>
    ) : (
      this.props.children
    );
  }
}
export default function App() {
  return (
    <ErrorBoundary>
      <AuthProvider>
        <AppRoutes />
      </AuthProvider>
    </ErrorBoundary>
  );
}
