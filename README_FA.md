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

برنامه باید با یک Login/Database User عادی اجرا شود؛ نه sysadmin و نه db_owner. اسکریپت RLS فعلاً فقط جدول‌های sites و licenses را پوشش می‌دهد. برای هر جدول tenant-owned جدید باید predicate اضافه شود.

Middleware:
- ابتدا عضویت فعال کاربر را بررسی می‌کند.
- سپس transaction باز می‌کند.
- `SESSION_CONTEXT('tenant_id')` را تنظیم می‌کند.
- پس از اتمام درخواست آن را پاک می‌کند تا روی connection pool باقی نماند.
- EF Core Query Filter نیز همچنان به‌عنوان لایه اول جداسازی فعال است.

## Docker اختیاری
اگر نمی‌خواهید از SQL Server نصب‌شده روی ویندوز استفاده کنید، سرویس SQL Server 2022 Developer در Compose با profile اختیاری قرار دارد. برای اجرای آن ابتدا متغیر MSSQL_SA_PASSWORD را در محیط تنظیم کنید و سپس:
```powershell
docker compose -f .\\infrastructure\\docker\\docker-compose.yml --profile sqlserver-docker up -d
```
Redis نیز در Compose موجود است.

## نکات مهم
- نسخه‌های بسته‌های Microsoft EF Core در این پروژه روی 10.0.15 هم‌تراز شده‌اند.
- این بسته در محیط تولیدکننده Build نشده؛ پس از ادغام باید خروجی `dotnet restore`، `dotnet build` و تست اتصال به SQL Server بررسی شود.
- Migration PostgreSQL و SQLهای PostgreSQL قبلی را روی SQL Server اجرا نکنید.
- قبل از Production، RLS باید برای همه جداول tenant-owned تکمیل و با دو Tenant واقعی تست شود.
- کلید JWT نمونه را با User Secrets یا Environment Variables جایگزین کنید.
