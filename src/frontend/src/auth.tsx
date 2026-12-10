import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from "react";
import { ApiClient } from "./api";
import type { Session } from "./types";

interface Auth {
  session: Session | null;
  ready: boolean;
  error: string;
  client: ApiClient;
  reloadKey: number;
  reloadData: () => void;
  can: (permission: string) => boolean;
  refresh: () => Promise<Session>;
  login: (
    username: string,
    password: string,
    totpCode?: string,
  ) => Promise<Session>;
  logout: () => Promise<void>;
}
const Context = createContext<Auth | null>(null);
export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(null);
  const [ready, setReady] = useState(false);
  const [error, setError] = useState("");
  const [reloadKey, setReloadKey] = useState(0);
  const epoch = useRef(0);
  const refreshRef = useRef<() => Promise<Session>>(undefined);
  const client = useMemo(
    () =>
      new ApiClient((status) => {
        epoch.current++;
        if (status === 401) setSession(null);
        else void refreshRef.current?.().catch(() => {});
      }),
    [],
  );
  const refresh = useCallback(async () => {
    const current = ++epoch.current;
    const value = await client.session();
    if (epoch.current === current) {
      setSession(value);
      setError("");
      setReady(true);
    }
    return value;
  }, [client]);
  useEffect(() => {
    refreshRef.current = refresh;
  }, [refresh]);
  useEffect(() => {
    let active = true;
    const check = () => {
      if (!document.hidden)
        void refresh().catch((e) => {
          if (active) {
            setError(e instanceof Error ? e.message : "ارتباط برقرار نشد.");
            setReady(true);
          }
        });
    };
    check();
    const timer = setInterval(check, 3000);
    document.addEventListener("visibilitychange", check);
    return () => {
      active = false;
      epoch.current++;
      clearInterval(timer);
      document.removeEventListener("visibilitychange", check);
    };
  }, [refresh]);
  async function login(username: string, password: string, totpCode?: string) {
    await client.session();
    await client.request("/login", { username, password, totpCode });
    return refresh();
  }
  async function logout() {
    try {
      await client.request("/logout", {});
      epoch.current++;
      setSession(null);
      await refresh();
    } catch (e) {
      setError(e instanceof Error ? e.message : "خروج انجام نشد.");
      throw e;
    }
  }
  return (
    <Context.Provider
      value={{
        session,
        ready,
        error,
        client,
        reloadKey,
        reloadData: () => setReloadKey((value) => value + 1),
        refresh,
        login,
        logout,
        can: (permission) => session?.permissions.includes(permission) ?? false,
      }}
    >
      {children}
    </Context.Provider>
  );
}
export function useAuth() {
  const auth = useContext(Context);
  if (!auth) throw new Error("AuthProvider is required.");
  return auth;
}
