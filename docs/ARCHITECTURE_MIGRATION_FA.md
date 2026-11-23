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

Middleware پس از بررسی عضویت فعال، transaction را باز می‌کند، SESSION_CONTEXT را تنظیم می‌کند و پیش از پایان درخواست آن را پاک می‌کند. Runtime login نباید sysadmin یا db_owner باشد.

## موارد تکمیل‌نشده
- Entity/Configuration تمام جداول محصول.
- Migration کامل و Snapshot.
- RLS برای همه جدول‌های tenant-owned.
- تست integration با SQL Server واقعی و connection pooling.
- مدیریت مسیر Platform Admin و Site Connector به‌صورت جدا.
