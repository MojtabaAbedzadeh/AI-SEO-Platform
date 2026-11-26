# راهنمای تست و اعتبارسنجی

## اجرای تست‌های خودکار

از ریشه مخزن:

```bash
dotnet test src/AISEO.Infrastructure.Tests/AISEO.Infrastructure.Tests.csproj --configuration Release
```

## پوشش فعلی

تست‌های `TenantQueryFilterTests` موارد زیر را بررسی می‌کنند:

- وقتی TenantContext تنظیم نشده است، Query مربوط به سایت‌ها نتیجه‌ای برنمی‌گرداند.
- سایت‌های Tenant A در Query مربوط به Tenant B دیده نمی‌شوند و برعکس.
- مجوزهای ثبت‌شده برای یک Tenant در Query Tenant دیگر دیده نمی‌شوند.
- پس از پاک‌سازی TenantContext، فیلترها به حالت fail-closed برمی‌گردند.

پروژه تست Integration با SQL Server نیز اضافه شده است. این تست در صورت فراهم بودن متغیر محیطی `AISEO_TEST_SQLSERVER`، رفتار واقعی RLS را برای خواندن Tenantها، جلوگیری از درج بین‌مستاجری و پاک‌سازی وضعیت Session در اتصال pooled بررسی می‌کند. اجرای آن در GitHub Actions با سرویس SQL Server انجام می‌شود.

این تست‌ها با EF Core InMemory اجرا می‌شوند. آن‌ها فقط رفتار Query Filter در لایه برنامه را بررسی می‌کنند و جایگزین تست SQL Server نیستند.

## تست‌های الزامی پیش از Production

این موارد هنوز باید با SQL Server واقعی و حساب کاربری Runtime با حداقل مجوز اجرا شوند:

1. اجرای Migrationها روی دیتابیس خالی و دیتابیس دارای نسخه قبلی.
2. اجرای اسکریپت RLS دو بار و بررسی پایدار ماندن Policy.
3. بررسی FILTER و BLOCK Predicate برای درج، خواندن، ویرایش و حذف در جدول‌های `sites` و `licenses`.
4. بررسی جلوگیری از دسترسی Tenant A به داده Tenant B.
5. بررسی پاک‌سازی `SESSION_CONTEXT` در درخواست موفق، خطادار و لغوشده.
6. اجرای درخواست‌های متوالی روی Connection Pool برای اطمینان از عدم نشت Tenant قبلی.
7. بررسی اینکه حساب Runtime عضو `db_owner` یا `sysadmin` نیست.
8. تست احراز هویت، قفل موقت حساب، محدودیت نرخ و کنترل دسترسی Endpointها.

## محدودیت پوشش

تست‌های واحد Query Filterهای EF Core و تست Integration با SQL Server برای اجرای Migrationها و بررسی RLS وجود دارند. با این حال، تست End-to-End برای API، تست تأیید ایمیل، تست Refresh Token و تست مجوزهای نقش‌ها هنوز پیاده‌سازی نشده‌اند.

تا زمانی که تست‌های SQL Server و امنیتی بالا اجرا و موفق نشده‌اند، این نسخه برای داده واقعی مشتریان آماده Production محسوب نمی‌شود.


## تاریخچه اجرای Crawl

Migration `20261127090000_AddCrawlRunHistory` جدول `crawl_runs` را ایجاد می‌کند، صف‌های موجود را به اجرای مبنا متصل می‌کند و برای هر اجرای جدید شناسه مستقل می‌سازد. جدول جدید پنج predicate مربوط به FILTER و BLOCK را دریافت می‌کند.

تست Integration با SQL Server اکنون ۵۰ predicate را روی ۱۰ جدول tenant-owned بررسی می‌کند؛ از جمله خواندن و جلوگیری از درج بین‌مستاجری در `crawl_runs`. تست‌های مدل نیز جداسازی Query مربوط به CrawlRun و ارتباط CrawlQueueEntry با اجرای مربوط را پوشش می‌دهند.
