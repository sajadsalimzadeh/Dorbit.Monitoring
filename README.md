# Dorbit.Monitoring

سرویس ASP.NET Core روی .NET 10 برای دریافت Alert گرافانا یا سورس‌های دیگر و ارسال آن به HTTP، Slack و ایمیل.

## اجرا

از ریشه repository:

```powershell
dotnet restore --configfile NuGet.Config
dotnet build
dotnet test
dotnet run --project src/Dorbit.Monitoring -- cli
```

منوی CLI فقط تولید کلید تصادفی امضا (گزینه ۲) را انجام می‌دهد. برای استقرار جدید کلید اختصاصی بسازید و در `Jwt:SigningKey` یا متغیر محیطی `Jwt__SigningKey` قرار دهید. ثابت ماندن این کلید و فایل سوابق ApiKey برای معتبر ماندن توکن‌ها پس از ری‌استارت لازم است. تغییر کلید امضا توکن‌های قبلی را نامعتبر می‌کند.

در پنل `/dashboard` وارد بخش «کلیدهای API» شوید. نام مثل `grafana`، مجوزهای جداشده با کاما مثل `ingest` و اعتبار به روز را وارد کنید. توکن JWT فقط هنگام ساخت نمایش داده می‌شود؛ آن را کپی کرده و در هدر `Authorization: Bearer <token>` استفاده کنید. API فقط توکنی با `permission=ingest` را می‌پذیرد. دکمه «لغو دسترسی» کلید را بلافاصله نامعتبر می‌کند.

سوابق شامل شناسه، نام، مجوزها، زمان ساخت، انقضا و لغو در `data/api-keys.json` نسبت به پوشه برنامه ذخیره می‌شود؛ خود توکن ذخیره نمی‌شود. مسیر با `ApiKeys:StoragePath` قابل تنظیم است. این فایل باید روی دیسک پایدار و قابل نوشتن باشد و همراه کلید امضا پشتیبان‌گیری شود. فایل برای یک نمونه برنامه طراحی شده است؛ چند نمونه نباید هم‌زمان در آن بنویسند. کلیدهای قدیمی ساخته‌شده با CLI چون سابقه ندارند پذیرفته نمی‌شوند و باید از پنل دوباره ساخته شوند.

فایل اصلی `appsettings.json` تنظیمات کامل JWT و هر سه provider فعال را دارد؛ کلید JWT، URL و هدر HTTP، webhook اسلک و اطلاعات SMTP و آدرس‌های ایمیل را در همین فایل با مقادیر واقعی جایگزین کنید. هر کانالی که لازم ندارید با `Enabled=false` غیرفعال کنید. برای تنظیمات اختصاصی سرور می‌توانید به صورت اختیاری از `appsettings.custom.example.json` کپی بگیرید و آن را به `appsettings.custom.json` تغییر نام دهید. سپس:

```powershell
dotnet run --project src/Dorbit.Monitoring --no-launch-profile -- --urls http://localhost:5056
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

نمونه کامل تنظیمات کانال‌ها در `src/Dorbit.Monitoring/appsettings.json` است. کل payload گرافانا در HTTP موجود است؛ برای قرار دادن آن در Slack یا ایمیل از `{{data}}` استفاده کنید. خطاهای HTTP غیرموفق و SMTP به dispatcher برمی‌گردند تا retry انجام شود.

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

داشبورد فارسی و راست‌به‌چپ همراه خود برنامه در مسیر `/dashboard` ارائه می‌شود؛ مسیر `/` هم به آن هدایت می‌شود. نصب Node یا build جداگانهٔ رابط لازم نیست؛ HTML، CSS و JavaScript داخل اسمبلی برنامه قرار می‌گیرند و در publish همراه آن هستند.

در `Dashboard` فایل تنظیمات، `Username` و `Password` پیش‌فرض هر دو `admin` هستند. برای تغییر، مقادیر دلخواهتان را تنظیم و برنامه را ری‌استارت کنید. اگر رمز را خالی بگذارید، ورود غیرفعال می‌شود. متغیرهای محیطی معادل `Dashboard__Username` و `Dashboard__Password` هم پشتیبانی می‌شوند. حساب دیتابیسی یا ثبت‌نام وجود ندارد. فونت [Vazirmatn](https://github.com/rastikerdar/vazirmatn) نسخهٔ 33.003 همراه مجوز OFL داخل برنامه قرار دارد و بدون نیاز به CDN بارگذاری می‌شود.

ورود با cookie از نوع HttpOnly و SameSite=Strict انجام می‌شود؛ جلسه حداکثر ۸ ساعت اعتبار دارد. تغییر نام کاربری یا رمز و ری‌استارت، جلسات قبلی را نامعتبر می‌کند. عملیات داشبورد به CSRF token نیاز دارند و ورود برای هر IP حداکثر ۱۰ بار در دقیقه پذیرفته می‌شود. احراز هویت API ورودی alert همان JWT و permission قبلی است. URLها، رمزهای SMTP، webhookها و کلیدهای API در پاسخ وضعیت داشبورد قرار نمی‌گیرند.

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

## انتشار و تست

برای انتشار از Windows، `publish-win64.cmd` خروجی Windows x64 را در `artifacts/publish/win-x64` و `publish-linux.cmd` خروجی Linux x64 را در `artifacts/publish/linux-x64` می‌سازد. هر دو اسکریپت از هر working directory قابل اجرا هستند و پس از موفقیت پوشهٔ خروجی را باز می‌کنند. خروجی‌ها framework-dependent هستند و روی مقصد به ASP.NET Core Runtime 10 نیاز دارند. برای Linux می‌توانید از پوشهٔ خروجی با `dotnet Dorbit.Monitoring.dll` اجرا کنید.

```powershell
dotnet test
dotnet publish src/Dorbit.Monitoring -c Release -o artifacts/publish
```

در پوشه publish، مقادیر واقعی را در `appsettings.json` یا فایل custom اختیاری قرار دهید و با `dotnet Dorbit.Monitoring.dll` سرویس یا با `dotnet Dorbit.Monitoring.dll cli` منوی مدیریت توکن را اجرا کنید. working directory را همان پوشه publish قرار دهید.

تست‌ها احراز هویت، ورودی‌ها، Queue، routing، retry، کانال‌های HTTP/Slack با HTTP handler آزمایشی، زمان‌بندی بررسی‌ها و اولویت فایل‌های تنظیمات را پوشش می‌دهند. ارتباط با Slack/SMTP واقعی نیاز به اطلاعات محیط شما دارد.

مراجع پیاده‌سازی: [Hosted services و صف در ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/hosted-services)، [اعتبارسنجی JWT](https://learn.microsoft.com/en-us/dotnet/api/microsoft.identitymodel.tokens.tokenvalidationparameters). وابستگی Pkcs به نسخه 10.0.13 مقید شده تا اصلاح [هشدار امنیتی وابستگی MailKit](https://github.com/advisories/GHSA-846f-f764-76mx) اعمال شود.
