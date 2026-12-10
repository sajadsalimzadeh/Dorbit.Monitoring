export const pages = [
  { path: 'overview', title: 'نمای کلی', description: 'وضعیت ارسال پیام‌ها و سرویس‌های شما، همین حالا.' },
  { path: 'tests', title: 'آزمایش ارسال', description: 'مسیر ارسال را با ورودی دلخواه و مقصدهای واقعی بررسی کنید.' },
  { path: 'queue', title: 'صف و تاریخچه', description: 'هر پیام، هر مقصد و تمام تلاش‌های ارسال در یک جا.' },
  { path: 'services', title: 'سرویس‌های پس‌زمینه', description: 'زمان‌بندی و نتیجهٔ آخرین اجرای بررسی‌های خودکار.' },
  { path: 'keys', title: 'کلیدهای API', description: 'ساخت، مشاهده و لغو دسترسی سرویس‌ها.' },
  { path: 'users', title: 'کاربران', description: 'مدیریت حساب‌ها، نقش و وضعیت ورود.' },
  { path: 'roles', title: 'نقش‌ها و دسترسی‌ها', description: 'تعیین مجوز مشاهده و اجرای عملیات هر صفحه.' },
] as const;
export type Page = typeof pages[number]['path'];
export const firstPage = (permissions: string[]) => '/' + (pages.find(page => permissions.includes(`${page.path}.view`))?.path ?? 'no-access');
export function permissionLabel(permission: string) {
  const [page, action] = permission.split('.');
  const actions: Record<string, string> = { view: 'مشاهده', manage: 'مدیریت', create: 'ساخت کلید', revoke: 'لغو کلید', providers: 'تست مقصدها', grafana: 'تست گرافانا', credit: 'تست اعتبار', log: 'تولید لاگ' };
  return `${pages.find(p => p.path === page)?.title ?? page} / ${actions[action] ?? action}`;
}
