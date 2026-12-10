# Dorbit.Monitoring

سرویس ASP.NET Core روی .NET 10 برای دریافت Alert گرافانا یا سورس‌های دیگر و ارسال آن به HTTP، Slack و ایمیل.

## اجرا

از ریشه repository:

```powershell
dotnet restore --configfile NuGet.Config
dotnet build
dotnet test
dotnet run --project src/backend -- cli
```

منوی CLI فقط تولید کلید تصادفی امضا (گزینه ۱) را انجام می‌دهد. برای استقرار جدید کلید اختصاصی بسازید و در `Jwt:SigningKey` یا متغیر محیطی `Jwt__SigningKey` قرار دهید. ثابت ماندن این کلید و فایل سوابق ApiKey برای معتبر ماندن توکن‌ها پس از ری‌استارت لازم است. تغییر کلید امضا توکن‌های قبلی را نامعتبر می‌کند.

در پنل `/dashboard` وارد بخش «کلیدهای API» شوید. نام مثل `grafana`، مجوزهای جداشده با کاما مثل `ingest` و اعتبار به روز را وارد کنید. توکن JWT فقط هنگام ساخت نمایش داده می‌شود؛ آن را کپی کرده و در هدر `Authorization: Bearer <token>` استفاده کنید. API فقط توکنی با `permission=ingest` را می‌پذیرد. دکمه «لغو دسترسی» کلید را بلافاصله نامعتبر می‌کند.

سوابق شامل شناسه، نام، مجوزها، زمان ساخت، انقضا و لغو در `data/api-keys.json` نسبت به پوشه برنامه ذخیره می‌شود؛ خود توکن ذخیره نمی‌شود. مسیر با `ApiKeys:StoragePath` قابل تنظیم است. این فایل باید روی دیسک پایدار و قابل نوشتن باشد و همراه کلید امضا پشتیبان‌گیری شود. فایل برای یک نمونه برنامه طراحی شده است؛ چند نمونه نباید هم‌زمان در آن بنویسند.

فایل اصلی `appsettings.json` تنظیمات کامل JWT و هر سه provider فعال را دارد؛ کلید JWT، URL و هدر HTTP، webhook اسلک و اطلاعات SMTP و آدرس‌های ایمیل را در همین فایل با مقادیر واقعی جایگزین کنید. هر کانالی که لازم ندارید با `Enabled=false` غیرفعال کنید. برای تنظیمات اختصاصی سرور می‌توانید به صورت اختیاری از `appsettings.custom.example.json` کپی بگیرید و آن را به `appsettings.custom.json` تغییر نام دهید. سپس:

```powershell
dotnet run --project src/backend --no-launch-profile -- --urls http://localhost:5100
```

سلامت سرویس: `GET /health`. در استقرار عمومی HTTPS را روی سرویس یا reverse proxy تنظیم کنید.

## تنظیمات و اولویت

ترتیب از اولویت کمتر به بیشتر:

1. `appsettings.json`
2. `appsettings.{Environment}.json`، مثلاً `appsettings.Production.json`
3. `appsettings.custom.json`، اختیاری
4. متغیرهای محیطی، مثلاً `Providers__0__Enabled=true`
5. آرگومان‌های اجرا، مثلاً `--Queue:Capacity 2000`

فایل‌ها از content root برنامه خوانده می‌شوند. در خروجی publish فایل custom موجود هم کپی می‌شود و می‌توان آن را کنار DLL روی سرور قرار داد. پس از تغییر تنظیمات سرویس را ری‌استارت کنید. `DOTNET_ENVIRONMENT=Production` محیط را تعیین می‌کند؛ حروف نام فایل روی Linux باید دقیق باشند.

لیست‌های IConfiguration بر اساس index ادغام می‌شوند؛ آرایه کوتاه‌تر در فایل custom، انتهای آرایه فایل پایه را حذف نمی‌کند. برای تغییر ترتیب providerها، آرایه کامل سه provider را با تنظیمات متناظر در فایل custom کپی و مرتب کنید. Typeها باید یکتا باشند؛ غیرفعال‌کردن با `Enabled=false` است.

## دریافت از Grafana

در contact point نوع Webhook این مقادیر را بگذارید:

- URL: `https://your-host/api/alerts/grafana`
- Method: `POST`
- Authorization header: `Authorization: Bearer <JWT>`

بدنه استاندارد Grafana به صورت کامل در `Notification.Data` حفظ می‌شود. عنوان و متن از `title`، `message` و سپس `commonAnnotations.summary/description` گرفته می‌شوند؛ اگر متن نباشد، JSON کامل استفاده می‌شود.

به صورت پیش‌فرض پیام به تمام providerهای فعال می‌رود. برای انتخاب مقصدهای گرافانا، این بخش را به تنظیمات اضافه کنید:

```json
{
  "Ingestion": {
    "Grafana": { "Types": ["slack", "email", "http"] }
  }
}
```

ترتیب واقعی ارسال همیشه ترتیب لیست `Providers` است، مستقل از ترتیب `Types`.

## دریافت از سورس‌های دیگر

`POST /api/alerts` با هدر `Authorization: Bearer <JWT>` و `Content-Type: application/json`:

```json
{
  "source": "sms-credit",
  "title": "اعتبار پنل پیامکی کم است",
  "message": "اعتبار فعلی: ۲۰۰۰۰",
  "data": { "balance": 20000, "threshold": 50000 },
  "types": ["slack", "email", "http"]
}
```

اگر `types` حذف شود، همه providerهای فعال مقصد هستند. `types: []` یا Type ناشناخته با `400` رد می‌شود. Type تکراری حذف می‌شود و مقایسه Type به بزرگی حروف حساس نیست. مقصد غیرفعال نادیده گرفته می‌شود؛ اگر هیچ مقصد فعالی باقی نماند، درخواست رد می‌شود.

پاسخ `202` و یک `id` یعنی پذیرش در Queue، نه تضمین تحویل. ورودی نامعتبر `400`، JWT نامعتبر/منقضی `401`، نبود مجوز `ingest` برابر `403` و پر بودن Queue برابر `503` است.

## Queue و ارسال

Queue حافظه‌ای با `System.Threading.Channels` و ظرفیت `Queue:Capacity` ساخته شده؛ سرویس جدا یا دیتابیس ندارد. هر Alert فقط یک آیتم شامل داده مشترک و لیست Typeهاست. یک worker آیتم‌ها را FIFO مصرف می‌کند و dispatcher از `IEnumerable<INotificationProvider>` و dictionary برای پیدا کردن handler استفاده می‌کند؛ مسیریابی `switch/case` ندارد.

برای هر provider فعال و انتخاب‌شده، به ترتیب تنظیمات، ارسال انجام می‌شود:

```json
"Retry": {
  "MaxAttempts": 3,
  "Delay": "00:00:05",
  "Timeout": "00:00:30"
}
```

`MaxAttempts` تعداد کل تلاش‌ها با احتساب بار اول است؛ مقدار ۱ یعنی بدون تکرار. `Delay` فاصله ثابت بین تلاش‌های ناموفق همان مقصد و `Timeout` مهلت هر تلاش است. موفقیت باعث توقف retry آن مقصد می‌شود. پس از اتمام تلاش‌ها، خطا ثبت شده و مقصد بعدی اجرا می‌شود. بنابراین مقصد بعدی و پیام بعدی تا اتمام تلاش‌های فعلی منتظر می‌مانند. providerها باید cancellation token را رعایت کنند.

بعد از ری‌استارت/توقف، پیام‌های باقی‌مانده از دست می‌روند. شکست نهایی در log ثبت می‌شود و dead-letter queue وجود ندارد. timeout یا retry ممکن است در مقصدی که درخواست را دریافت کرده ولی پاسخ نداده ارسال تکراری ایجاد کند؛ برای HTTP می‌توان از `id` مشترک پیام برای deduplication سمت گیرنده استفاده کرد.

## قالب پیام و کانال‌ها

متغیرهای قالب: `{{id}}`، `{{createdAt}}`، `{{source}}`، `{{title}}`، `{{message}}` و `{{data}}`.

- `http`: تنظیمات `Url`، `Method`، `Headers`، `ContentType` و `BodyTemplate`. بدنه دلخواه JSON یا متن پشتیبانی می‌شود. بدون BodyTemplate، مدل کامل Notification به JSON ارسال می‌شود. در قالب JSON جایگزینی مقادیر متنی escape می‌شود و مقدار دقیق `"{{data}}"` به JSON اصلی تبدیل می‌شود. برای ارسال دقیق payload گرافانا، BodyTemplate را برابر رشته `"\"{{data}}\""` قرار دهید. برای متن ساده `ContentType=text/plain` و مثلاً `BodyTemplate={{title}}: {{message}}` بگذارید.
- `slack`: ارسال با Incoming Webhook؛ تنظیمات `WebhookUrl` و `TextTemplate`.
- `email`: ارسال با MailKit/SMTP؛ تنظیمات `Host`، `Port`، `Security`، `Username`، `Password`، `From`، آرایه `To`، `SubjectTemplate`، `BodyTemplate` و `IsHtml`. مقدار پیش‌فرض Security برابر `StartTls` است؛ برای SMTPS از `SslOnConnect` استفاده کنید.

نمونه کامل تنظیمات کانال‌ها در `src/backend/appsettings.json` است. کل payload گرافانا در HTTP موجود است؛ برای قرار دادن آن در Slack یا ایمیل از `{{data}}` استفاده کنید. خطاهای HTTP غیرموفق و SMTP به dispatcher برمی‌گردند تا retry انجام شود.

## افزودن کانال جدید

فقط یک کلاس و ثبت DI و یک آیتم تنظیمات لازم است:

```csharp
public sealed class SmsProvider : INotificationProvider
{
    public string Type => "sms";
    public async Task SendAsync(Notification notification, IConfiguration settings, CancellationToken ct)
    {
        var apiKey = settings["ApiKey"];
        // Call SMS API here; propagate failures and respect ct.
        await Task.CompletedTask;
    }
}

builder.Services.AddScoped<INotificationProvider, SmsProvider>();
```

```json
{
  "Type": "sms",
  "Enabled": true,
  "Retry": { "MaxAttempts": 2, "Delay": "00:00:10", "Timeout": "00:00:30" },
  "Settings": { "ApiKey": "..." }
}
```

این آیتم را به `Providers` اضافه کنید و `sms` را در Typeهای پیام انتخاب کنید. تنظیمات `Settings` همان آیتم به handler داده می‌شود. تغییر publisher، worker یا dispatcher لازم نیست.

## سرویس‌های پس‌زمینه و اعتبار ملی‌پیامک

هر آیتم فعال در `Checks` یک حلقه مستقل دارد: اجرای اول بلافاصله، سپس اجرای بعدی با فاصله `Interval` از پایان اجرای قبلی. اجرای یک آیتم با خودش همپوشانی ندارد، ولی کندی یا خطای آن بررسی‌های دیگر را عقب نمی‌اندازد. برای هر اجرا یک scope جدید ساخته می‌شود؛ `Timeout` اجرای جاری را با cancellation متوقف می‌کند و خطا ثبت می‌شود. handlerهای جدید باید cancellation را رعایت کنند. نوع ناشناخته، نوع handler تکراری، زمان نامعتبر و تنظیمات نامعتبر ملی‌پیامک هنگام startup خطا می‌دهند. موارد غیرفعال نیاز به اطلاعات حساب ندارند.

سرویس `MeliPayamakCredit` از [GetUserCredit ملی‌پیامک](https://www.melipayamak.com/api/getusercredit/) و SOAP روی HTTPS استفاده می‌کند. خروجی تعداد پیامک است؛ threshold پیش‌فرض ۲۰۰ پیامک است و هشدار فقط برای اعتبار **کمتر از** آن ارسال می‌شود. تنظیمات کامل در `appsettings.json` و `appsettings.custom.example.json` وجود دارد:

```json
{
  "Checks": [
    {
      "Type": "MeliPayamakCredit",
      "Enabled": true,
      "Interval": "00:15:00",
      "Timeout": "00:00:30",
      "Settings": {
        "Endpoint": "https://api.payamak-panel.com/post/Users.asmx",
        "Username": "<USERNAME>",
        "Password": "<PASSWORD_OR_API_PASSWORD>",
        "TargetUsername": "<TARGET_USERNAME>",
        "Threshold": 200,
        "ReminderInterval": "06:00:00",
        "Types": ["slack", "email"]
      }
    }
  ]
}
```

برای فعال‌سازی، اطلاعات حساب و نام کاربری مقصد را وارد کنید و `Checks:0:Enabled` را `true` بگذارید. فایل اصلی پیش‌فرض این بررسی را غیرفعال نگه می‌دارد. نام کاربری مقصد همان `targetUsername` در API است؛ برای حساب خودتان نام کاربری خودتان را قرار دهید. `Types` مقصدهای همین بررسی را از providerهای موجود انتخاب می‌کند؛ حداقل یکی باید فعال باشد. این انتخاب مستقل از مقصدهای Grafana است.

در اولین مشاهده کمبود اعتبار، هشدار در صف قرار می‌گیرد. تا پایان `ReminderInterval` هشدار دیگری ارسال نمی‌شود و سپس در اولین بررسی بعدی، در صورت ادامه کمبود، یادآوری ارسال می‌شود. مثال: `00:05:00` یعنی ۵ دقیقه، `06:00:00` یعنی ۶ ساعت و `12:00:00` یعنی ۱۲ ساعت. رسیدن اعتبار به ۲۰۰ یا بیشتر وضعیت هشدار را بازنشانی می‌کند؛ افت بعدی دوباره فوراً هشدار می‌دهد. خطای API یا پر بودن صف، زمان یادآوری را جلو نمی‌اندازد. زمان آخرین هشدار در حافظه و برای هر آیتم جدا نگه داشته می‌شود؛ پس از ری‌استارت، کمبود اعتبار می‌تواند دوباره فوراً هشدار بدهد. مبنای یادآوری، پذیرش در صف است؛ retry ارسال مقصدها همان مسیر notification موجود است.

تغییر تنظیمات را با ری‌استارت سرویس اعمال کنید؛ نیازی به تغییر کد یا build نیست. در متغیر محیطی هم می‌توان مثلاً `Checks__0__Settings__Password`، `Checks__0__Interval` و `Checks__0__Settings__ReminderInterval` را تنظیم کرد.

برای اضافه‌کردن بررسی جدید، یک `IPeriodicCheck` با Type یکتا بسازید، متد اختیاری `Validate` را برای تنظیمات اختصاصی پیاده کنید و آن را ثبت کنید:

```csharp
builder.Services.AddScoped<IPeriodicCheck, ServerCreditCheck>();
```

سپس آیتمی با `Type` مربوطه، `Enabled`، `Interval`، `Timeout` و `Settings` اختصاصی به `Checks` اضافه کنید. می‌توان چند آیتم با Type یکسان و تنظیمات متفاوت داشت، مثلاً برای چند حساب ملی‌پیامک. `Settings` همان آیتم به handler داده می‌شود و handler از `NotificationPublisher` برای ارسال به صف استفاده می‌کند. state لازم بین اجراها را در وابستگی singleton با کلید مستقل برای هر registration نگه دارید؛ خود handler در هر اجرا دوباره ساخته می‌شود.

## لاگ‌گیری Serilog

Serilog تنها مسیر لاگ‌گیری برنامه است. خروجی همزمان به کنسول و فایل‌های `logs/monitoring-YYYYMMDD.log` می‌رود. فایل روزانه می‌چرخد؛ هر فایل با رسیدن به ۱۰ مگابایت نیز بخش‌بندی می‌شود. `retainedFileTimeLimit` روی ۷ روز است و فایل‌های منقضی هنگام ایجاد/چرخش فایل پاک می‌شوند؛ تعداد فایل‌ها محدود نشده تا بخش‌بندی باعث حذف زودتر از موعد نشود. مسیر، اندازه و retention در `Serilog:WriteTo:1:Args` قابل تغییر است.

سطح پیش‌فرض `Warning` است؛ `Error` و `Fatal` هم ثبت می‌شوند. فقط دسته‌های `Dorbit.Monitoring.Lifecycle` و `Microsoft.Hosting.Lifetime` مجاز به `Information` هستند تا شروع/توقف برنامه و workerها دیده شود. اجرای سالم هر بررسی و ارسال موفق هر پیام لاگ Information ندارند. برای عیب‌یابی موقت می‌توانید سطح یک دسته مشخص را در `Serilog:MinimumLevel:Override` تغییر دهید. بدنه درخواست/پاسخ ملی‌پیامک و اطلاعات حساب در لاگ ثبت نمی‌شوند.

پشتیبانی Seq نصب و متصل به pipeline است؛ برای فعال‌سازی ارسال، این بخش را تنظیم کنید:

```json
{
  "Serilog": {
    "Seq": {
      "Enabled": true,
      "ServerUrl": "http://localhost:5341",
      "ApiKey": "<SEQ_INGESTION_API_KEY>"
    }
  }
}
```

در صورت نبود احراز هویت Seq، `ApiKey` خالی باشد. متغیرهای محیطی معادل `Serilog__Seq__Enabled`، `Serilog__Seq__ServerUrl` و `Serilog__Seq__ApiKey` هستند. تا قبل از تنظیم مقصد واقعی، `Enabled` برابر false است. نگهداری ۷ روز مربوط به فایل محلی است؛ retention خود Seq را در سرور Seq تنظیم کنید. پیکربندی فایل بر اساس [مستندات Serilog File Sink](https://github.com/serilog/serilog-sinks-file) است.

## داشبورد مدیریت و آزمایش

ساختار سورس دو بخش مستقل دارد:

```text
src/
  backend/    # ASP.NET Core API، احراز هویت، SQLite و سرو wwwroot هنگام استقرار
  frontend/   # React + TypeScript + Vite، مستقل از build بک‌اند
```

`dotnet build` و `dotnet run --project src/backend` فقط بک‌اند را می‌سازند و به Node/npm یا build فرانت نیاز ندارند. فرانت با `npm --prefix src/frontend run dev` مستقل اجرا می‌شود و مستقیماً از API استفاده می‌کند؛ proxy توسعه وجود ندارد. خروجی production فرانت فقط توسط اسکریپت publish در `wwwroot` قرار می‌گیرد و دیگر داخل اسمبلی embed نمی‌شود. Node.js نسخهٔ 22.12 یا جدیدتر و npm برای توسعه/build فرانت لازم‌اند؛ سرور مقصد فقط ASP.NET Core Runtime 10 نیاز دارد.

هر صفحه route مستقل دارد؛ ورود مستقیم، refresh و Back/Forward مرورگر پشتیبانی می‌شوند:

| صفحه | مسیر |
| --- | --- |
| ورود | `/dashboard/login` |
| تغییر رمز | `/dashboard/password` |
| نمای کلی | `/dashboard/overview` |
| صف و تاریخچه | `/dashboard/queue` |
| سرویس‌ها | `/dashboard/services` |
| آزمایش ارسال | `/dashboard/tests` |
| کلیدهای API | `/dashboard/keys` |
| کاربران | `/dashboard/users` |
| نقش‌ها و دسترسی‌ها | `/dashboard/roles` |

مسیر `/` به `/dashboard` هدایت می‌شود و آن مسیر براساس نشست، صفحهٔ ورود یا اولین صفحهٔ مجاز را باز می‌کند. مسیرهای ناشناختهٔ داشبورد پیام «صفحه پیدا نشد» دارند؛ فایل‌های ناشناختهٔ assets پاسخ 404 می‌گیرند. guard سمت React، ورود و تغییر رمز اجباری و مجوز هر route را کنترل می‌کند؛ بررسی مجوز در API همچنان مرجع اصلی است. هنگام تغییر route، درخواست‌های صفحهٔ قبلی لغو می‌شوند. کاربران و نقش‌ها از dialog استفاده می‌کنند و ستون عملیات در انتهای جدول است. داده‌ها از طریق JSX نمایش داده می‌شوند و HTML ورودی اجرا نمی‌شود.

برای توسعه، دو ترمینال جدا باز کنید:

```powershell
# ترمینال بک‌اند: http://localhost:5100
dotnet run --project src/backend --launch-profile http
```

```powershell
# ترمینال فرانت: http://localhost:5173/dashboard/
npm --prefix src/frontend ci
npm --prefix src/frontend run dev
```

### تنظیمات runtime فرانت

پیش از ایجاد برنامهٔ React و هر درخواست API، ابتدا `public/default.appsettings.json` و سپس `public/[hostname].appsettings.json` بارگذاری می‌شوند. hostname از `window.location.hostname` خوانده می‌شود، به حروف کوچک تبدیل می‌شود و پورت جزو نام فایل نیست. تنظیمات فایل دامنه به‌صورت بازگشتی روی default اعمال می‌شوند؛ آرایه‌ها جایگزین می‌شوند. اگر فایل دامنه 404 بدهد، اجرا با default ادامه می‌یابد. default الزامی است؛ JSON نامعتبر یا خطای سرور به‌جای پنهان‌شدن، صفحهٔ خطای تنظیمات نشان می‌دهد.

فایل پیش‌فرض `src/frontend/public/default.appsettings.json` برای استقرار مشترک با بک‌اند:

```json
{ "ApiBaseUrl": "" }
```

فایل `src/frontend/public/localhost.appsettings.json` برای توسعهٔ لوکال:

```json
{ "ApiBaseUrl": "http://localhost:5100" }
```

برای `127.0.0.1` هم فایل جدا با API همان hostname وجود دارد. برای مثال، فرانت روی `monitor.example.com` می‌تواند فایل `monitor.example.com.appsettings.json` با مقدار `ApiBaseUrl=https://api.example.com` داشته باشد. مقدار خالی یعنی همان origin فرانت؛ پیشوند نسبی مثل `/gateway` هم پشتیبانی می‌شود. کلاینت مسیر `/api/dashboard` را به این مقدار اضافه می‌کند.

فایل‌ها با `no-store` دریافت می‌شوند؛ بعد از publish می‌توانید `wwwroot/default.appsettings.json` یا `wwwroot/[hostname].appsettings.json` را بدون rebuild عوض کنید و صفحه را refresh کنید. این فایل‌ها عمومی‌اند و نباید رمز، توکن یا secret در آن‌ها گذاشت. فرانت فایل‌های production/development/custom ندارد؛ تنظیمات محیطی .NET در backend همچنان جدا هستند.

### اتصال مستقیم و CORS

کوکی و CSRF مستقیماً از backend دریافت و با درخواست‌ها ارسال می‌شوند. `Cors:AllowedOrigins` در تنظیمات بک‌اند آدرس‌های مجاز فرانت را مشخص می‌کند؛ پیش‌فرض‌ها `http://localhost:5173` و `http://127.0.0.1:5173` هستند. برای دامنه یا پورت دیگر، origin دقیق را بدون slash انتهایی اضافه کنید؛ wildcard پذیرفته نمی‌شود. CSRF در درخواست‌های cross-origin هم اجباری است. در توسعه hostname فرانت و API را یکسان بگیرید (هر دو localhost یا هر دو 127.0.0.1). در production از HTTPS و دامنه‌های هم‌سایت یا استقرار مشترک استفاده کنید؛ سیاست SameSite=Strict حفظ شده است. هنگام میزبانی فرانت توسط .NET، CSP فقط origin API تنظیم‌شده برای همان hostname را به connect-src اضافه می‌کند.

کاربران، نقش‌ها و مجوزها در SQLite ذخیره می‌شوند. دیتابیس به‌صورت خودکار در `data/users.db` نسبت به پوشهٔ برنامه ساخته می‌شود؛ مسیر با `Users:StoragePath` یا `Users__StoragePath` قابل تنظیم است. پوشه باید برای کاربر سرویس قابل نوشتن باشد و در استقرارهای بعدی حفظ و پشتیبان‌گیری شود. فقط برای دیتابیس جدید حساب `admin/admin` ساخته می‌شود؛ این حساب مانند بقیهٔ کاربران در جدول کاربران است؛ در اولین ورود رمز را تغییر دهید. اجرای مجدد برنامه رمز موجود را بازنشانی نمی‌کند.

در اولین ورود، قبل از دسترسی به هر صفحه یا عملیات، تغییر رمز اجباری است. رمز جدید باید ۱۲ تا ۱۲۸ نویسه و متفاوت از رمز فعلی باشد. کاربران جدید و حساب‌هایی که مدیر رمز آن‌ها را بازنشانی کرده نیز همین محدودیت را دارند. پس از تغییر رمز باید دوباره وارد شوید.

در صفحهٔ **نقش‌ها و دسترسی‌ها** نقش دلخواه بسازید و مجوز مشاهدهٔ هر صفحه و اجرای هر عملیات را جدا تعیین کنید: نمای کلی، صف، سرویس‌ها، آزمایش‌ها (مقصدها، گرافانا، اعتبار و لاگ)، کلیدها (مشاهده، ساخت و لغو)، کاربران و نقش‌ها (مشاهده و مدیریت). مجوز عملیات به مجوز مشاهدهٔ همان صفحه نیاز دارد. نقش Administrator محافظت‌شده و شامل همهٔ مجوزهاست. در صفحهٔ **کاربران** ساخت و ویرایش حساب، تعیین نقش، غیرفعال‌سازی و بازنشانی رمز در دسترس است؛ هر کاربر یک نقش دارد. حساب خود را نمی‌توان غیرفعال یا نقش خود را تغییر داد و حداقل یک مدیر فعال باید باقی بماند. مجوز مدیریت کاربران اجازهٔ تخصیص هر نقش، از جمله مدیر، و مجوز مدیریت نقش‌ها اجازهٔ تغییر دسترسی نقش‌های غیرسیستمی را می‌دهد؛ این مجوزها را فقط به مدیران مورداعتماد بدهید.

مجوزها در API هم بررسی می‌شوند؛ پنهان‌کردن دکمه تنها لایهٔ رابط است. پاسخ `/api/dashboard/state?page=overview|queue|services|tests` فقط اطلاعات همان صفحه را برمی‌گرداند؛ متن و جزئیات پیام‌ها به مجوز `queue.view` نیاز دارند. تغییر مجوز نقش در درخواست بعدی اعمال می‌شود. تغییر مشخصات کاربر، غیرفعال‌سازی و تغییر یا بازنشانی رمز، نشست‌های قبلی آن حساب را باطل می‌کند.

رمزها با PBKDF2-HMAC-SHA512، نمک تصادفی و ۲۲۰٬۰۰۰ تکرار هش می‌شوند. ورود پنل با کوکی HttpOnly و SameSite=Strict انجام می‌شود. عمر پیش‌فرض نشست و توکن ۲۴ ساعت و مهلت عدم فعالیت ۳۰ دقیقه است؛ polling داشبورد نشست را تمدید نمی‌کند. درخواست‌های تغییردهنده با کوکی، از جمله ورود و بازیابی، CSRF token لازم دارند؛ درخواست Bearer معتبر به CSRF نیاز ندارد. پس از ۱۰ ورود ناموفق، IP برای ۳۰ دقیقه با 429 و Retry-After مسدود می‌شود. شمارنده بین نام‌های کاربری مشترک است و ورود موفق آن را پاک نمی‌کند. مسدودی در SQLite می‌ماند و در پنل کاربران قابل مشاهده و آزادسازی است. مقادیر با Dashboard:LoginProtection قابل تنظیم‌اند. AntiDos برای هر IP، الگوی URL، controller، action و HTTP method سهمیه مستقل دارد؛ query string و شناسه مسیر باعث دور زدن سهمیه نمی‌شوند.

پشت پراکسی، `X-Forwarded-For` و `X-Forwarded-Proto` فقط از پراکسی مورداعتماد پذیرفته می‌شوند؛ loopback به‌صورت پیش‌فرض مورداعتماد است. برای پراکسی روی سرور دیگر، IP آن را در `ReverseProxy:KnownProxies` وارد کنید؛ مثلاً `"ReverseProxy": { "KnownProxies": ["10.0.0.10"] }`. پراکسی باید هدرهای ورودی کاربر را پاک یا به‌درستی بازنویسی کند. یک hop پردازش می‌شود؛ در زنجیرهٔ چند پراکسی، آخرین پراکسی باید IP واقعی تأییدشدهٔ کاربر را منتقل کند. کاربران با IP عمومی مشترک، محدودیت مشترک دارند.

مقادیر نمایشی escape می‌شوند؛ CSP اجرای اسکریپت inline و قاب‌بندی را محدود می‌کند و headerهای nosniff و Referrer-Policy ارسال می‌شوند. کوئری‌های دیتابیس پارامتری‌اند و بدنهٔ درخواست داشبورد حداکثر ۶۴ KiB است. این کنترل‌ها جایگزین به‌روزرسانی وابستگی‌ها، HTTPS و تنظیم صحیح دسترسی فایل‌ها در سرور نیستند. احراز هویت API ورودی alert همان JWT است. URLها، رمزهای SMTP، webhookها، هش رمز کاربران و کلیدهای API در پاسخ وضعیت داشبورد قرار نمی‌گیرند. فونت [Vazirmatn](https://github.com/rastikerdar/vazirmatn) نسخهٔ 33.003 همراه مجوز OFL داخل برنامه قرار دارد و بدون CDN بارگذاری می‌شود.

بخش‌های داشبورد:

- **نمای کلی:** تعداد منتظرها، در حال ارسال‌ها، موفق و ناموفق‌ها، اشغال صف، پیام‌های ردشده به دلیل پر بودن صف و وضعیت فعال بودن providerها. اطلاعات هر ۳ ثانیه به‌روز می‌شود.
- **آزمایش ارسال:** انتخاب یک یا چند provider و واردکردن عنوان، متن و دادهٔ JSON. پیام وارد صف واقعی می‌شود و از همان template، timeout، retry و تنظیمات مقصد استفاده می‌کند. انتخاب صریح provider غیرفعال در تست نیز باعث ارسال به آن می‌شود؛ وضعیت فعال‌بودن آن در تنظیمات تغییر نمی‌کند. پیام با برچسب تست و منبع `dashboard:provider` مشخص می‌شود.
- **Grafana نمونه:** payload قابل‌ویرایش بدون نیاز به Grafana واقعی، با همان منطق استخراج عنوان/متن و مقصدهای `Ingestion:Grafana:Types`؛ منبع `dashboard:grafana` است و ارسال واقعی انجام می‌شود.
- **اعتبار ساختگی:** انتخاب هر registration ملی‌پیامک، حتی غیرفعال، و واردکردن تعداد پیامک دلخواه. همان منطق threshold و reminder سرویس اصلی اجرا می‌شود؛ به API ملی‌پیامک درخواستی فرستاده نمی‌شود و داشتن اطلاعات حساب برای این تست لازم نیست. هشدار حاصل از تست به مقصدهای تنظیم‌شدهٔ همان بررسی **واقعاً ارسال می‌شود**.
- **تست لاگ و Seq:** تولید رویداد Warning، Error یا Information دستهٔ lifecycle با یک شناسهٔ یکتا. شناسه را در کنسول، فایل روزانه یا Seq جستجو کنید. داشبورد فعال بودن مقصدها و فیلترشدن سطح رویداد را نشان می‌دهد؛ دریافت نهایی Seq باید از همان سرور بررسی شود.
- **صف و تاریخچه:** جستجو، فیلتر وضعیت، صفحه‌بندی و جزئیات هر پیام شامل مقصدها، زمان شروع/پایان، نتیجهٔ هر تلاش و موعد retry. خطای HTTP/SMTP به صورت کد یا نوع خطا نمایش داده می‌شود و متن خام خطاهای مقصد، که ممکن است اطلاعات حساب داشته باشد، نمایش داده نمی‌شود. موفقیت یعنی API مقصد/SMTP ارسال را پذیرفته است؛ تأیید خواندن یا دریافت نهایی مخاطب نیست.
- **سرویس‌ها:** interval، timeout، threshold، فاصلهٔ یادآوری، مقصدها و وضعیت آخرین/اجرای بعدی بررسی‌های خودکار.

برای سناریوی پیش‌فرض اعتبار، ابتدا ۱۵۰ وارد کنید تا هشدار تولید شود؛ تکرار ۱۵۰ باید مهار شود. سپس ساعت تست را ۳۶۰ دقیقه جلو ببرید تا یادآوری ۶ساعته بررسی شود. با اعتبار ۳۰۰ حالت هشدار بازنشانی می‌شود و افت دوباره به ۱۵۰، هشدار جدید می‌دهد. ساعت سناریو فقط با فیلد جلو بردن زمان تغییر می‌کند؛ «شروع سناریوی جدید» ساعت و یادآوری تست همان registration را بازنشانی می‌کند. این state بین tabهای داشبورد مشترک و از وضعیت بررسی زمان‌بندی‌شدهٔ اصلی مستقل است.

صف، شمارنده‌ها، تاریخچه و سناریوهای تست در حافظه‌اند و با ری‌استارت پاک می‌شوند. `Dashboard:HistoryLimit` پیش‌فرض ۲۰۰ و بازهٔ مجاز آن ۱ تا ۲۰۰۰ پیام پایان‌یافته است؛ تمام پیام‌های فعال تا پایان پردازش نگهداری می‌شوند. از هر مقصد حداکثر ۵۰ تلاش آخر در تاریخچه نگهداری می‌شود. پیش‌نمایش متن/داده‌های طولانی برای محدود ماندن حجم داشبورد کوتاه می‌شود، اما محتوای اصلی پیام کامل ارسال می‌شود.

## امنیت حساب، بازیابی و توکن

در پنل، لینک «امنیت حساب، تماس‌ها و نشست‌ها» برای همه کاربران واردشده قابل استفاده است. مدیر در صفحه کاربران، بخش سیاست امنیتی را برای تنظیم IP/CIDRهای IPv4 و IPv6، سقف توکن، عمر توکن و تاریخ انقضای نقش دارد. خالی بودن فهرست IP یعنی بدون محدودیت؛ خالی بودن عمر یا تاریخ یعنی بدون انقضای مطلق. انقضای عدم فعالیت همچنان اعمال می‌شود. تغییر سیاست، نشست‌ها و توکن‌های آن کاربر را لغو می‌کند.

- MFA اختیاری و از نوع TOTP شش‌رقمی با دوره ۳۰ ثانیه و Google Authenticator است. کلید را دستی در برنامه ثبت و با یک کد معتبر فعال کنید. کد مصرف‌شده دوباره پذیرفته نمی‌شود. فعال‌سازی یا غیرفعال‌سازی MFA همه نشست‌های حساب را لغو می‌کند.
- ایمیل و موبایل تا تأیید OTP به‌عنوان راه بازیابی ثبت نمی‌شوند. شماره موبایل با کد کشور مانند `+989121234567` وارد می‌شود. کدها ۱۲۰ ثانیه و حداکثر ۵ آزمون اعتبار دارند؛ صدور کد جدید، کد قبلی همان کاربرد را باطل می‌کند. کد فقط به شکل هش ذخیره می‌شود.
- توکن شخصی از مجوزهای فعلی نقش استفاده می‌کند؛ تغییر نقش، غیرفعال‌سازی حساب، پایان اعتبار نقش و محدودیت IP بر درخواست‌های بعدی اثر دارند. توکن‌های دستی برای اتصال سرویس‌ها، مجوزهای تعیین‌شده توسط مدیر را دارند.
- پیش‌فرض‌ها در `Security` هستند: `IdleTimeout=00:30:00`، `MaxTokens=5`، `TokenHours=24`، `OtpSeconds=120` و `OtpAttempts=5`. مقدار `tokenHours: null` در سیاست هر کاربر یعنی عمر نامحدود. در ساخت کلید دستی، `days: null` همین معنی را دارد؛ حذف فیلد days پیش‌فرض یک روز را اعمال می‌کند.
- نشست مرورگر با خواندن دوره‌ای API تمدید نمی‌شود. تعامل واقعی کاربر، heartbeat محدودشده `/activity` می‌فرستد. درخواست‌های Bearer فعالیت آن توکن محسوب می‌شوند. لغو یک نشست یا تمام نشست‌ها در پنل در دسترس است.
- فهرست مسدودی ورود و آزادسازی IP در صفحه کاربران است. آزادسازی ورود، محدودیت نرخ AntiDos را حذف نمی‌کند.

تمام مسیرهای زیر نسبت به `/api/dashboard` هستند. برای فراخوانی از مرورگر، ابتدا `GET /session` و سپس هدر `X-CSRF-TOKEN` را همراه کوکی ارسال کنید. JWT شخصی نیز به‌صورت Bearer قابل استفاده است؛ JWT دستی صرفاً مجوزهای خود را دارد و هویت کاربر ایجاد نمی‌کند.

| مسیر | روش | ورودی / کاربرد |
|---|---|---|
| `/account` | GET | تماس‌های تأییدشده و وضعیت MFA |
| `/contacts/request` | POST | `channel: email یا mobile`, `destination`؛ خروجی challengeId |
| `/contacts/confirm` | POST | `channel`, `challengeId`, `code` |
| `/mfa/setup` | POST | دریافت secret و URI برای ثبت در Authenticator |
| `/mfa/confirm` و `/mfa/disable` | POST | `code` |
| `/login` | POST | `username`, `password`, `totpCode` در صورت فعال بودن MFA |
| `/recovery/request` | POST | `username`, `channel`؛ پاسخ عمومی بدون افشای وجود حساب |
| `/recovery/confirm` | POST | `challengeId`, `code`, `newPassword`؛ ابطال نشست‌ها |
| `/sessions` | GET | نشست‌های فعال حساب جاری |
| `/sessions/revoke` | POST | `id` برای یک نشست یا `id: null` برای همه |
| `/tokens` | POST | `totpCode` در صورت فعال بودن MFA؛ ساخت توکن شخصی |
| `/users/{id}/policy` | GET / POST | نیازمند مجوز کاربران؛ `allowedNetworks`, `maxTokens`, `tokenHours`, `roleExpiresAt` |
| `/login-bans` | GET | نیازمند users.view |
| `/login-bans/release` | POST | `ip`؛ نیازمند users.manage |

### ارسال OTP و تنظیم providerها

`AccountMessaging:Sms` دو provider ملی‌پیامک و کاوه‌نگار دارد. برای هرکدام `Enabled`، `Priority` و نگاشت `Templates:otp` مستقل تنظیم کنید. ارسال‌کننده فقط `SendSmsAsync(to, "otp", args, ct)` را صدا می‌زند. providerهای فعال به ترتیب Priority امتحان می‌شوند و در شکست، provider بعدی استفاده می‌شود. قالب ملی‌پیامک یک شناسه عددی رشته‌ای است؛ کاوه‌نگار مقدار template تأییدشده حساب را می‌گیرد و این adapter حداکثر سه آرگومان را به token، token2 و token3 نگاشت می‌کند.

ایمیل متد جداگانه `SendEmailAsync(to, subject, text, ct)` دارد. SMTP با TLS پیش‌فرض و SendGrid API پیاده‌سازی شده‌اند؛ `AccountMessaging:Email:Smtp` و `AccountMessaging:Email:SendGrid` را تنظیم کنید. افزودن provider پیامک با `ISmsTemplateProvider` و ایمیل با `IAccountEmailProvider` و ثبت در DI انجام می‌شود. حساب و شناسه قالب واقعی برای آزمون ارسال نهایی لازم‌اند. قراردادها بر اساس [SDK ملی‌پیامک](https://github.com/Melipayamak/melipayamak-Asp.net-Core/blob/master/RestClientAsync.cs)، [SDK کاوه‌نگار](https://github.com/kavenegar/kavenegar-php/blob/master/src/KavenegarApi.php) و [SendGrid Mail Send](https://www.twilio.com/docs/sendgrid/api-reference/mail-send/mail-send) هستند.

فایل `appsettings.custom.json` اختیاری است. بدون اطلاعات ایمیل و پیامک، سرویس بالا می‌آید و هشدار عدم پیکربندی ثبت می‌کند. JWT Secret پیش‌فرض عمومی با طول معتبر، طبق رفتار تعریف‌شده توکن صادر می‌کند و هشدار می‌دهد؛ آن را با کلید تصادفی اختصاصی جایگزین کنید. لاگ امنیتی شامل مسیر عملیات، IP، کاربر و وضعیت پاسخ است و رمز، OTP، JWT و کلید provider را ثبت نمی‌کند.

پشت پراکسی، IP یا CIDR واقعی پراکسی را در `ReverseProxy:KnownProxies` یا `KnownNetworks` قرار دهید. صرف فرستادن X-Forwarded-For از یک مبدأ ناشناس کافی نیست. AntiDos کلید نرخ را از IP نرمال‌شده، الگوی URL، نام controller/action و HTTP method می‌سازد. در Minimal API از نام endpoint به‌جای action استفاده می‌شود. کلاس `AntiDos` هم action filter برای MVC و هم endpoint filter است؛ pipeline فعلی همه APIها را با limiter مشترک محافظت می‌کند. سهمیه پیش‌فرض عمومی ۱۲۰ درخواست در دقیقه برای هر مسیر/IP و برای عملیات OTP/MFA/توکن حداکثر ۱۰ است.

SQLite حساب و نشست‌ها، فایل رجیستری توکن‌ها، و پوشه `data/keys` را پایدار نگه دارید. پوشه keys برای بازخوانی اسرار رمز‌شده MFA لازم است. رجیستری JSON توکن‌ها همچنان مخصوص یک نمونه سرویس است؛ اجرای چند نمونه نیازمند ذخیره‌سازی مشترک و هماهنگ توکن و rate limit است. ساختارهای جدید دیتابیس به‌صورت افزایشی ایجاد می‌شوند و تبدیل داده قدیمی انجام نمی‌شود.

## انتشار و تست

اسکریپت‌های `publish-win64.cmd` و `publish-linux.cmd` از هر working directory قابل اجرا هستند. منطق مشترک در `scripts/publish.ps1` است و به ترتیب:

1. فقط بک‌اند را با پروفایل `Compact` برای RID مقصد publish می‌کند.
2. فرانت را با `npm ci` و `npm run build` جداگانه می‌سازد.
3. محتویات `src/frontend/dist` را در `wwwroot` خروجی قرار می‌دهد.
4. خروجی قبلی را در `artifacts/publish/.backups` نگه می‌دارد و خروجی تمیز جدید را جایگزین می‌کند؛ DLL قدیمی باقی نمی‌ماند.

```powershell
./scripts/publish.ps1 -Runtime win-x64
./scripts/publish.ps1 -Runtime linux-x64
```

خروجی در `artifacts/publish/win-x64` یا `artifacts/publish/linux-x64` است: فایل اجرایی تک‌فایل، تنظیمات backend و پوشهٔ `wwwroot`. هیچ DLL جانبی در ریشهٔ خروجی نیست. خروجی framework-dependent است و ASP.NET Core Runtime 10 باید روی سرور نصب باشد. Runtime داخل برنامه بسته‌بندی نمی‌شود. trimming خاموش است تا DI/Reflection و تنظیمات Serilog آسیب نبینند. فشرده‌سازی داخلی bundle در حالت framework-dependent توسط .NET پشتیبانی نمی‌شود و خاموش است؛ compact بودن از تک‌فایل‌شدن اسمبلی‌ها و کتابخانهٔ بومی SQLite حاصل می‌شود.

اجرای خروجی روی سرور:

```bash
cd /path/to/publish
./Dorbit.Monitoring
# تولید کلید امضا:
./Dorbit.Monitoring cli
```

روی Windows از `Dorbit.Monitoring.exe` استفاده کنید. دیگر اجرای `dotnet Dorbit.Monitoring.dll` برای خروجی Compact کاربرد ندارد. WorkingDirectory سرویس باید پوشهٔ خروجی باشد. SQLite بومی هنگام اولین اجرا در مسیر استخراج bundle قرار می‌گیرد؛ در سرویس‌های محدود می‌توانید `DOTNET_BUNDLE_EXTRACT_BASE_DIR` را به پوشهٔ پایدار و قابل نوشتنِ کاربر سرویس تنظیم کنید. دیتابیس `data/users.db` و فایل سوابق API key و تنظیمات اختصاصی سرور را بین انتشارها حفظ کنید.

```powershell
dotnet test
npm --prefix src/frontend test
```

تست‌های سرور احراز هویت، ورودی‌ها، Queue، routing، retry، CSRF، مجوزها، ابطال نشست، routeهای مستقیم، فایل‌های build، کانال‌های HTTP/Slack با HTTP handler آزمایشی، زمان‌بندی بررسی‌ها و اولویت فایل‌های تنظیمات را پوشش می‌دهند.

تست‌های فرانت و مرورگر:

```powershell
npm --prefix src/frontend test
npm --prefix src/frontend run test:coverage
dotnet build
npm --prefix src/frontend run build
npm --prefix src/frontend run test:e2e
```

Vitest و Testing Library جریان‌های ورود، تغییر رمز، guardهای route، فرم‌ها، وابستگی مجوزها، خطاهای API، CSRF client، جلوگیری از نتیجهٔ درخواست قدیمی، XSS، صف و آزمایش‌ها و کلیدها را بررسی می‌کنند. گزارش coverage در `src/frontend/coverage` تولید می‌شود.

Playwright خروجی production واقعی را از wwwroot آزمایشی با API و SQLite جداگانه اجرا می‌کند و فرانت روی پورت جدا را هم بدون proxy تست می‌کند؛ هر اجرا دیتابیس تازه‌ای در `artifacts/react-e2e-*` دارد. ارسال HTTP تست فقط به سرور محلی روی یک پورت آزاد خودکار انجام می‌شود و بررسی زمان‌بندی‌شده غیرفعال است؛ هیچ پیام آزمایشی به Slack/SMTP یا مقصد production فرستاده نمی‌شود. پورت پیش‌فرض API تست 5199 و فرانت مستقل تست 5300 است؛ در صورت اشغال می‌توانید متغیرهای محیطی `DORBIT_E2E_PORT` و `DORBIT_FRONTEND_E2E_PORT` را روی پورت‌های آزاد دیگری تنظیم کنید. تست‌ها routeهای مستقل و refresh/تاریخچه، افزودن و ویرایش و بازنشانی، تغییر رمز اولیه، مجوزها، تغییر مجوز روی صفحهٔ باز، غیرفعال‌سازی، کپی و لغو کلید، صف، جزئیات، سناریوهای اعتبار، لاگ، XSS، CSRF، اندازهٔ درخواست و dialog موبایل را پوشش می‌دهند. گزارش HTML در `src/frontend/playwright-report` و trace و تصویر خطا در `src/frontend/test-results` قرار می‌گیرند.

روی Windows، تست مرورگر به‌طور پیش‌فرض از Edge نصب‌شده استفاده می‌کند. برای Chromium یا CI ابتدا در پوشهٔ src/frontend، `npx playwright install chromium` را اجرا کنید. در PowerShell می‌توانید `$env:PLAYWRIGHT_CHANNEL='chromium'` یا `'chrome'` تنظیم کنید؛ روی Linux پیش‌فرض مرورگر Chromium متعلق به Playwright است. ارتباط واقعی با Slack/SMTP و API ملی‌پیامک به اطلاعات محیط و تست روی سرور مقصد نیاز دارد.

مراجع پیاده‌سازی: [Hosted services و صف در ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/hosted-services)، [اعتبارسنجی JWT](https://learn.microsoft.com/en-us/dotnet/api/microsoft.identitymodel.tokens.tokenvalidationparameters). وابستگی Pkcs به نسخه 10.0.13 مقید شده تا اصلاح [هشدار امنیتی وابستگی MailKit](https://github.com/advisories/GHSA-846f-f764-76mx) اعمال شود.

تست اجرای خروجی Compact روی سیستم هم‌پلتفرم با خروجی، از پوشهٔ src/frontend: `node e2e/publish-smoke.mjs`. این تست اجرای فایل اصلی، نبود DLL جانبی، routeها، wwwroot، تنظیمات runtime و API محافظت‌شده را بررسی می‌کند.
