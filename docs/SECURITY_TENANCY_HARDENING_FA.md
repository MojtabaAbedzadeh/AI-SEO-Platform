# سخت‌سازی امنیت و جداسازی Tenantها

## هدف

این سند تغییرات فاز امنیت را ثبت می‌کند. هدف، جلوگیری از تحمیل Tenant Header به endpointهای مرکزی و کاهش خطر نشت داده بین مشتریان است.

## تغییرات این فاز

### 1. انتخاب صریح endpointهای Tenant-scoped

- ویژگی `[TenantScoped]` برای علامت‌گذاری Controller یا Actionهای وابسته به Tenant اضافه شده است.
- Middleware فقط برای endpointهایی که این ویژگی را دارند، انتخاب Tenant را انجام می‌دهد.
- Controller مربوط به `SitesController` با این ویژگی علامت‌گذاری شده است.
- endpointهای مرکزی، احراز هویت و health check می‌توانند مستقل از Tenant انتخاب شوند؛ با این شرط که مجوزهای اختصاصی خود را داشته باشند.
- هر endpoint جدیدی که به داده tenant-owned دسترسی دارد باید صریحاً `[TenantScoped]` دریافت کند.

### 2. ترتیب کنترل درخواست Tenant-scoped

1. احراز هویت توسط JWT.
2. دریافت `X-Tenant-ID`.
3. اعتبارسنجی قالب شناسه Tenant.
4. استخراج شناسه کاربر از Claim.
5. بررسی عضویت فعال کاربر در Tenant انتخاب‌شده.
6. بررسی فعال بودن Tenant.
7. باز کردن و ثابت نگه‌داشتن یک اتصال SQL برای محدوده درخواست.
8. تنظیم SQL Server `SESSION_CONTEXT('tenant_id')` روی همان اتصال.
9. اجرای endpoint با TenantContext و EF Query Filter فعال؛ بدون تراکنش سراسری درخواست.
10. پاک‌سازی SESSION_CONTEXT در finally، حتی در خطا یا لغو درخواست.
11. در صورت شکست پاک‌سازی، خارج کردن اتصال از pool با ClearPool.
12. بستن اتصال و پاک‌سازی TenantContext در finally.

### 3. SQL Server RLS

اسکریپت `database/sqlserver/002_tenant_row_level_security.sql` دیگر در هر اجرا Policy را Drop و Recreate نمی‌کند. در اجرای نخست Policy ایجاد می‌شود و در اجراهای بعدی فقط در صورت غیرفعال بودن، دوباره فعال می‌شود.

اسکریپت پایه `database/sqlserver/002_tenant_row_level_security.sql` جدول‌های `dbo.sites` و `dbo.licenses` را محافظت می‌کند. Migrationهای بعدی Predicateهای RLS را به جدول‌های Crawl اضافه کرده‌اند.

### پوشش فعلی RLS

در شاخه فعلی، ۱۰ جدول tenant-owned با ۵ predicate برای هر جدول محافظت می‌شوند:
- `dbo.sites`
- `dbo.licenses`
- `dbo.crawl_queue`
- `dbo.crawl_page_results`
- `dbo.crawl_page_headings`
- `dbo.crawl_page_links`
- `dbo.crawl_page_images`
- `dbo.crawl_page_alternate_languages`
- `dbo.crawl_page_structured_data`
- `dbo.crawl_runs`

تست Integration با SQL Server تعداد ۵۰ predicate روی این ۱۰ جدول را بررسی می‌کند. جدول‌های tenant-owned جدید نیز باید در همان Migration مربوط به ایجاد جدول، Query Filter و RLS کامل داشته باشند.

## مرز اعتماد و محدودیت‌ها

- `SESSION_CONTEXT` به‌تنهایی هویت کاربر را اثبات نمی‌کند؛ اعتبارسنجی عضویت در API الزامی است.
- RLS یک لایه دفاعی در برابر خطاهای Query است، نه جایگزین کنترل دسترسی.
- حساب Runtime نباید عضو `sysadmin` یا `db_owner` باشد و نباید مجوز تغییر Policy یا Predicate را داشته باشد.
- جدول‌های `tenants` و `tenant_user` در این مرحله Control Plane هستند؛ Middleware برای اعتبارسنجی عضویت قبل از تنظیم SESSION_CONTEXT به آن‌ها دسترسی محدود دارد. این جداول نباید از API مشتری بدون Authorization اختصاصی قابل خواندن باشند.
- دسترسی Platform Admin هنوز در این فاز پیاده‌سازی نشده است. endpoint مرکزی باید با Policy و نقش اختصاصی محافظت شود؛ افزودن یک bypass عمومی برای RLS قابل قبول نیست.
- endpoint tenant-owned جدید بدون `[TenantScoped]` یک خطای امنیتی محسوب می‌شود.

## ماتریس تست پذیرش

| سناریو | انتظار |
|---|---|
| درخواست ناشناس به Sites | 401 توسط Authorization |
| درخواست احراز هویت‌شده به Sites بدون X-Tenant-ID | 400 و کد TENANT_REQUIRED |
| Tenant نامعتبر یا بدون عضویت فعال | 403 و کد TENANT_FORBIDDEN |
| Tenant غیرفعال | 403 |
| کاربر عضو Tenant A، درخواست با Tenant B | 403 |
| فهرست سایت‌ها در Tenant A | فقط سایت‌های A |
| فهرست سایت‌ها در Tenant B | فقط سایت‌های B |
| درج Site با TenantId متفاوت از Context | رد توسط RLS |
| تغییر مالکیت Site به Tenant دیگر | رد توسط RLS و/یا FK |
| endpoint مرکزی بدون TenantScoped | Tenant Header لازم ندارد؛ Authorization مستقل الزامی است |
| درخواست بعدی روی اتصال pooled | SESSION_CONTEXT درخواست قبلی نباید باقی مانده باشد |

## تست عملیاتی لازم پیش از Production

1. ساخت دو Tenant مستقل با دو کاربر و عضویت جداگانه.
2. ایجاد حداقل یک Site برای هر Tenant.
3. اجرای درخواست‌های GET و POST با هر دو هویت.
4. تلاش برای خواندن و تغییر Site متعلق به Tenant دیگر.
5. اجرای چند درخواست متوالی برای بررسی پاک شدن SESSION_CONTEXT در connection pooling.
6. بررسی مجوزهای SQL Runtime و اطمینان از نبود db_owner/sysadmin.
7. اجرای تست خودکار Integration با SQL Server واقعی یا محیط تست معادل برای تمام ۱۰ جدول فعلی و هر جدول tenant-owned جدید.

## وضعیت

این تغییرات سخت‌سازی اولیه‌اند. با وجود پوشش فعلی ۱۰ جدول و تست ۵۰ predicate، این وضعیت به‌تنهایی آمادگی Production را ثابت نمی‌کند. مجوزهای Runtime، connection pooling، تمام مسیرهای نوشتن و هر جدول tenant-owned جدید باید پیش از انتشار نهایی اعتبارسنجی شوند.
