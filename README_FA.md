# AI SEO Platform — ASP.NET Core 10 + SQL Server

## تصمیم فناوری
بک‌اند و دیتابیس این پروژه از این نسخه به بعد:
- ASP.NET Core 10 / C#
- Entity Framework Core 10
- Microsoft SQL Server (Provider رسمی EF Core)
- ASP.NET Core Identity با Guid
- React + TypeScript برای پنل
- PHP برای افزونه WordPress
- Redis برای Cache/Queue در مراحل بعد

PostgreSQL و Npgsql دیگر Provider فعال این پروژه نیستند.

## تغییرات این بسته
- حذف Npgsql و جایگزینی با `Microsoft.EntityFrameworkCore.SqlServer`.
- تغییر `UseNpgsql` به `UseSqlServer`.
- تغییر نوع ستون تنظیمات از `jsonb` به `nvarchar(max)`.
- تنظیم Connection String توسعه برای SQL Server با Windows Authentication.
- افزودن SQL Server Row-Level Security مبتنی بر `SESSION_CONTEXT`.
- اصلاح Middleware برای set و clear کردن tenant context در همان درخواست/connection.
- حذف Migration مبتنی بر PostgreSQL از مسیر فعال EF Core.
- انتقال SQL قبلی PostgreSQL به `docs/archive/postgresql/` فقط برای سابقه؛ آن را روی SQL Server اجرا نکنید.
- اصلاح SitesController برای ثبت TenantId در سایت جدید.
- حذف پارامتر logger استفاده‌نشده از Middleware.

## انتخاب Connection String در Windows
در فایل `src/AISEO.Api/appsettings.Development.json` مقدار DefaultConnection تنظیم شده است:
`Server=localhost;Database=AISEO_Dev;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Encrypt=True`

اگر SQL Server Express دارید:
`Server=localhost\\SQLEXPRESS;Database=AISEO_Dev;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Encrypt=True`

اگر LocalDB دارید:
`Server=(localdb)\\MSSQLLocalDB;Database=AISEO_Dev;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Encrypt=True`

اگر Instance یا نام سرور شما متفاوت است، فقط Server را با نام واقعی Instance جایگزین کنید.

## اجرای دستورات در PowerShell
از ریشه پروژه:

```powershell
dotnet clean .\\src\\AISEO.Api\\AISEO.Api.csproj
dotnet restore .\\src\\AISEO.Api\\AISEO.Api.csproj
dotnet build .\\src\\AISEO.Api\\AISEO.Api.csproj
```

## نصب EF CLI در صورت نیاز
```powershell
dotnet tool install --global dotnet-ef --version 10.0.15
```
اگر قبلاً نصب شده:
```powershell
dotnet tool update --global dotnet-ef --version 10.0.15
```

## ساخت اولین Migration مخصوص SQL Server
ابتدا مطمئن شوید SQL Server در دسترس است و Connection String صحیح است. سپس:

```powershell
dotnet ef migrations add InitialSqlServerSchema --project .\\src\\AISEO.Infrastructure\\AISEO.Infrastructure.csproj --startup-project .\\src\\AISEO.Api\\AISEO.Api.csproj --output-dir Persistence\\Migrations
```

اعمال Migration:
```powershell
dotnet ef database update --project .\\src\\AISEO.Infrastructure\\AISEO.Infrastructure.csproj --startup-project .\\src\\AISEO.Api\\AISEO.Api.csproj
```

این Migration فقط موجودیت‌هایی را ایجاد می‌کند که فعلاً در AppDbContext نگاشت شده‌اند (Identity، Tenant، TenantMembership، Site و License). جداول کامل محصول هنوز باید به Entityها و Configurationهای EF Core اضافه شوند؛ بنابراین این مرحله را «اسکیمای کامل محصول» تلقی نکنید.

## Row-Level Security در SQL Server
پس از ایجاد جدول‌های dbo.sites و dbo.licenses، اسکریپت زیر را با حساب مدیر دیتابیس اجرا کنید:
`database/sqlserver/002_tenant_row_level_security.sql`

برنامه باید با یک Login/Database User عادی اجرا شود؛ نه sysadmin و نه db_owner. اسکریپت پایه RLS جدول‌های sites و licenses را پوشش می‌دهد. Migrationهای بعدی Predicateها را برای crawl_queue، crawl_page_results، پنج جدول normalized و crawl_runs اضافه کرده‌اند. در وضعیت فعلی ۱۰ جدول tenant-owned با ۵۰ predicate محافظت می‌شوند. هر جدول tenant-owned جدید باید در Migration خودش RLS و Query Filter مناسب دریافت کند.

Middleware:
- ابتدا فعال بودن حساب کاربر، عضویت فعال و فعال بودن Tenant را بررسی می‌کند.
- پس از اعتبارسنجی، یک SQL connection را برای محدوده درخواست باز و ثابت نگه می‌دارد؛ از transaction سراسری برای کل درخواست استفاده نمی‌کند.
- `SESSION_CONTEXT('tenant_id')` را روی همان connection تنظیم می‌کند.
- در مسیر موفقیت، خطا و لغو درخواست، مقدار tenant را با توکن مستقل پاک‌سازی می‌کند.
- اگر پاک‌سازی شکست بخورد، connection pool مربوط به آن connection را برای جلوگیری از استفاده مجدد ناامن پاک می‌کند.
- EF Core Query Filter نیز همچنان به‌عنوان لایه اول جداسازی فعال است.
- `UseRouting` پیش از Middleware اجرا می‌شود تا metadata مربوط به `[TenantScoped]` در دسترس باشد.
- فقط endpointهای دارای `[TenantScoped]` وارد این مسیر می‌شوند؛ endpointهای عمومی مانند `/health` به انتخاب Tenant نیاز ندارند.

## Docker اختیاری
اگر نمی‌خواهید از SQL Server نصب‌شده روی ویندوز استفاده کنید، سرویس SQL Server 2022 Developer در Compose با profile اختیاری قرار دارد. برای اجرای آن ابتدا متغیر MSSQL_SA_PASSWORD را در محیط تنظیم کنید و سپس:
```powershell
docker compose -f .\\infrastructure\\docker\\docker-compose.yml --profile sqlserver-docker up -d
```
Redis نیز در Compose موجود است.

## پیکربندی محرمانه و اجرای API
- `ConnectionStrings:DefaultConnection` و `Jwt:SigningKey` را در User Secrets یا Environment Variables نگه دارید؛ هیچ secretای را در Git commit نکنید.
- کلید JWT باید حداقل ۳۲ بایت باشد. برای اعتبارسنجی توکن‌ها، `Jwt:Issuer` و `Jwt:Audience` نیز باید در محیط اجرا مقداردهی شوند.
- اجرای API در Development: `dotnet run --project .\\src\\AISEO.Api\\AISEO.Api.csproj`
- بررسی سلامت سرویس: `https://localhost:<port>/health` یا آدرس HTTP نمایش‌داده‌شده در خروجی اجرا.

## نکات مهم
- نسخه‌های بسته‌های Microsoft EF Core در این پروژه روی 10.0.15 هم‌تراز شده‌اند.
- این بسته در محیط تولیدکننده Build نشده؛ پس از ادغام باید خروجی `dotnet restore`، `dotnet build` و تست اتصال به SQL Server بررسی شود.
- Migration PostgreSQL و SQLهای PostgreSQL قبلی را روی SQL Server اجرا نکنید.
- در حال حاضر RLS برای ۱۰ جدول tenant-owned با ۵۰ predicate تست Integration دارد. پیش از Production باید مجوزهای Runtime، پاک‌سازی SESSION_CONTEXT در connection pooling و مسیرهای واقعی خواندن/نوشتن نیز بررسی شوند.
- کلید JWT نمونه را با User Secrets یا Environment Variables جایگزین کنید.


## مدیریت وب‌سایت‌ها

تمام مسیرهای زیر نیازمند Bearer Token معتبر و هدر `X-Tenant-ID` هستند. سرور عضویت فعال کاربر در Tenant انتخاب‌شده را بررسی می‌کند و جداسازی داده‌ها با EF Core Query Filter و SQL Server RLS اعمال می‌شود.

- `GET /api/v1/sites`: فهرست حداکثر ۱۰۰ سایت فعال/در انتظار فضای کاری انتخاب‌شده؛ سایت‌های آرشیوشده نمایش داده نمی‌شوند.
- `GET /api/v1/sites/{id}`: جزئیات یک سایت در فضای کاری انتخاب‌شده.
- `POST /api/v1/sites`: ثبت سایت جدید. در نسخه فعلی فقط CMS از نوع `wordpress` پذیرفته می‌شود و وضعیت اولیه `pending` است.
- `PUT /api/v1/sites/{id}`: ویرایش نام سایت.
- `DELETE /api/v1/sites/{id}`: آرشیو نرم‌افزاری سایت با وضعیت `archived`. رکورد فیزیکی حذف نمی‌شود تا روابط احتمالی مجوزها و سوابق حفظ شوند.

نمونه ثبت سایت:
```json
{
  "name": "My WordPress Site",
  "url": "https://example.com",
  "cmsType": "wordpress"
}
```

نمونه ویرایش نام:
```json
{
  "name": "Updated Site Name"
}
```

## احراز هویت و مدیریت فضای کاری

مسیرهای نسخه اول Authentication:
- `POST /api/v1/auth/register`: ساخت حساب توسعه‌ای، ایجاد Tenant و عضویت اولیه با نقش `owner`.
- `POST /api/v1/auth/login`: ورود با ایمیل و رمز عبور و دریافت JWT.
- `GET /api/v1/auth/me`: دریافت مشخصات کاربر و فهرست Tenantهای فعال؛ نیازمند Bearer Token.

نمونه بدنه ثبت‌نام در Development:
```json
{
  "displayName": "Test User",
  "email": "user@example.com",
  "workspaceName": "My Workspace",
  "password": "Use-A-Strong-Password-123!"
}
```

نمونه ورود:
```json
{
  "email": "user@example.com",
  "password": "Use-A-Strong-Password-123!"
}
```

پاسخ موفق شامل `accessToken`، نوع `Bearer`، زمان انقضا، اطلاعات کاربر و Tenantهای در دسترس است. برای فراخوانی APIهای Tenant-scoped، توکن را در هدر `Authorization: Bearer <token>` و شناسه Tenant انتخاب‌شده را در هدر `X-Tenant-ID` ارسال کنید. سرور عضویت و وضعیت حساب و Tenant را مجدداً بررسی می‌کند؛ ارسال شناسه Tenant به‌تنهایی مجوز دسترسی نیست.

محدودیت‌های امنیتی نسخه فعلی:
- رمز عبور حداقل ۱۲ کاراکتر و شامل حروف بزرگ، حروف کوچک، عدد و نماد است.
- پس از ۵ تلاش ناموفق، حساب برای ۱۵ دقیقه قفل می‌شود.
- درخواست‌های ورود و ثبت‌نام به ۱۰ درخواست در دقیقه برای هر IP محدود شده‌اند.
- ثبت‌نام عمومی فعلاً فقط در محیط Development فعال است. در محیط‌های غیر Development، ثبت‌نام تا زمان پیکربندی سرویس ارسال و تأیید ایمیل با پاسخ 503 غیرفعال است.
- در محیط‌های غیر Development، ورود به حساب نیازمند تأیید ایمیل است. جریان ارسال و تأیید ایمیل هنوز پیاده‌سازی نشده و پیش‌نیاز انتشار عمومی است.
- Access Token فعلی ۳۰ دقیقه اعتبار دارد (قابل تنظیم با `Jwt:AccessTokenMinutes` و محدود به ۵ تا ۱۲۰ دقیقه). Refresh Token هنوز پیاده‌سازی نشده است.
- ثبت‌نام در Development حساب و Tenant را فعال می‌کند و کاربر را با نقش `owner` عضو آن می‌کند؛ این رفتار را برای Production بدون تکمیل تأیید ایمیل و کنترل‌های ضدسوءاستفاده فعال نکنید.

تنظیمات JWT موردنیاز:
- `Jwt:SigningKey`: کلید محرمانه حداقل ۳۲ بایت.
- `Jwt:Issuer`: صادرکننده توکن.
- `Jwt:Audience`: مخاطب توکن.
- `Jwt:AccessTokenMinutes`: اختیاری؛ پیش‌فرض ۳۰ دقیقه.

این مقادیر را فقط در User Secrets یا Environment Variables نگهداری کنید و در Git commit نکنید.


## تاریخچه اجرای Crawl

هر درخواست جدید برای خزش یک رکورد مستقل در `dbo.crawl_runs` ایجاد می‌کند. آیتم‌های صف با `crawl_run_id` به همان اجرا متصل می‌شوند؛ بنابراین اجرای بعدی نتایج اجرای قبلی را بازنویسی نمی‌کند. Migration تاریخچه، صف‌های موجود را برای هر سایت به یک اجرای مبنا نسبت می‌دهد تا داده‌های قبلی قابل مشاهده بمانند.

API تاریخچه:
- `GET /api/v1/sites/{siteId}/crawls?page=1&pageSize=20`: فهرست اجراها همراه با وضعیت، تعداد صفحات، تعداد موفق/ناموفق، میانگین امتیاز سئو و میانگین پوشش ارزیابی. میانگین‌ها روی تمام نتایج صفحه ذخیره‌شده هر اجرا که مقدار معتبر دارند محاسبه می‌شوند؛ صفحه‌بندی API و وضعیت فعلی ردیف صف، به‌تنهایی دامنه محاسبه را محدود نمی‌کند.
- `GET /api/v1/sites/{siteId}/pages?crawlRunId={crawlRunId}`: صفحات یک اجرای مشخص. اگر `crawlRunId` ارسال نشود، آخرین اجرا انتخاب می‌شود.

وضعیت‌های اجرا:
- `queued`: در صف انتظار
- `running`: در حال پردازش
- `completed`: تکمیل بدون خطای نهایی
- `completed_with_errors`: تکمیل با برخی صفحات ناموفق
- `failed`: تمام صفحات اجرا ناموفق بوده‌اند

جدول `crawl_runs` نیز مانند سایر داده‌های متعلق به Tenant با SQL Server Row-Level Security محافظت می‌شود. در migration جدید پنج predicate به سیاست جداسازی اضافه شده و تست Integration پوشش ۵۰ predicate روی ۱۰ جدول tenant-owned را بررسی می‌کند.

## فهرست مشکلات سئو

- `GET /api/v1/sites/{siteId}/issues?crawlRunId={crawlRunId}`: فهرست تمام رخدادهای مشکلات در اجرای انتخاب‌شده، مستقل از صفحه‌بندی صفحات.
- فیلتر اختیاری بر اساس شدت، دسته و جست‌وجو در کد، توضیحات، پیشنهاد اصلاح و URL.
- پاسخ شامل تعداد رخدادها، انواع مشکل متمایز، صفحات درگیر و ردیف‌های صفحه‌بندی‌شده است.
- اگر شناسه اجرا ارسال نشود، آخرین اجرای سایت انتخاب می‌شود. اعتبارسنجی Tenant و سایت و SQL Server RLS مانند سایر مسیرهای مشتری اعمال می‌شود.
- جزئیات قرارداد API در `docs/CRAWL_ISSUE_INVENTORY_FA.md` ثبت شده است.

## آمار نمای کلی پنل مشتری

نمای کلی سایت و اجرای خزش را به‌صورت مستقل انتخاب می‌کند. تعداد صفحات ذخیره‌شده از کل نتایج اجرای انتخاب‌شده خوانده می‌شود؛ میانگین امتیاز و پوشش ارزیابی از تمام نتایج ذخیره‌شده صفحات همان اجرا که مقدار معتبر دارند محاسبه می‌شوند. رخدادهای مشکلات نیز از خلاصه سراسری API فهرست مشکلات دریافت می‌شوند و به ۵۰ صفحه بارگذاری‌شده در جدول صفحات محدود نیستند. تعداد رخدادها شامل نکات اطلاعاتی با شدت صفر نیز می‌شود. این میانگین‌ها شاخص کل دامنه نیستند.
