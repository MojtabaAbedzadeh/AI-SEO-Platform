# تصمیم معماری: مهاجرت از PostgreSQL به SQL Server

از این نسخه به بعد SQL Server پایگاه داده اصلی AI SEO Platform است.
Provider فعال EF Core: `Microsoft.EntityFrameworkCore.SqlServer`.

## پیامدهای مهاجرت
- `UseNpgsql` حذف و `UseSqlServer` جایگزین شده است.
- `Npgsql.EntityFrameworkCore.PostgreSQL` حذف شده است.
- نوع JSONB به NVARCHAR(MAX) تغییر کرده است؛ JSON validation/queryها باید با امکانات SQL Server و نیازهای واقعی طراحی شوند.
- PostgreSQL RLS با SQL Server RLS مبتنی بر SESSION_CONTEXT جایگزین شده است.
- SQLهای قبلی PostgreSQL صرفاً در آرشیو باقی مانده‌اند و نباید اجرا شوند.
- Migration جدید باید با ابزار EF Core و Provider SQL Server تولید شود.

## Multi-Tenancy
دو لایه جداسازی:
1. EF Core Global Query Filters با TenantContext scoped.
2. SQL Server Row-Level Security با SESSION_CONTEXT.

Middleware پس از بررسی عضویت فعال، یک اتصال SQL را برای محدوده درخواست باز و ثابت نگه می‌دارد، SESSION_CONTEXT را تنظیم می‌کند و پیش از پایان درخواست آن را پاک می‌کند. برای کل درخواست transaction سراسری باز نمی‌شود. Runtime login نباید sysadmin یا db_owner باشد.

## وضعیت و موارد تکمیل‌نشده
- Entity/Configuration همه جداول محصول هنوز کامل نیست. `CrawlRun` و ارتباط `CrawlQueueEntry` با آن در EF نگاشت شده‌اند؛ نتایج صفحه و جداول فرزند normalized همچنان با SQL مدیریت می‌شوند.
- Migrationها و Model Snapshot برای موجودیت‌های نگاشت‌شده به‌روز هستند، اما اسکیمای کامل همه قابلیت‌های محصول هنوز وجود ندارد.
- RLS فعلاً ۱۰ جدول tenant-owned را با ۵۰ predicate پوشش می‌دهد؛ جدول‌های آینده نیز باید به‌صورت tenant-scoped اضافه شوند.
- تست Integration با SQL Server برای Migrationها و RLS وجود دارد؛ تست کامل connection-pooling، API End-to-End و همه مسیرهای Production هنوز لازم است.
- مدیریت مسیر Platform Admin و Site Connector به‌صورت جدا هنوز تکمیل نشده است.
