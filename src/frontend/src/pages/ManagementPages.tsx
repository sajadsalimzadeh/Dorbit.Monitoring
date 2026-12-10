import { useState } from "react";
import { useAuth } from "../auth";
import { pages, permissionLabel } from "../routes";
import type { ApiKey, Role, RolesData, User, UsersData } from "../types";
import {
  Actions,
  AsyncForm,
  Card,
  Empty,
  field,
  Modal,
  ResourceStatus,
  useResource,
  when,
} from "../ui";
import { LoginBans, UserPolicyEditor } from "./SecurityPages";

export function UsersPage() {
  const { client, can } = useAuth(),
    resource = useResource<UsersData>("/users");
  const [editing, setEditing] = useState<User | "new" | null>(null),
    [resetting, setResetting] = useState<User | null>(null),
    [notice, setNotice] = useState("");
  const [policyUser, setPolicyUser] = useState("");
  return (
    <>
      <ResourceStatus {...resource} />
      {resource.data && (
        <Card
          title="کاربران"
          note="حساب جدید و حساب با رمز بازنشانی‌شده باید در ورود بعدی رمز خود را تغییر دهد."
          action={
            can("users.manage") && (
              <button className="primary" onClick={() => setEditing("new")}>
                افزودن کاربر
              </button>
            )
          }
        >
          <div className="table-scroll">
            <table>
              <thead>
                <tr>
                  <th>نام کاربری</th>
                  <th>نقش</th>
                  <th>وضعیت</th>
                  <th>تغییر رمز</th>
                  <th className="table-actions">عملیات</th>
                </tr>
              </thead>
              <tbody>
                {resource.data.users.map((user) => (
                  <tr key={user.id}>
                    <td>{user.username}</td>
                    <td>{user.roleName}</td>
                    <td>{user.enabled ? "فعال" : "غیرفعال"}</td>
                    <td>{user.mustChangePassword ? "اجباری" : "انجام شده"}</td>
                    <td className="table-actions">
                      {can("users.manage") && (
                        <>
                          <button
                            className="table-action"
                            onClick={() => setEditing(user)}
                          >
                            ویرایش
                          </button>
                          <button
                            className="table-action table-action-muted"
                            onClick={() => setResetting(user)}
                          >
                            بازنشانی رمز
                          </button>
                        </>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Card>
      )}
      {notice && (
        <p className="form-result success" role="status">
          {notice}
        </p>
      )}
      {editing && can("users.manage") && resource.data && (
        <Modal
          title={
            editing === "new" ? "افزودن کاربر" : `ویرایش ${editing.username}`
          }
          onClose={() => setEditing(null)}
        >
          <AsyncForm
            onSubmit={async (data) => {
              await client.request(
                editing === "new" ? "/users" : `/users/${editing.id}`,
                {
                  username: field(data, "username"),
                  roleId: Number(field(data, "roleId")),
                  enabled: data.has("enabled"),
                  password: editing === "new" ? field(data, "password") : null,
                },
              );
              setEditing(null);
              setNotice("کاربر ذخیره شد.");
              resource.reload();
            }}
          >
            <label htmlFor="user-name">نام کاربری</label>
            <input
              id="user-name"
              name="username"
              defaultValue={editing === "new" ? "" : editing.username}
              required
              minLength={3}
              maxLength={64}
              pattern="[a-zA-Z0-9_.\-]{3,64}"
              dir="ltr"
              autoComplete="off"
              autoFocus
            />
            <label htmlFor="user-role">نقش</label>
            <select
              id="user-role"
              name="roleId"
              defaultValue={editing === "new" ? "" : editing.roleId}
              required
            >
              <option value="" disabled>
                نقش را انتخاب کنید
              </option>
              {resource.data.roles.map((role) => (
                <option key={role.id} value={role.id}>
                  {role.name}
                </option>
              ))}
            </select>
            <label className="check-label">
              <input
                name="enabled"
                type="checkbox"
                defaultChecked={editing === "new" || editing.enabled}
              />
              حساب فعال
            </label>
            {editing === "new" && (
              <>
                <label htmlFor="user-password">
                  رمز اولیه (حداقل ۱۲ نویسه)
                </label>
                <input
                  id="user-password"
                  name="password"
                  type="password"
                  autoComplete="new-password"
                  required
                  minLength={12}
                  maxLength={128}
                />
              </>
            )}
            <Actions submit="ذخیرهٔ کاربر" onCancel={() => setEditing(null)} />
          </AsyncForm>
        </Modal>
      )}
      {resetting && can("users.manage") && (
        <Modal
          title={`بازنشانی رمز ${resetting.username}`}
          onClose={() => setResetting(null)}
        >
          <AsyncForm
            onSubmit={async (data) => {
              await client.request(`/users/${resetting.id}/reset-password`, {
                password: field(data, "password"),
              });
              setResetting(null);
              setNotice("رمز بازنشانی شد؛ تغییر رمز در ورود بعدی اجباری است.");
              resource.reload();
            }}
          >
            <label htmlFor="reset-password">رمز موقت جدید</label>
            <input
              id="reset-password"
              name="password"
              type="password"
              required
              minLength={12}
              maxLength={128}
              autoComplete="new-password"
              autoFocus
            />
            <Actions
              submit="بازنشانی و ابطال نشست‌ها"
              onCancel={() => setResetting(null)}
            />
          </AsyncForm>
        </Modal>
      )}
      <Card title="سیاست امنیتی کاربران">
        <label htmlFor="policy-user">کاربر</label>
        <select
          id="policy-user"
          value={policyUser}
          onChange={(e) => setPolicyUser(e.target.value)}
        >
          <option value="">انتخاب کاربر</option>
          {resource.data?.users.map((u) => (
            <option key={u.id} value={u.id}>
              {u.username}
            </option>
          ))}
        </select>
        {policyUser && can("users.manage") && (
          <UserPolicyEditor key={policyUser} id={Number(policyUser)} />
        )}
      </Card>
      <LoginBans />
    </>
  );
}
export function RoleEditor({
  role,
  permissions,
  onSave,
  onClose,
}: {
  role: Role | "new";
  permissions: string[];
  onSave: (name: string, permissions: string[]) => Promise<void>;
  onClose: () => void;
}) {
  const [selected, setSelected] = useState(
    role === "new" ? [] : role.permissions,
  );
  function toggle(permission: string, checked: boolean) {
    const page = permission.split(".")[0];
    setSelected((previous) =>
      checked
        ? [...new Set([...previous, permission, `${page}.view`])]
        : previous.filter(
            (p) =>
              p !== permission &&
              !(permission.endsWith(".view") && p.startsWith(`${page}.`)),
          ),
    );
  }
  return (
    <Modal
      title={role === "new" ? "افزودن نقش" : `ویرایش ${role.name}`}
      onClose={onClose}
      wide
    >
      <AsyncForm onSubmit={(data) => onSave(field(data, "name"), selected)}>
        <label htmlFor="role-name">نام نقش</label>
        <input
          id="role-name"
          name="name"
          defaultValue={role === "new" ? "" : role.name}
          required
          maxLength={64}
          autoFocus
        />
        <fieldset>
          <legend>مجوز مشاهدهٔ صفحات و اجرای عملیات</legend>
          <div className="permission-grid">
            {pages.map((page) => (
              <div className="permission-group" key={page.path}>
                <b>{page.title}</b>
                {permissions
                  .filter((p) => p.startsWith(`${page.path}.`))
                  .map((permission) => (
                    <label key={permission}>
                      <input
                        type="checkbox"
                        checked={selected.includes(permission)}
                        onChange={(e) => toggle(permission, e.target.checked)}
                        aria-label={permissionLabel(permission)}
                      />
                      {permissionLabel(permission).split(" / ")[1]}
                    </label>
                  ))}
              </div>
            ))}
          </div>
        </fieldset>
        <Actions submit="ذخیرهٔ نقش" onCancel={onClose} />
      </AsyncForm>
    </Modal>
  );
}
export function RolesPage() {
  const { client, can } = useAuth(),
    resource = useResource<RolesData>("/roles");
  const [editing, setEditing] = useState<Role | "new" | null>(null),
    [notice, setNotice] = useState("");
  return (
    <>
      <ResourceStatus {...resource} />
      {resource.data && (
        <Card
          title="نقش‌ها"
          note="هر کاربر یک نقش دارد. نقش مدیر شامل تمام مجوزهاست و قابل ویرایش نیست."
          action={
            can("roles.manage") && (
              <button className="primary" onClick={() => setEditing("new")}>
                افزودن نقش
              </button>
            )
          }
        >
          <div className="table-scroll">
            <table>
              <thead>
                <tr>
                  <th>نام نقش</th>
                  <th>مجوزها</th>
                  <th className="table-actions">عملیات</th>
                </tr>
              </thead>
              <tbody>
                {resource.data.roles.map((role) => (
                  <tr key={role.id}>
                    <td>{role.name}</td>
                    <td className="role-permissions-cell">
                      {role.permissions.map(permissionLabel).join("، ") ||
                        "بدون دسترسی"}
                    </td>
                    <td className="table-actions">
                      {role.isSystem
                        ? "محافظت‌شده"
                        : can("roles.manage") && (
                            <button
                              className="table-action"
                              onClick={() => setEditing(role)}
                            >
                              ویرایش
                            </button>
                          )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Card>
      )}
      {notice && (
        <p className="form-result success" role="status">
          {notice}
        </p>
      )}
      {editing && resource.data && can("roles.manage") && (
        <RoleEditor
          role={editing}
          permissions={resource.data.permissions}
          onClose={() => setEditing(null)}
          onSave={async (name, permissions) => {
            await client.request(
              editing === "new" ? "/roles" : `/roles/${editing.id}`,
              { name, permissions },
            );
            setEditing(null);
            setNotice("نقش ذخیره شد.");
            resource.reload();
          }}
        />
      )}
    </>
  );
}
export function KeysPage() {
  const { client, can } = useAuth(),
    resource = useResource<ApiKey[]>("/api-keys");
  const [token, setToken] = useState(""),
    [notice, setNotice] = useState(""),
    [revoking, setRevoking] = useState<ApiKey | null>(null);
  const [copyError, setCopyError] = useState(false);
  return (
    <>
      <ResourceStatus {...resource} />
      <Card
        title="مدیریت ApiKey"
        note="توکن فقط هنگام ساخت نمایش داده می‌شود. آن را برای استفاده به‌عنوان Bearer کپی کنید."
      >
        {can("keys.create") && (
          <AsyncForm
            onSubmit={async (data) => {
              setToken("");
              const result = await client.request<{ token: string }>(
                "/api-keys",
                {
                  name: field(data, "name"),
                  permissions: field(data, "permissions")
                    .split(",")
                    .map((p) => p.trim())
                    .filter(Boolean),
                  days: field(data, "days")
                    ? Number(field(data, "days"))
                    : null,
                },
              );
              setToken(result.token);
              setCopyError(false);
              setNotice(
                "کلید ساخته شد؛ توکن را کپی و در محل امن نگهداری کنید.",
              );
              resource.reload();
            }}
          >
            <label htmlFor="key-name">نام کلید</label>
            <input
              id="key-name"
              name="name"
              required
              maxLength={200}
              placeholder="grafana"
            />
            <label htmlFor="key-permissions">مجوزها (با کاما جدا کنید)</label>
            <input
              id="key-permissions"
              name="permissions"
              defaultValue="ingest"
              required
              dir="ltr"
            />
            <p className="helper">
              مجوز ingest برای ارسال هشدار از API و Grafana.
            </p>
            <label htmlFor="key-days">اعتبار به روز</label>
            <input
              id="key-days"
              name="days"
              type="number"
              min={0.01}
              step="any"
              max={3650}
              defaultValue={1}
            />
            <p className="helper">
              خالی یعنی عمر نامحدود؛ پس از ۳۰ دقیقه عدم فعالیت منقضی می‌شود.
            </p>
            <Actions submit="ساخت ApiKey" />
          </AsyncForm>
        )}
        {notice && (
          <p className="form-result success" role="status">
            {notice}
          </p>
        )}
        {token && can("keys.create") && (
          <div className="key-token-row">
            <input
              aria-label="توکن جدید"
              className="code"
              dir="ltr"
              readOnly
              value={token}
              onFocus={(e) => e.target.select()}
            />
            <button
              className="secondary"
              onClick={async () => {
                try {
                  if (!navigator.clipboard)
                    throw new Error("Clipboard unavailable");
                  await navigator.clipboard.writeText(token);
                  setNotice("توکن کپی شد.");
                } catch {
                  setCopyError(true);
                }
              }}
            >
              کپی توکن
            </button>
          </div>
        )}
        {copyError && (
          <p role="alert">توکن را از کادر بالا انتخاب و با Ctrl+C کپی کنید.</p>
        )}
        {resource.data &&
          (resource.data.length ? (
            <div className="table-scroll keys-table">
              <table>
                <thead>
                  <tr>
                    <th>نام</th>
                    <th>مجوزها</th>
                    <th>ساخت</th>
                    <th>انقضا</th>
                    <th>وضعیت</th>
                    <th className="table-actions">عملیات</th>
                  </tr>
                </thead>
                <tbody>
                  {resource.data.map((key) => (
                    <tr key={key.id}>
                      <td>{key.name}</td>
                      <td>{key.permissions.join(", ")}</td>
                      <td>{when(key.createdAt)}</td>
                      <td>{key.expiresAt ? when(key.expiresAt) : "نامحدود"}</td>
                      <td>
                        {key.revokedAt
                          ? "لغوشده"
                          : !key.active
                            ? "منقضی"
                            : "فعال"}
                      </td>
                      <td className="table-actions">
                        {can("keys.revoke") && !key.revokedAt && key.active && (
                          <button
                            className="revoke-button"
                            onClick={() => setRevoking(key)}
                          >
                            لغو دسترسی
                          </button>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : (
            <Empty>کلیدی ساخته نشده است.</Empty>
          ))}
      </Card>
      {revoking && can("keys.revoke") && (
        <Modal title="لغو دسترسی کلید" onClose={() => setRevoking(null)}>
          <p>دسترسی کلید «{revoking.name}» لغو شود؟</p>
          <AsyncForm
            onSubmit={async () => {
              await client.request(
                `/api-keys/${encodeURIComponent(revoking.id)}/revoke`,
                {},
              );
              setRevoking(null);
              setNotice("دسترسی کلید لغو شد.");
              resource.reload();
            }}
          >
            <Actions submit="لغو دسترسی" onCancel={() => setRevoking(null)} />
          </AsyncForm>
        </Modal>
      )}
    </>
  );
}
