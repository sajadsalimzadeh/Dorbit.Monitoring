export interface Session { authenticated: boolean; username: string | null; mustChangePassword: boolean; permissions: string[]; csrfToken: string }
export interface Attempt { number: number; startedAt: string; completedAt: string | null; status: string; error: string | null; nextRetryAt: string | null }
export interface Delivery { type: string; status: string; attempts: Attempt[] }
export interface QueueItem { id: string; createdAt: string; source: string; title: string; message: string; dataPreview: string | null; previewTruncated: boolean; isTest: boolean; status: string; startedAt: string | null; completedAt: string | null; error: string | null; deliveries: Delivery[] }
export interface Queue { capacity: number; waiting: number; processing: number; accepted: number; delivered: number; failed: number; rejected: number; historyLimit: number; startedAt: string; items: QueueItem[] }
export interface Provider { type: string; enabled: boolean; maxAttempts: number; delay: string; timeout: string }
export interface Check { index: number; type: string; enabled: boolean; interval: string; timeout: string; threshold: string | null; reminderInterval: string | null; types: string[] | null; canSimulate: boolean; run: { running: boolean; lastStarted: string | null; lastCompleted: string | null; nextRun: string | null; outcome: string; error: string | null } | null }
export interface DashboardState { queue: Queue | null; providers: Provider[] | null; checks: Check[] | null; grafanaTypes: string[] | null; logging: { seqEnabled: boolean; fileEnabled: boolean; consoleEnabled: boolean } | null }
export interface User { id: number; username: string; roleId: number; roleName: string; enabled: boolean; mustChangePassword: boolean }
export interface Role { id: number; name: string; isSystem: boolean; permissions: string[] }
export interface UsersData { users: User[]; roles: { id: number; name: string }[] }
export interface RolesData { roles: Role[]; permissions: string[] }
export interface ApiKey { active: boolean; id: string; name: string; permissions: string[]; createdAt: string; expiresAt: string | null; revokedAt: string | null }
export interface CreditResult { status: string; credit: number; threshold: number; notificationId: string | null; evaluatedAt: string; nextReminderAt: string | null }
