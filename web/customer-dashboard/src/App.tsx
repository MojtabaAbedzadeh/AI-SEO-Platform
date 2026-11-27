import { useEffect, useState, type FormEvent, type ReactNode } from "react";
import {
  Activity, AlertCircle, ArrowDownLeft, ArrowLeftRight, ArrowUpLeft, BarChart3, Check,
  CircleHelp, ExternalLink, Globe2, LayoutDashboard, LogOut,
  History, Menu, Plus, RefreshCw, Search, Settings, ShieldCheck, Sparkles, X, Zap
} from "lucide-react";
import { addSite, compareCrawlRuns, crawlSite, currentUser, listCrawlIssues, listCrawlRuns, listPages, listSites, pageDetail, signIn } from "./lib/api";
import type { CrawlIssueList, CrawlIssueSummary, CrawlRun, CrawlRunComparison, Page, PageDetail, Session, Site } from "./types";

type Tab = "overview" | "sites" | "pages" | "history" | "comparison" | "issues" | "settings";
const STORAGE_KEY = "aiseo.customer.session";
const tabs: Array<{ id: Tab; label: string; icon: typeof LayoutDashboard }> = [
  { id: "overview", label: "نمای کلی", icon: LayoutDashboard },
  { id: "sites", label: "وب‌سایت‌های من", icon: Globe2 },
  { id: "pages", label: "تحلیل صفحات", icon: BarChart3 },
  { id: "history", label: "تاریخچه خزش", icon: History },
  { id: "comparison", label: "مقایسه اجراها", icon: ArrowLeftRight },
  { id: "issues", label: "مشکلات سئو", icon: AlertCircle },
  { id: "settings", label: "تنظیمات حساب", icon: Settings }
];
const titles: Record<Tab, string> = {
  overview: "نمای کلی", sites: "وب‌سایت‌های من", pages: "تحلیل صفحات",
  history: "تاریخچه خزش", comparison: "مقایسه اجراها", issues: "مشکلات سئو", settings: "تنظیمات حساب"
};
function readSession(): Session | null {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) return null;

    const value = JSON.parse(raw) as Partial<Session>;
    const valid =
      typeof value.accessToken === "string" &&
      value.accessToken.length > 0 &&
      typeof value.activeTenantId === "string" &&
      !!value.user &&
      typeof value.user.id === "string" &&
      typeof value.user.email === "string" &&
      typeof value.user.displayName === "string" &&
      Array.isArray(value.tenants);

    if (!valid) {
      localStorage.removeItem(STORAGE_KEY);
      return null;
    }

    return value as Session;
  } catch {
    localStorage.removeItem(STORAGE_KEY);
    return null;
  }
}
function storeSession(value: Session | null) {
  if (value) localStorage.setItem(STORAGE_KEY, JSON.stringify(value));
  else localStorage.removeItem(STORAGE_KEY);
}
function dateText(value?: string) {
  if (!value) return "—";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? "—" : new Intl.DateTimeFormat("fa-IR", {
    year: "numeric", month: "short", day: "numeric", hour: "2-digit", minute: "2-digit"
  }).format(date);
}
function scoreText(value: number | null | undefined) {
  return value == null ? "—" : Math.round(value).toLocaleString("fa-IR");
}
function statusText(value: string) {
  return ({ active: "فعال", pending: "در انتظار بررسی", archived: "بایگانی‌شده", paused: "متوقف" } as Record<string, string>)[value] ?? value;
}
function crawlRunStatusText(value: string) {
  return ({
    queued: "در صف انتظار",
    running: "در حال اجرا",
    completed: "تکمیل‌شده",
    completed_with_errors: "تکمیل با خطا",
    failed: "ناموفق"
  } as Record<string, string>)[value] ?? value;
}

function comparisonChangeText(value: string) {
  return ({
    new: "فقط در اجرای جدید",
    removed: "فقط در اجرای مبنا",
    unscored: "فاقد امتیاز در یکی از اجراها",
    improved: "بهبود",
    declined: "افت",
    unchanged: "بدون تغییر"
  } as Record<string, string>)[value] ?? "نامشخص";
}
function issueChangeText(value: string) {
  return ({
    new: "مشکل جدید",
    resolved: "رفع‌شده",
    increased: "گسترش در صفحات بیشتر",
    decreased: "کاهش در صفحات درگیر",
    unchanged: "بدون تغییر"
  } as Record<string, string>)[value] ?? "نامشخص";
}
function scoreDeltaText(value: number | null) {
  if (value == null) return "—";
  const sign = value > 0 ? "+" : "";
  return sign + new Intl.NumberFormat("fa-IR", { maximumFractionDigits: 1 }).format(value);
}
function scoreDeltaClass(value: number | null) {
  return value == null || value === 0 ? "neutral" : value > 0 ? "positive" : "negative";
}
function severityText(value: string | number) {
  return ({ "0": "اطلاعاتی", "1": "کم", "2": "متوسط", "3": "زیاد", "4": "بحرانی", info: "اطلاعاتی", low: "کم", medium: "متوسط", high: "زیاد", critical: "بحرانی" } as Record<string, string>)[String(value).toLowerCase()] ?? "بررسی";
}
function severityClass(value: string | number) {
  const key = String(value).toLowerCase();
  if (key === "4" || key === "critical") return "critical";
  if (key === "3" || key === "high") return "high";
  if (key === "2" || key === "medium") return "medium";
  if (key === "1" || key === "low") return "low";
  return "info";
}

function categoryText(value: string | number) {
  return ({
    "0": "فنی", technical: "فنی",
    "1": "متادیتا", metadata: "متادیتا",
    "2": "کیفیت محتوا", contentquality: "کیفیت محتوا",
    "3": "سرفصل‌ها", headings: "سرفصل‌ها",
    "4": "تصاویر", images: "تصاویر",
    "5": "لینک‌ها", links: "لینک‌ها"
  } as Record<string, string>)[String(value).toLowerCase()] ?? "سایر";
}
function Login({ onSubmit }: { onSubmit: (email: string, password: string) => Promise<void> }) {
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function submit(event: FormEvent) {
    event.preventDefault(); setBusy(true); setError("");
    try { await onSubmit(email, password); }
    catch (err) { setError(err instanceof Error ? err.message : "ورود انجام نشد."); }
    finally { setBusy(false); }
  }
  return <main className="login">
    <section className="login-art"><div className="brand"><Sparkles size={22} /><b>AI SEO</b><small>PLATFORM</small></div><span className="kicker">AI-POWERED SEO WORKSPACE</span><h1>سئوی سایتت را<br />هوشمندانه مدیریت کن.</h1><p>از خزش صفحات تا شناسایی مشکلات و پایش کیفیت سئو، همه‌چیز در یک فضای یکپارچه.</p><div className="feature"><ShieldCheck size={18} /> گزارش‌های مبتنی بر داده واقعی</div><div className="feature"><Zap size={18} /> تحلیل سریع و قابل پیگیری</div></section>
    <section className="login-side"><form className="login-card" onSubmit={submit}><div className="brand-mark"><Sparkles size={22} /></div><span className="kicker">خوش آمدید</span><h2>ورود به حساب کاربری</h2><p>برای مشاهده گزارش سایت‌ها وارد فضای کاری خود شوید.</p><label>ایمیل</label><input type="email" dir="ltr" required autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} placeholder="name@example.com" /><label>رمز عبور</label><input type="password" required autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} placeholder="رمز عبور خود را وارد کنید" />{error && <div className="error"><AlertCircle size={15} />{error}</div>}<button className="primary wide" disabled={busy}>{busy && <RefreshCw className="spin" size={16} />}{busy ? "در حال ورود..." : "ورود به پنل"}</button><small className="login-help"><CircleHelp size={14} /> ثبت‌نام عمومی در Production غیرفعال است. برای دریافت حساب با مدیر سامانه تماس بگیرید.</small></form></section>
  </main>;
}

function Empty({ title, description, action }: { title: string; description: string; action?: ReactNode }) {
  return <div className="empty"><div className="empty-icon"><Search size={22} /></div><b>{title}</b><p>{description}</p>{action}</div>;
}
function Metric({ icon, label, value, note, color }: { icon: ReactNode; label: string; value: string; note: string; color: string }) {
  return <div className="metric"><div className={"metric-icon " + color}>{icon}</div><span>{label}</span><strong>{value}</strong><small>{note}</small></div>;
}
function Score({ value }: { value: number | null }) {
  if (value == null) return <span className="score empty-score">ارزیابی نشده</span>;
  return <span className={"score " + (value >= 80 ? "good" : value >= 60 ? "warn" : "bad")}>{scoreText(value)} از ۱۰۰</span>;
}
function PageTable({ pages, open }: { pages: Page[]; open: (id: string) => void }) {
  return <div className="table-scroll"><table><thead><tr><th>صفحه</th><th>کد پاسخ</th><th>کلمات</th><th>امتیاز</th><th>پوشش</th><th>آخرین خزش</th></tr></thead><tbody>{pages.map((page) => <tr key={page.id}><td><button className="page-link" onClick={() => open(page.id)}><b>{page.title || "بدون عنوان"}</b><small>{page.finalUrl}</small></button></td><td>{page.httpStatus ?? "—"}</td><td>{page.wordCount.toLocaleString("fa-IR")}</td><td><Score value={page.seoScore} /></td><td>{page.seoCoveragePercent.toLocaleString("fa-IR")}٪</td><td>{dateText(page.crawledAt)}</td></tr>)}</tbody></table></div>;
}

export default function App() {
  const [session, setSession] = useState<Session | null>(readSession);
  const [tab, setTab] = useState<Tab>("overview");
  const [sites, setSites] = useState<Site[]>([]);
  const [runs, setRuns] = useState<CrawlRun[]>([]);
  const [runPageNumber, setRunPageNumber] = useState(1);
  const [runTotalPages, setRunTotalPages] = useState(0);
  const [runTotalCount, setRunTotalCount] = useState(0);
  const [selectedRunId, setSelectedRunId] = useState("");
  const [busyRuns, setBusyRuns] = useState(false);
  const [comparisonFromRunId, setComparisonFromRunId] = useState("");
  const [comparisonToRunId, setComparisonToRunId] = useState("");
  const [comparisonPage, setComparisonPage] = useState(1);
  const [comparisonResult, setComparisonResult] = useState<CrawlRunComparison | null>(null);
  const [busyComparison, setBusyComparison] = useState(false);
  const [issuePage, setIssuePage] = useState(1);
  const [issueSearch, setIssueSearch] = useState("");
  const [issueSeverity, setIssueSeverity] = useState("");
  const [issueCategory, setIssueCategory] = useState("");
  const [issueResult, setIssueResult] = useState<CrawlIssueList | null>(null);
  const [busyIssues, setBusyIssues] = useState(false);
  const [overviewIssueSummary, setOverviewIssueSummary] = useState<CrawlIssueSummary | null>(null);
  const [busyOverviewIssues, setBusyOverviewIssues] = useState(false);
  const [siteId, setSiteId] = useState("");
  const [pageNumber, setPageNumber] = useState(1);
  const [pageResult, setPageResult] = useState<Awaited<ReturnType<typeof listPages>> | null>(null);
  const [busySites, setBusySites] = useState(false);
  const [busyPages, setBusyPages] = useState(false);
  const [busyCrawl, setBusyCrawl] = useState("");
  const [addOpen, setAddOpen] = useState(false);
  const [detail, setDetail] = useState<PageDetail | null>(null);
  const [detailBusy, setDetailBusy] = useState(false);
  const [toast, setToast] = useState("");
  const [error, setError] = useState("");
  const [refresh, setRefresh] = useState(0);
  const [mobileMenu, setMobileMenu] = useState(false);

  const pages = pageResult?.items ?? [];
  const selectedSite = sites.find((site) => site.id === siteId) ?? null;
  const selectedRun = runs.find((run) => run.id === selectedRunId) ?? null;
  const average = selectedRun?.averageSeoScore ?? null;
  const coverage = selectedRun?.averageCoveragePercent ?? null;
  const tenant = session?.tenants.find((item) => item.id === session.activeTenantId);

  function setAuth(next: Session | null) { setSession(next); storeSession(next); }
  async function handleLogin(email: string, password: string) {
    const next = await signIn(email, password);
    if (!next.user || typeof next.user.displayName !== "string" || !Array.isArray(next.tenants)) {
      throw new Error("پاسخ ورود از سرور ناقص است. ساختار اطلاعات کاربر و فضای کاری را بررسی کنید.");
    }
    if (!next.activeTenantId) throw new Error("برای این حساب فضای کاری فعالی پیدا نشد.");
    setAuth(next);
  }
  function logout() { setAuth(null); setSites([]); setPageResult(null); setTab("overview"); }

  useEffect(() => {
    if (!session?.accessToken) return;
    let live = true;
    currentUser(session).then((profile) => {
      if (!live) return;
      if (!profile.user || !profile.user.id || !profile.user.email ||
          typeof profile.user.displayName !== "string" || !Array.isArray(profile.tenants)) {
        throw new Error("پاسخ اطلاعات حساب از سرور معتبر نیست.");
      }
      const active = profile.tenants.some((item) => item.id === session.activeTenantId)
        ? session.activeTenantId
        : (profile.tenants[0]?.id ?? session.activeTenantId);
      setAuth({ ...session, user: profile.user, tenants: profile.tenants, activeTenantId: active });
    }).catch(() => { if (live) logout(); });
    return () => { live = false; };
  }, [session?.accessToken]);

  useEffect(() => {
    if (!session?.accessToken || !session.activeTenantId) return;
    let live = true; setBusySites(true); setError("");
    listSites(session).then((items) => {
      if (!live) return;
      setSites(items);
      setSiteId((old) => items.some((item) => item.id === old) ? old : (items[0]?.id ?? ""));
    }).catch((err) => { if (live) setError(err instanceof Error ? err.message : "دریافت سایت‌ها ناموفق بود."); })
      .finally(() => { if (live) setBusySites(false); });
    return () => { live = false; };
  }, [session?.accessToken, session?.activeTenantId, refresh]);

  useEffect(() => {
    setComparisonFromRunId("");
    setComparisonToRunId("");
    setComparisonResult(null);
    setComparisonPage(1);
    setIssuePage(1);
    setIssueSearch("");
    setIssueSeverity("");
    setIssueCategory("");
    setIssueResult(null);
  }, [siteId, session?.activeTenantId]);

  useEffect(() => {
    setIssuePage(1);
    setIssueResult(null);
  }, [selectedRunId]);

  useEffect(() => {
    if (!session?.accessToken || !session.activeTenantId || !siteId) {
      setRuns([]);
      setRunTotalPages(0);
      setRunTotalCount(0);
      setSelectedRunId("");
      setComparisonFromRunId("");
      setComparisonToRunId("");
      setComparisonResult(null);
      setComparisonPage(1);
      setPageResult(null);
      return;
    }
    let live = true;
    setBusyRuns(true);
    listCrawlRuns(session, siteId, runPageNumber).then((result) => {
      if (!live) return;
      setRuns(result.items);
      setRunTotalPages(result.totalPages);
      setRunTotalCount(result.totalCount);
      setSelectedRunId((old) =>
        result.items.some((run) => run.id === old) ? old : (result.items[0]?.id ?? "")
      );
      setComparisonToRunId((old) =>
        result.items.some((run) => run.id === old) ? old : (result.items[0]?.id ?? "")
      );
      setComparisonFromRunId((old) =>
        result.items.some((run) => run.id === old) ? old : (result.items[1]?.id ?? "")
      );
    }).catch((err) => {
      if (live) {
        setRuns([]);
        setRunTotalPages(0);
        setRunTotalCount(0);
        setToast(err instanceof Error ? err.message : "دریافت تاریخچه خزش ناموفق بود.");
      }
    }).finally(() => {
      if (live) setBusyRuns(false);
    });
    return () => { live = false; };
  }, [session?.accessToken, session?.activeTenantId, siteId, runPageNumber, refresh]);

  useEffect(() => {
    if (tab !== "overview") return;
    if (!session?.accessToken || !session.activeTenantId || !siteId || !selectedRunId) {
      setOverviewIssueSummary(null);
      setBusyOverviewIssues(false);
      return;
    }

    let live = true;
    setOverviewIssueSummary(null);
    setBusyOverviewIssues(true);
    listCrawlIssues(session, siteId, selectedRunId, 1).then((result) => {
      if (live) setOverviewIssueSummary(result.summary);
    }).catch((err) => {
      if (live) {
        setOverviewIssueSummary(null);
        setToast(err instanceof Error ? err.message : "دریافت خلاصه مشکلات سئو ناموفق بود.");
      }
    }).finally(() => {
      if (live) setBusyOverviewIssues(false);
    });

    return () => { live = false; };
  }, [tab, session?.accessToken, session?.activeTenantId, siteId, selectedRunId, refresh]);

  useEffect(() => {
    if (!session?.accessToken || !session.activeTenantId || !siteId) { setPageResult(null); return; }
    let live = true; setBusyPages(true);
    listPages(session, siteId, pageNumber, selectedRunId || undefined).then((data) => { if (live) setPageResult(data); })
      .catch((err) => { if (live) setToast(err instanceof Error ? err.message : "دریافت صفحات ناموفق بود."); })
      .finally(() => { if (live) setBusyPages(false); });
    return () => { live = false; };
  }, [session?.accessToken, session?.activeTenantId, siteId, selectedRunId, pageNumber, refresh]);

  useEffect(() => {
    if (tab !== "issues") return;
    if (!session?.accessToken || !session.activeTenantId || !siteId) {
      setIssueResult(null);
      setBusyIssues(false);
      return;
    }

    let live = true;
    setBusyIssues(true);
    const currentSession = session;
    const timer = window.setTimeout(() => {
      listCrawlIssues(
        currentSession,
        siteId,
        selectedRunId || undefined,
        issuePage,
        {
          severity: issueSeverity === "" ? undefined : Number(issueSeverity),
          category: issueCategory === "" ? undefined : Number(issueCategory),
          search: issueSearch
        }
      ).then((result) => {
        if (live) setIssueResult(result);
      }).catch((err) => {
        if (live) {
          setIssueResult(null);
          setToast(err instanceof Error ? err.message : "دریافت فهرست مشکلات سئو ناموفق بود.");
        }
      }).finally(() => {
        if (live) setBusyIssues(false);
      });
    }, 250);

    return () => {
      live = false;
      window.clearTimeout(timer);
    };
  }, [
    tab, session?.accessToken, session?.activeTenantId, siteId, selectedRunId,
    issuePage, issueSeverity, issueCategory, issueSearch, refresh
  ]);

  useEffect(() => {
    if (
      tab !== "comparison" ||
      !session?.accessToken ||
      !session.activeTenantId ||
      !siteId ||
      !comparisonFromRunId ||
      !comparisonToRunId ||
      comparisonFromRunId === comparisonToRunId ||
      !runs.some((run) => run.id === comparisonFromRunId) ||
      !runs.some((run) => run.id === comparisonToRunId)
    ) {
      setComparisonResult(null);
      setBusyComparison(false);
      return;
    }

    let live = true;
    setBusyComparison(true);
    compareCrawlRuns(
      session, siteId, comparisonFromRunId, comparisonToRunId, comparisonPage
    ).then((result) => {
      if (live) setComparisonResult(result);
    }).catch((err) => {
      if (live) {
        setComparisonResult(null);
        setToast(err instanceof Error ? err.message : "مقایسه اجراهای خزش ناموفق بود.");
      }
    }).finally(() => {
      if (live) setBusyComparison(false);
    });

    return () => { live = false; };
  }, [
    tab, session?.accessToken, session?.activeTenantId, siteId,
    comparisonFromRunId, comparisonToRunId, comparisonPage, runs, refresh
  ]);

  useEffect(() => {
    if (!toast) return;
    const timer = window.setTimeout(() => setToast(""), 3500);
    return () => window.clearTimeout(timer);
  }, [toast]);

  async function createWebsite(input: { name: string; url: string }) {
    if (!session) return;
    const site = await addSite(session, input);
    setSites((old) => [site, ...old]); setSiteId(site.id); setRunPageNumber(1); setSelectedRunId(""); setAddOpen(false); setTab("sites");
    setToast("وب‌سایت با موفقیت ثبت شد.");
  }
  async function requestCrawl(id: string) {
    if (!session) return;
    setBusyCrawl(id);
    try {
      const result = await crawlSite(session, id);
      if (result.crawlRunId) setSelectedRunId(result.crawlRunId);
      setPageNumber(1);
      setRunPageNumber(1);
      setToast(result.duplicate ? "درخواست خزش این سایت از قبل در صف قرار دارد." : "درخواست خزش ثبت شد و در صف پردازش قرار گرفت.");
      setRefresh((value) => value + 1);
    } catch (err) { setToast(err instanceof Error ? err.message : "ثبت درخواست خزش ناموفق بود."); }
    finally { setBusyCrawl(""); }
  }
  async function openPage(id: string) {
    if (!session || !siteId) return;
    setDetailBusy(true);
    try { setDetail(await pageDetail(session, siteId, id)); }
    catch (err) { setToast(err instanceof Error ? err.message : "دریافت جزئیات صفحه ناموفق بود."); }
    finally { setDetailBusy(false); }
  }

  if (!session) return <Login onSubmit={handleLogin} />;

  return <div className="layout">
    {mobileMenu && <button className="backdrop" onClick={() => setMobileMenu(false)} aria-label="بستن منو" />}
    <aside className={"sidebar " + (mobileMenu ? "open" : "")}>
      <div className="sidebar-brand"><div className="brand-mark"><Sparkles size={21} /></div><div><b>AI SEO</b><small>PLATFORM</small></div><button className="icon close-menu" onClick={() => setMobileMenu(false)}><X size={18} /></button></div>
      <span className="side-caption">فضای کاری</span>
      <div className="workspace"><div className="workspace-avatar">{tenant?.name.slice(0, 1) ?? "A"}</div><div><b>{tenant?.name ?? "فضای کاری"}</b><small>حساب مشتری</small></div><select className="tenant-switch" aria-label="انتخاب فضای کاری" value={session.activeTenantId} onChange={(event) => { setSiteId(""); setRunPageNumber(1); setSelectedRunId(""); setPageNumber(1); setPageResult(null); setAuth({ ...session, activeTenantId: event.target.value }); }}>{session.tenants.map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}</select></div>
      <span className="side-caption nav-label">منوی اصلی</span>
      <nav>{tabs.map((item) => { const Icon = item.icon; return <button key={item.id} className={"nav-item " + (tab === item.id ? "active" : "")} onClick={() => { setTab(item.id); setMobileMenu(false); }}><Icon size={18} /><span>{item.label}</span></button>; })}</nav>
      <div className="sidebar-bottom"><div className="help-card"><CircleHelp size={18} /><b>نیاز به راهنمایی دارید؟</b><p>برای راهنمایی درباره گزارش‌ها با پشتیبانی در ارتباط باشید.</p><small className="support-soon">بخش پشتیبانی به‌زودی فعال می‌شود</small></div><button className="profile" onClick={logout}><span>{session.user.displayName.slice(0, 1)}</span><div><b>{session.user.displayName}</b><small>{session.user.email}</small></div><LogOut size={16} /></button></div>
    </aside>

    <main className="main">
      <header className="topbar"><div className="top-title"><button className="icon mobile-trigger" onClick={() => setMobileMenu(true)}><Menu size={20} /></button><div><small>فضای کاری / پنل مشتری</small><h1>{titles[tab]}</h1></div></div><div className="top-user"><span className="online">فضای کاری مشتری</span><span className="avatar">{session.user.displayName.slice(0, 1)}</span><b>{session.user.displayName}</b></div></header>
      <div className="content">
        {error && <div className="notice"><AlertCircle size={16} />{error}<button onClick={() => setRefresh((v) => v + 1)}>تلاش مجدد</button></div>}
        {tab === "overview" && <>
          <section className="welcome"><div><span className="kicker">داشبورد هوشمند سئو</span><h2>سلام {session.user.displayName}، خوش آمدید 👋</h2><p>وضعیت وب‌سایت‌ها و آخرین نتایج تحلیل سئو را از اینجا دنبال کنید.</p></div><button className="primary" onClick={() => setAddOpen(true)}><Plus size={17} /> افزودن وب‌سایت</button></section>
          {!sites.length && !busySites ? <section className="panel first-site"><div className="first-icon"><Globe2 size={36} /></div><div><span className="kicker">شروع کار</span><h3>اولین وب‌سایتت را ثبت کن</h3><p>آدرس سایت را وارد کن تا بتوانیم صفحات آن را بخزیم و گزارش سئوی داخلی را بسازیم.</p><button className="primary" onClick={() => setAddOpen(true)}><Plus size={16} /> ثبت اولین وب‌سایت</button></div></section> : <>
            <section className="metrics">
              <Metric icon={<Globe2 size={19} />} label="وب‌سایت‌های ثبت‌شده" value={sites.length.toLocaleString("fa-IR")} note="در فضای کاری شما" color="blue" />
              <Metric icon={<Activity size={19} />} label="صفحات ذخیره‌شده" value={(pageResult?.totalCount ?? 0).toLocaleString("fa-IR")} note={selectedSite?.name ?? "سایت انتخاب‌شده"} color="violet" />
              <Metric icon={<BarChart3 size={19} />} label="میانگین امتیاز صفحات" value={scoreText(average)} note={average == null ? "هنوز داده امتیازدهی نداریم" : "نتایج ذخیره‌شده دارای امتیاز در اجرای انتخاب‌شده"} color="green" />
              <Metric icon={<AlertCircle size={19} />} label="رخدادهای ثبت‌شده" value={overviewIssueSummary ? overviewIssueSummary.issueOccurrences.toLocaleString("fa-IR") : busyOverviewIssues ? "…" : "—"} note={overviewIssueSummary ? overviewIssueSummary.affectedPages.toLocaleString("fa-IR") + " صفحه درگیر · " + overviewIssueSummary.distinctIssueTypes.toLocaleString("fa-IR") + " نوع مشکل" : busyOverviewIssues ? "در حال دریافت آمار اجرا..." : selectedRunId ? "برای این اجرا داده‌ای ثبت نشده" : "هنوز اجرایی ثبت نشده"} color="orange" />
            </section>
            <section className="columns">
              <div className="panel">
                <div className="panel-head"><div><h3>وضعیت تحلیل سایت</h3><p>یک وب‌سایت را برای مشاهده گزارش انتخاب کنید.</p></div><BarChart3 size={20} /></div>
                <div className="select-row">
                  <select aria-label="انتخاب وب‌سایت" value={siteId} onChange={(e) => { setSiteId(e.target.value); setRunPageNumber(1); setSelectedRunId(""); setPageNumber(1); }}>
                    {sites.map((site) => <option key={site.id} value={site.id}>{site.name}</option>)}
                  </select>
                  {runs.length > 0 && <select aria-label="انتخاب اجرای خزش" value={selectedRunId} onChange={(e) => { setSelectedRunId(e.target.value); setPageNumber(1); }}>
                    {runs.map((run) => <option key={run.id} value={run.id}>{dateText(run.createdAt)} · {crawlRunStatusText(run.status)}</option>)}
                  </select>}
                  {selectedSite && <a href={selectedSite.canonicalUrl} target="_blank" rel="noreferrer">مشاهده سایت <ExternalLink size={13} /></a>}
                </div>
                <div className="score-summary"><div className="ring" style={{ background: "conic-gradient(#5b70ed " + (average ?? 0) + "%, #edf0f7 0)" }}><div><b>{scoreText(average)}</b><small>از ۱۰۰</small></div></div><div className="score-copy"><b>{average == null ? "هنوز امتیازی ثبت نشده" : average >= 80 ? "وضعیت کلی مناسب است" : average >= 60 ? "نیازمند بهبود" : "نیازمند بررسی جدی"}</b><p>این میانگین از نتایج ذخیره‌شده دارای امتیاز در اجرای انتخاب‌شده محاسبه شده است و امتیاز کل دامنه محسوب نمی‌شود.</p><div className="coverage"><span>پوشش ارزیابی میانگین</span><b>{coverage == null ? "—" : Math.round(coverage).toLocaleString("fa-IR") + "٪"}</b></div><div className="progress"><i style={{ width: (coverage ?? 0) + "%" }} /></div></div></div>
                <div className="panel-actions"><button className="primary" disabled={!selectedSite || busyCrawl === selectedSite.id} onClick={() => selectedSite && requestCrawl(selectedSite.id)}>{busyCrawl === selectedSite?.id ? <RefreshCw className="spin" size={15} /> : <Zap size={15} />} شروع خزش سایت</button><button className="link-button" onClick={() => setTab("pages")}>مشاهده صفحات <ArrowDownLeft size={15} /></button></div>
              </div>
              <div className="panel">
                <div className="panel-head"><div><h3>وب‌سایت‌های شما</h3><p>مدیریت سریع سایت‌های ثبت‌شده</p></div><button className="icon" onClick={() => setTab("sites")}><ArrowUpLeft size={17} /></button></div>
                {sites.slice(0, 4).map((site) => <button className="quick-site" key={site.id} onClick={() => { setSiteId(site.id); setRunPageNumber(1); setSelectedRunId(""); setPageNumber(1); }}><span className="site-symbol"><Globe2 size={17} /></span><span className="site-copy"><b>{site.name}</b><small>{site.normalizedDomain}</small></span><i className={"status " + site.status}>{statusText(site.status)}</i></button>)}
                <button className="all-link" onClick={() => setTab("sites")}>مدیریت همه وب‌سایت‌ها <ArrowDownLeft size={14} /></button>
              </div>
            </section>
            <section className="panel"><div className="panel-head"><div><h3>آخرین صفحات تحلیل‌شده</h3><p>آخرین نتایج ذخیره‌شده برای سایت انتخاب‌شده</p></div><button className="link-button" onClick={() => setTab("pages")}>همه صفحات <ArrowDownLeft size={14} /></button></div>{busyPages ? <div className="loading"><RefreshCw className="spin" /> در حال دریافت اطلاعات...</div> : pages.length ? <PageTable pages={pages.slice(0, 5)} open={openPage} /> : <Empty title="هنوز صفحه‌ای تحلیل نشده است" description="با شروع خزش، نتایج صفحات در این قسمت نمایش داده می‌شوند." />}</section>
          </>}
        </>}
        {tab === "sites" && <><section className="section-heading"><div><span className="kicker">مدیریت دارایی‌ها</span><h2>وب‌سایت‌های متصل</h2><p>سایت‌های فضای کاری خود را مدیریت و برای آن‌ها درخواست خزش ثبت کنید.</p></div><button className="primary" onClick={() => setAddOpen(true)}><Plus size={16} /> افزودن وب‌سایت</button></section>{busySites ? <div className="panel loading">در حال دریافت سایت‌ها...</div> : sites.length ? <div className="site-grid">{sites.map((site) => <article className="site-card" key={site.id}><div className="site-card-top"><span className="site-symbol large"><Globe2 size={20} /></span><i className={"status " + site.status}>{statusText(site.status)}</i></div><h3>{site.name}</h3><a href={site.canonicalUrl} target="_blank" rel="noreferrer" dir="ltr">{site.normalizedDomain} <ExternalLink size={12} /></a><div className="site-meta"><span>CMS</span><b>WordPress</b><span>تاریخ ثبت</span><b>{dateText(site.createdAt)}</b></div><div className="site-buttons"><button className="primary" disabled={busyCrawl === site.id} onClick={() => requestCrawl(site.id)}><Zap size={14} /> شروع خزش</button><button className="secondary" onClick={() => { setSiteId(site.id); setRunPageNumber(1); setSelectedRunId(""); setPageNumber(1); setTab("pages"); }}>مشاهده صفحات</button></div></article>)}</div> : <div className="panel"><Empty title="هنوز وب‌سایتی ثبت نکرده‌اید" description="با افزودن آدرس وب‌سایت، اولین تحلیل خود را شروع کنید." action={<button className="primary" onClick={() => setAddOpen(true)}><Plus size={15} /> افزودن سایت</button>} /></div>}</>}
        {tab === "pages" && <><section className="section-heading"><div><span className="kicker">گزارش خزش</span><h2>تحلیل صفحات</h2><p>اطلاعات استخراج‌شده و امتیاز سئوی صفحات را بررسی کنید.</p></div><div className="toolbar"><select value={siteId} onChange={(e) => { setSiteId(e.target.value); setRunPageNumber(1); setSelectedRunId(""); setPageNumber(1); }}><option value="">انتخاب وب‌سایت</option>{sites.map((site) => <option key={site.id} value={site.id}>{site.name}</option>)}</select><select aria-label="انتخاب اجرای خزش" value={selectedRunId} onChange={(e) => { setSelectedRunId(e.target.value); setPageNumber(1); }} disabled={!runs.length}><option value="">آخرین اجرا</option>{runs.map((run) => <option key={run.id} value={run.id}>{dateText(run.createdAt)} · {crawlRunStatusText(run.status)}</option>)}</select><button className="secondary" onClick={() => setRefresh((v) => v + 1)}><RefreshCw size={14} /> به‌روزرسانی</button></div></section><section className="panel"><div className="panel-head"><div><h3>فهرست صفحات</h3><p>{selectedRun ? "نتایج اجرای " + dateText(selectedRun.createdAt) : "آخرین نتایج ذخیره‌شده"} · {(pageResult?.totalCount ?? 0).toLocaleString("fa-IR")} صفحه</p></div></div>{!siteId ? <Empty title="ابتدا یک وب‌سایت انتخاب کنید" description="برای مشاهده نتایج، از فهرست بالا یک سایت را انتخاب کنید." /> : busyPages ? <div className="loading"><RefreshCw className="spin" /> در حال دریافت صفحات...</div> : pages.length ? <><PageTable pages={pages} open={openPage} /><div className="pagination" dir="rtl"><span>صفحه {pageNumber.toLocaleString("fa-IR")} از {(pageResult?.totalPages ?? 1).toLocaleString("fa-IR")} · {(pageResult?.totalCount ?? 0).toLocaleString("fa-IR")} نتیجه</span><div><button className="secondary" disabled={pageNumber <= 1 || busyPages} onClick={() => setPageNumber((value) => Math.max(1, value - 1))}>قبلی</button><button className="secondary" disabled={pageNumber >= (pageResult?.totalPages ?? 1) || busyPages} onClick={() => setPageNumber((value) => Math.min(pageResult?.totalPages ?? value, value + 1))}>بعدی</button></div></div></> : <Empty title="نتیجه‌ای برای نمایش وجود ندارد" description="هنوز صفحه‌ای برای این سایت ذخیره نشده است. خزش سایت را از بخش وب‌سایت‌ها شروع کنید." />}</section></>}

        {tab === "history" && <>
          <section className="section-heading">
            <div>
              <span className="kicker">پایش اجراها</span>
              <h2>تاریخچه خزش وب‌سایت</h2>
              <p>هر اجرا گزارش مستقل خود را دارد و نتایج اجراهای قبلی حفظ می‌شوند.</p>
            </div>
            <div className="toolbar">
              <select value={siteId} onChange={(e) => { setSiteId(e.target.value); setRunPageNumber(1); setSelectedRunId(""); setPageNumber(1); }}>
                <option value="">انتخاب وب‌سایت</option>
                {sites.map((site) => <option key={site.id} value={site.id}>{site.name}</option>)}
              </select>
              {selectedSite && <button className="primary" disabled={busyCrawl === selectedSite.id} onClick={() => requestCrawl(selectedSite.id)}>
                <Zap size={14} /> شروع خزش جدید
              </button>}
            </div>
          </section>
          <section className="panel">
            <div className="panel-head">
              <div><h3>اجراهای ثبت‌شده</h3><p>{runTotalCount.toLocaleString("fa-IR")} اجرا برای سایت انتخاب‌شده</p></div>
              <button className="secondary" onClick={() => setRefresh((value) => value + 1)}><RefreshCw size={14} /> به‌روزرسانی</button>
            </div>
            {!siteId ? <Empty title="ابتدا یک وب‌سایت انتخاب کنید" description="برای مشاهده تاریخچه، از فهرست بالا یک سایت را انتخاب کنید." /> :
              busyRuns ? <div className="loading"><RefreshCw className="spin" /> در حال دریافت تاریخچه...</div> :
              runs.length ? <>
                <div className="table-scroll">
                  <table className="run-history">
                    <thead><tr><th>زمان اجرا</th><th>وضعیت</th><th>صفحات</th><th>موفق</th><th>ناموفق</th><th>میانگین امتیاز</th><th></th></tr></thead>
                    <tbody>{runs.map((run) => <tr key={run.id}>
                      <td>{dateText(run.createdAt)}</td>
                      <td><span className={"run-status " + run.status}>{crawlRunStatusText(run.status)}</span></td>
                      <td>{run.totalPages.toLocaleString("fa-IR")}</td>
                      <td>{run.successfulPages.toLocaleString("fa-IR")}</td>
                      <td>{run.failedPages.toLocaleString("fa-IR")}</td>
                      <td><Score value={run.averageSeoScore} /></td>
                      <td><button className="link-button" onClick={() => { setSelectedRunId(run.id); setPageNumber(1); setTab("pages"); }}>مشاهده صفحات</button></td>
                    </tr>)}</tbody>
                  </table>
                </div>
                <div className="pagination" dir="rtl">
                  <span>صفحه {runPageNumber.toLocaleString("fa-IR")} از {runTotalPages.toLocaleString("fa-IR")} · {runTotalCount.toLocaleString("fa-IR")} اجرا</span>
                  <div>
                    <button className="secondary" disabled={runPageNumber <= 1 || busyRuns} onClick={() => setRunPageNumber((value) => Math.max(1, value - 1))}>قبلی</button>
                    <button className="secondary" disabled={runPageNumber >= runTotalPages || busyRuns} onClick={() => setRunPageNumber((value) => Math.min(runTotalPages, value + 1))}>بعدی</button>
                  </div>
                </div>
              </> : <Empty title="هنوز اجرایی ثبت نشده است" description="با شروع خزش، هر اجرا و نتایج آن در این بخش نگهداری می‌شود." />}
          </section>
        </>}

        {tab === "comparison" && <>
          <section className="section-heading">
            <div>
              <span className="kicker">تحلیل روند</span>
              <h2>مقایسه اجراهای خزش</h2>
              <p>تغییر امتیاز و وضعیت صفحات را بین دو اجرای مستقل بررسی کنید.</p>
            </div>
            <div className="toolbar">
              <select value={siteId} onChange={(e) => { setSiteId(e.target.value); setRunPageNumber(1); setSelectedRunId(""); setPageNumber(1); }}>
                <option value="">انتخاب وب‌سایت</option>
                {sites.map((site) => <option key={site.id} value={site.id}>{site.name}</option>)}
              </select>
              <button className="secondary" onClick={() => setRefresh((value) => value + 1)}><RefreshCw size={14} /> به‌روزرسانی</button>
            </div>
          </section>

          <section className="panel">
            <div className="panel-head">
              <div><h3>انتخاب اجراها</h3><p>اجرای مبنا را با اجرای مورد مقایسه انتخاب کنید.</p></div>
            </div>
            {!siteId ? <Empty title="ابتدا یک وب‌سایت انتخاب کنید" description="برای مقایسه، یک سایت دارای حداقل دو اجرای خزش انتخاب کنید." /> :
              busyRuns ? <div className="loading"><RefreshCw className="spin" /> در حال دریافت تاریخچه...</div> :
              runs.length < 2 ? <Empty title="برای مقایسه، دو اجرا لازم است" description="پس از ثبت و تکمیل اجرای بعدی خزش، امکان مقایسه نتایج فراهم می‌شود." /> :
              <div className="comparison-selectors">
                <label>اجرای مبنا
                  <select value={comparisonFromRunId} onChange={(e) => { setComparisonFromRunId(e.target.value); setComparisonPage(1); }}>
                    {runs.map((run) => <option key={run.id} value={run.id}>{dateText(run.createdAt)} · {crawlRunStatusText(run.status)}</option>)}
                  </select>
                </label>
                <ArrowLeftRight className="comparison-direction" size={20} />
                <label>اجرای مورد مقایسه
                  <select value={comparisonToRunId} onChange={(e) => { setComparisonToRunId(e.target.value); setComparisonPage(1); }}>
                    {runs.map((run) => <option key={run.id} value={run.id}>{dateText(run.createdAt)} · {crawlRunStatusText(run.status)}</option>)}
                  </select>
                </label>
              </div>}
            {comparisonFromRunId && comparisonFromRunId === comparisonToRunId && runs.length > 1 &&
              <div className="notice"><AlertCircle size={15} /> برای مقایسه باید دو اجرای متفاوت انتخاب کنید.</div>}
          </section>

          {siteId && runs.length >= 2 && comparisonFromRunId !== comparisonToRunId && (
            busyComparison ? <section className="panel loading"><RefreshCw className="spin" /> در حال محاسبه تفاوت اجراها...</section> :
            comparisonResult ? <>
              <section className="comparison-metrics">
                <article className="comparison-card">
                  <span>میانگین امتیاز مبنا</span>
                  <strong>{scoreText(comparisonResult.summary.fromAverageSeoScore)}</strong>
                  <small>{dateText(runs.find((run) => run.id === comparisonFromRunId)?.createdAt)}</small>
                </article>
                <article className="comparison-card">
                  <span>میانگین امتیاز اجرای جدید</span>
                  <strong>{scoreText(comparisonResult.summary.toAverageSeoScore)}</strong>
                  <small>{dateText(runs.find((run) => run.id === comparisonToRunId)?.createdAt)}</small>
                </article>
                <article className="comparison-card">
                  <span>تغییر میانگین امتیاز</span>
                  <strong className={scoreDeltaClass(comparisonResult.summary.averageSeoScoreDelta)}>{scoreDeltaText(comparisonResult.summary.averageSeoScoreDelta)}</strong>
                  <small>اختلاف امتیاز از ۱۰۰</small>
                </article>
                <article className="comparison-card">
                  <span>تغییر پوشش ارزیابی</span>
                  <strong className={scoreDeltaClass(
                    comparisonResult.summary.fromAverageCoveragePercent == null || comparisonResult.summary.toAverageCoveragePercent == null
                      ? null
                      : comparisonResult.summary.toAverageCoveragePercent - comparisonResult.summary.fromAverageCoveragePercent
                  )}>
                    {comparisonResult.summary.fromAverageCoveragePercent == null || comparisonResult.summary.toAverageCoveragePercent == null
                      ? "—"
                      : scoreDeltaText(comparisonResult.summary.toAverageCoveragePercent - comparisonResult.summary.fromAverageCoveragePercent) + "٪"}
                  </strong>
                  <small>اختلاف میانگین پوشش ارزیابی</small>
                </article>
              </section>

              <section className="comparison-stats">
                {[
                  { label: "صفحات مشترک", value: comparisonResult.summary.matchedPages, kind: "neutral" },
                  { label: "بهبود یافته", value: comparisonResult.summary.improvedPages, kind: "positive" },
                  { label: "افت امتیاز", value: comparisonResult.summary.declinedPages, kind: "negative" },
                  { label: "بدون تغییر", value: comparisonResult.summary.unchangedPages, kind: "neutral" },
                  { label: "فقط در اجرای جدید", value: comparisonResult.summary.newPages, kind: "positive" },
                  { label: "فقط در اجرای مبنا", value: comparisonResult.summary.removedPages, kind: "negative" },
                  { label: "فاقد امتیاز مقایسه‌پذیر", value: comparisonResult.summary.unscoredPages, kind: "neutral" }
                ].map((item) => <div className="comparison-stat" key={item.label}>
                  <span>{item.label}</span><b className={item.kind}>{item.value.toLocaleString("fa-IR")}</b>
                </div>)}
              </section>

              <section className="panel">
                <div className="panel-head">
                  <div>
                    <h3>تغییر مشکلات سئو</h3>
                    <p>مقایسه مشکلات در صفحاتی که در هر دو اجرا بررسی شده‌اند</p>
                  </div>
                  <span className="count">{comparisonResult.issueChanges.length.toLocaleString("fa-IR")} نوع مشکل</span>
                </div>
                {comparisonResult.issueChanges.length ? <div className="table-scroll">
                  <table className="comparison-table issue-comparison-table">
                    <thead><tr><th>مشکل</th><th>شدت</th><th>صفحات مبنا</th><th>صفحات جدید</th><th>رخدادهای جدید / رفع‌شده</th><th>وضعیت</th></tr></thead>
                    <tbody>{comparisonResult.issueChanges.map((issue) => <tr key={issue.code}>
                      <td><div className="comparison-page">
                        <b>{issue.message}</b>
                        <small>{issue.code} · {categoryText(issue.category)}</small>
                        <small>{issue.recommendation}</small>
                        {issue.evidence && <small>شواهد: {issue.evidence}</small>}
                      </div></td>
                      <td><span className={"issue-severity " + severityClass(issue.severity)}>{severityText(issue.severity)}</span></td>
                      <td>{issue.fromAffectedPages.toLocaleString("fa-IR")}</td>
                      <td>{issue.toAffectedPages.toLocaleString("fa-IR")}</td>
                      <td><div className="issue-occurrence-delta">
                        <span className="positive">+{issue.addedPageOccurrences.toLocaleString("fa-IR")}</span>
                        <span className="negative">−{issue.resolvedPageOccurrences.toLocaleString("fa-IR")}</span>
                      </div></td>
                      <td><span className={"comparison-change " + issue.changeType}>{issueChangeText(issue.changeType)}</span></td>
                    </tr>)}</tbody>
                  </table>
                </div> : <Empty title="مشکلی در نتایج این دو اجرا ثبت نشده است" description="مشکلات سئوی هر صفحه در زمان خزش ذخیره می‌شوند و در این بخش با یکدیگر مقایسه خواهند شد." />}
              </section>

              <section className="panel">
                <div className="panel-head">
                  <div><h3>تغییرات صفحات</h3><p>{comparisonResult.totalCount.toLocaleString("fa-IR")} صفحه در مجموع دو اجرا</p></div>
                </div>
                {comparisonResult.items.length ? <>
                  <div className="table-scroll">
                    <table className="comparison-table">
                      <thead><tr><th>صفحه</th><th>امتیاز مبنا</th><th>امتیاز جدید</th><th>تغییر امتیاز</th><th>نتیجه</th></tr></thead>
                      <tbody>{comparisonResult.items.map((item) => <tr key={item.normalizedUrl}>
                        <td><div className="comparison-page"><b>{item.toTitle || item.fromTitle || "بدون عنوان"}</b><small dir="ltr">{item.toUrl || item.fromUrl || item.normalizedUrl}</small></div></td>
                        <td><Score value={item.fromSeoScore} /></td>
                        <td><Score value={item.toSeoScore} /></td>
                        <td><span className={"comparison-delta " + scoreDeltaClass(item.scoreDelta)}>{scoreDeltaText(item.scoreDelta)}</span></td>
                        <td><span className={"comparison-change " + item.changeType}>{comparisonChangeText(item.changeType)}</span></td>
                      </tr>)}</tbody>
                    </table>
                  </div>
                  <div className="pagination" dir="rtl">
                    <span>صفحه {comparisonPage.toLocaleString("fa-IR")} از {comparisonResult.totalPages.toLocaleString("fa-IR")} · {comparisonResult.totalCount.toLocaleString("fa-IR")} نتیجه</span>
                    <div>
                      <button className="secondary" disabled={comparisonPage <= 1 || busyComparison} onClick={() => setComparisonPage((value) => Math.max(1, value - 1))}>قبلی</button>
                      <button className="secondary" disabled={comparisonPage >= comparisonResult.totalPages || busyComparison} onClick={() => setComparisonPage((value) => Math.min(comparisonResult.totalPages, value + 1))}>بعدی</button>
                    </div>
                  </div>
                </> : <Empty title="صفحه قابل مقایسه‌ای وجود ندارد" description="برای این دو اجرا نتیجه صفحه‌ای ذخیره نشده است." />}
              </section>
            </> : <section className="panel"><Empty title="نتیجه مقایسه در دسترس نیست" description="اجرای دیگری را انتخاب یا دوباره تلاش کنید." /></section>
          )}
        </>}

        {tab === "issues" && <>
          <section className="section-heading">
            <div>
              <span className="kicker">فهرست سراسری مشکلات</span>
              <h2>مشکلات و گزارش‌های سئو</h2>
              <p>{selectedRun ? "نتایج اجرای " + dateText(selectedRun.createdAt) : "مشکلات اجرای انتخاب‌شده را در تمام صفحات سایت بررسی کنید."} · مستقل از صفحه‌بندی فهرست صفحات</p>
            </div>
            <div className="toolbar">
              <select aria-label="انتخاب وب‌سایت" value={siteId} onChange={(event) => { setSiteId(event.target.value); setRunPageNumber(1); setSelectedRunId(""); setPageNumber(1); setIssuePage(1); }}>
                <option value="">انتخاب وب‌سایت</option>
                {sites.map((site) => <option key={site.id} value={site.id}>{site.name}</option>)}
              </select>
              <select aria-label="انتخاب اجرای خزش" value={selectedRunId} onChange={(event) => { setSelectedRunId(event.target.value); setIssuePage(1); }} disabled={!runs.length}>
                <option value="">آخرین اجرا</option>
                {runs.map((run) => <option key={run.id} value={run.id}>{dateText(run.createdAt)} · {crawlRunStatusText(run.status)}</option>)}
              </select>
              <button className="secondary" onClick={() => setRefresh((value) => value + 1)}><RefreshCw size={14} /> به‌روزرسانی</button>
            </div>
          </section>
          <div className="issue-filters" dir="rtl">
            <input
              type="search"
              aria-label="جست‌وجوی مشکلات"
              placeholder="جست‌وجو در کد، توضیحات، پیشنهاد یا نشانی صفحه"
              value={issueSearch}
              onChange={(event) => { setIssueSearch(event.target.value); setIssuePage(1); }}
            />
            <select aria-label="فیلتر شدت مشکل" value={issueSeverity} onChange={(event) => { setIssueSeverity(event.target.value); setIssuePage(1); }}>
              <option value="">همه شدت‌ها</option>
              <option value="4">بحرانی</option>
              <option value="3">زیاد</option>
              <option value="2">متوسط</option>
              <option value="1">کم</option>
              <option value="0">اطلاعاتی</option>
            </select>
            <select aria-label="فیلتر دسته مشکل" value={issueCategory} onChange={(event) => { setIssueCategory(event.target.value); setIssuePage(1); }}>
              <option value="">همه دسته‌ها</option>
              <option value="0">فنی</option>
              <option value="1">متادیتا</option>
              <option value="2">کیفیت محتوا</option>
              <option value="3">سرفصل‌ها</option>
              <option value="4">تصاویر</option>
              <option value="5">لینک‌ها</option>
            </select>
          </div>
          <div className="issue-summary">
            <div><span>رخدادهای مشکل</span><b>{(issueResult?.summary.issueOccurrences ?? 0).toLocaleString("fa-IR")}</b></div>
            <div><span>انواع مشکل</span><b>{(issueResult?.summary.distinctIssueTypes ?? 0).toLocaleString("fa-IR")}</b></div>
            <div><span>صفحات درگیر</span><b>{(issueResult?.summary.affectedPages ?? 0).toLocaleString("fa-IR")}</b></div>
          </div>
          <section className="panel">
            <div className="panel-head">
              <div><h3>رخدادهای ثبت‌شده</h3><p>{(issueResult?.totalCount ?? 0).toLocaleString("fa-IR")} نتیجه برای اجرای انتخاب‌شده</p></div>
              {(issueSearch || issueSeverity || issueCategory) && <button className="link-button" onClick={() => { setIssueSearch(""); setIssueSeverity(""); setIssueCategory(""); setIssuePage(1); }}>پاک‌کردن فیلترها</button>}
            </div>
            {!siteId ? <Empty title="ابتدا یک وب‌سایت انتخاب کنید" description="برای مشاهده مشکلات، یک وب‌سایت را از فهرست بالا انتخاب کنید." /> :
              busyIssues ? <div className="loading"><RefreshCw className="spin" /> در حال دریافت فهرست مشکلات...</div> :
              issueResult?.items.length ? <>
                {issueResult.items.map((issue) => <article className="issue" key={issue.pageResultId + ":" + issue.code}>
                  <span className={"issue-icon " + severityClass(issue.severity)}><AlertCircle size={17} /></span>
                  <div>
                    <div className="issue-title">
                      <b>{issue.message}</b>
                      <i className={severityClass(issue.severity)}>{severityText(issue.severity)}</i>
                    </div>
                    <p>{issue.recommendation}</p>
                    <small>کد: {issue.code} · دسته: {categoryText(issue.category)} · تاریخ خزش: {dateText(issue.crawledAt)}</small>
                    <button className="page-link issue-page-link" onClick={() => openPage(issue.pageResultId)}>
                      <b>{issue.title || "بدون عنوان"}</b>
                      <small dir="ltr">{issue.finalUrl || issue.requestedUrl}</small>
                    </button>
                    {issue.evidence && <small>شواهد: {issue.evidence}</small>}
                  </div>
                </article>)}
                <div className="pagination" dir="rtl">
                  <span>صفحه {issuePage.toLocaleString("fa-IR")} از {(issueResult.totalPages || 1).toLocaleString("fa-IR")} · {issueResult.totalCount.toLocaleString("fa-IR")} رخداد</span>
                  <div>
                    <button className="secondary" disabled={issuePage <= 1 || busyIssues} onClick={() => setIssuePage((value) => Math.max(1, value - 1))}>قبلی</button>
                    <button className="secondary" disabled={issuePage >= issueResult.totalPages || busyIssues} onClick={() => setIssuePage((value) => Math.min(issueResult.totalPages, value + 1))}>بعدی</button>
                  </div>
                </div>
              </> : <Empty title="مشکلی با این فیلترها پیدا نشد" description="فیلتر شدت، دسته یا عبارت جست‌وجو را تغییر دهید. اگر اجرای خزش هنوز نتیجه‌ای ندارد، ابتدا یک خزش جدید اجرا کنید." />}
          </section>
          <p className="disclaimer">
            <CircleHelp size={14} />
            فهرست مشکلات از تمام نتایج ذخیره‌شده اجرای انتخاب‌شده ساخته می‌شود. گزارش‌های اطلاعاتی نیز در کنار موارد قابل اقدام قابل مشاهده و فیلتر هستند.
          </p>
        </>}
        {tab === "settings" && <><section className="section-heading"><div><span className="kicker">حساب کاربری</span><h2>تنظیمات فضای کاری</h2><p>اطلاعات حساب و فضای کاری فعال را مشاهده کنید.</p></div></section><div className="settings-grid"><section className="panel"><div className="panel-head"><div><h3>اطلاعات حساب</h3><p>مشخصات کاربر واردشده</p></div><ShieldCheck size={20} /></div><div className="setting"><span>نام نمایشی</span><b>{session.user.displayName}</b></div><div className="setting"><span>ایمیل</span><b dir="ltr">{session.user.email}</b></div><div className="setting"><span>شناسه کاربر</span><code dir="ltr">{session.user.id}</code></div></section><section className="panel"><div className="panel-head"><div><h3>فضای کاری فعال</h3><p>محدوده دسترسی فعلی</p></div><Globe2 size={20} /></div><div className="setting"><span>نام فضای کاری</span><b>{tenant?.name ?? "—"}</b></div><div className="setting"><span>نقش کاربر</span><b>{tenant?.role ?? "—"}</b></div><div className="setting"><span>تعداد فضاهای کاری</span><b>{session.tenants.length.toLocaleString("fa-IR")}</b></div></section></div><section className="panel logout-panel"><div><b>خروج از حساب</b><p>برای پایان‌دادن به نشست فعلی از حساب کاربری خارج شوید.</p></div><button className="danger" onClick={logout}><LogOut size={15} /> خروج از حساب</button></section><p className="disclaimer"><ShieldCheck size={14} /> توکن در این نسخه در localStorage نگهداری می‌شود. پیش از عرضه عمومی باید سیاست نشست و Refresh Token تکمیل شود.</p></>}
      </div>
      <footer className="footer"><span>AI SEO Platform</span><span>نسخه اولیه · داده‌ها بر اساس آخرین نتایج ذخیره‌شده هستند</span></footer>
    </main>
    {addOpen && <AddSiteModal close={() => setAddOpen(false)} submit={createWebsite} />}
    {detail && <DetailModal data={detail} close={() => setDetail(null)} />}
    {detailBusy && <div className="modal-back"><div className="loading-card"><RefreshCw className="spin" /> در حال دریافت جزئیات صفحه...</div></div>}
    {toast && <div className="toast"><Check size={16} />{toast}</div>}
  </div>;
}

function AddSiteModal({ close, submit }: { close: () => void; submit: (input: { name: string; url: string }) => Promise<void> }) {
  const [name, setName] = useState("");
  const [url, setUrl] = useState("https://");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function onSubmit(event: FormEvent) {
    event.preventDefault(); setBusy(true); setError("");
    try { await submit({ name, url }); }
    catch (err) { setError(err instanceof Error ? err.message : "ثبت سایت ناموفق بود."); }
    finally { setBusy(false); }
  }
  return <div className="modal-back" onMouseDown={(e) => { if (e.target === e.currentTarget) close(); }}><form className="modal" onSubmit={onSubmit}><div className="modal-head"><div><span className="kicker">وب‌سایت جدید</span><h3>افزودن وب‌سایت</h3></div><button type="button" className="icon" onClick={close}><X size={18} /></button></div><p>در حال حاضر ثبت سایت‌های WordPress پشتیبانی می‌شود.</p><label>نام وب‌سایت</label><input value={name} onChange={(e) => setName(e.target.value)} required minLength={2} maxLength={180} placeholder="مثلاً فروشگاه من" /><label>آدرس وب‌سایت</label><input value={url} onChange={(e) => setUrl(e.target.value)} dir="ltr" required type="url" placeholder="https://example.com" /><div className="modal-note"><ShieldCheck size={15} /> ثبت آدرس به معنی نصب یا احراز هویت افزونه WordPress نیست. اتصال افزونه در مرحله بعد اضافه می‌شود.</div>{error && <div className="error"><AlertCircle size={15} />{error}</div>}<div className="modal-actions"><button type="button" className="secondary" onClick={close}>انصراف</button><button className="primary" disabled={busy}>{busy ? <RefreshCw className="spin" size={15} /> : <Plus size={15} />}{busy ? "در حال ثبت..." : "ثبت وب‌سایت"}</button></div></form></div>;
}

function DetailModal({ data, close }: { data: PageDetail; close: () => void }) {
  const categories = data.seoScoreDetails?.categories ?? [];
  const pageIssues = data.seoScoreDetails?.issues ?? [];
  const headings = data.headings?.items ?? [];
  const links = data.links?.items ?? [];
  const images = data.images?.items ?? [];
  const alternateLanguages = data.alternateLanguages?.items ?? [];
  const structuredData = data.structuredData?.items ?? [];

  return <div className="modal-back" onMouseDown={(e) => { if (e.target === e.currentTarget) close(); }}>
    <div className="modal detail-modal">
      <div className="modal-head">
        <div><span className="kicker">گزارش صفحه</span><h3>{data.title || "بدون عنوان"}</h3></div>
        <button className="icon" onClick={close}><X size={18} /></button>
      </div>
      <a className="detail-url" href={data.finalUrl} target="_blank" rel="noreferrer" dir="ltr">{data.finalUrl} <ExternalLink size={13} /></a>
      <div className="detail-metrics">
        <div><b>{scoreText(data.seoScore)}</b><small>امتیاز از ۱۰۰</small></div>
        <div><b>{data.seoCoveragePercent.toLocaleString("fa-IR")}٪</b><small>پوشش ارزیابی</small></div>
        <div><b>{data.wordCount.toLocaleString("fa-IR")}</b><small>تعداد کلمات</small></div>
        <div><b>{data.httpStatus ?? "—"}</b><small>کد پاسخ</small></div>
      </div>

      <h4>اطلاعات صفحه</h4>
      <div className="detail-fields">
        <div><small>توضیحات متا</small><p>{data.metaDescription || "ثبت نشده"}</p></div>
        <div><small>Canonical</small><p dir="ltr">{data.canonicalUrl || "ثبت نشده"}</p></div>
        <div><small>زبان</small><p>{data.language || "—"}</p></div>
        <div><small>Robots</small><p>{data.robots || "—"}</p></div>
        <div><small>نوع محتوا</small><p>{data.contentType || "—"}</p></div>
        <div><small>URL درخواست‌شده</small><p dir="ltr">{data.requestedUrl}</p></div>
      </div>

      {categories.length > 0 && <>
        <h4>امتیاز دسته‌بندی‌های سئو</h4>
        <div className="detail-categories">
          {categories.map((category, index) => <div className="detail-category" key={String(category.category) + index}>
            <span>{categoryText(category.category)}</span>
            <b>{scoreText(category.score)}</b>
            <small>پوشش {category.coveragePercent.toLocaleString("fa-IR")}٪ · {category.applicableRules.toLocaleString("fa-IR")} از {category.totalScoringRules.toLocaleString("fa-IR")} قانون</small>
          </div>)}
        </div>
      </>}

      {pageIssues.length > 0 && <>
        <h4>مشکلات و نکات اطلاعاتی ({pageIssues.length.toLocaleString("fa-IR")})</h4>
        <div className="detail-collection">
          {pageIssues.map((issue, index) => <article className="issue" key={issue.code + index}>
            <span className={"issue-icon " + severityClass(issue.severity)}><AlertCircle size={16} /></span>
            <div><div className="issue-title"><b>{issue.message}</b><i className={severityClass(issue.severity)}>{severityText(issue.severity)}</i></div>
              <p>{issue.recommendation}</p>
              {issue.evidence && <small>شواهد: {issue.evidence}</small>}
            </div>
          </article>)}
        </div>
      </>}

      <h4>سرفصل‌های صفحه ({(data.headings?.totalCount ?? 0).toLocaleString("fa-IR")})</h4>
      {headings.length ? <div className="detail-collection">
        {headings.map((heading, index) => <div className="detail-row" key={heading.level + index}>
          <b>{heading.level}</b><span>{heading.text || "بدون متن"}</span>
        </div>)}
        {(data.headings?.totalCount ?? 0) > headings.length && <small className="detail-limit">۱۰۰ مورد نخست نمایش داده شده است.</small>}
      </div> : <p className="detail-empty">سرفصلی برای این صفحه ثبت نشده است.</p>}

      <h4>تصاویر ({(data.images?.totalCount ?? 0).toLocaleString("fa-IR")})</h4>
      {images.length ? <div className="detail-collection">
        {images.map((image, index) => {
          const hasAltText = image.altText.trim().length > 0;
          const altClass = !image.hasAltAttribute ? "alt-missing" : hasAltText ? "alt-ok" : "alt-empty";
          const altLabel = !image.hasAltAttribute ? "Alt ندارد" : hasAltText ? "Alt دارد" : "Alt خالی";
          const altDescription = hasAltText
            ? image.altText
            : image.hasAltAttribute
              ? 'alt="" · برای تصویر تزئینی معتبر است'
              : "ویژگی alt در HTML تعریف نشده است";

          return <div className="detail-row detail-image" key={image.url + index}>
            <span className={altClass}>{altLabel}</span>
            <div><b>{altDescription}</b><a href={image.url} target="_blank" rel="noreferrer" dir="ltr">{image.url}</a></div>
          </div>;
        })}
        {(data.images?.totalCount ?? 0) > images.length && <small className="detail-limit">۱۰۰ مورد نخست نمایش داده شده است.</small>}
      </div> : <p className="detail-empty">تصویری برای این صفحه ثبت نشده است.</p>}

      <h4>لینک‌ها ({(data.links?.totalCount ?? 0).toLocaleString("fa-IR")})</h4>
      {links.length ? <div className="detail-collection">
        {links.map((link, index) => <div className="detail-row detail-link" key={link.url + index}>
          <span>{link.isInternal ? "داخلی" : "خارجی"}{link.isNoFollow ? " · Nofollow" : ""}</span>
          <div><b>{link.anchorText || "بدون متن لنگر"}</b><a href={link.url} target="_blank" rel="noreferrer" dir="ltr">{link.url}</a></div>
        </div>)}
        {(data.links?.totalCount ?? 0) > links.length && <small className="detail-limit">۱۰۰ مورد نخست نمایش داده شده است.</small>}
      </div> : <p className="detail-empty">لینکی برای این صفحه ثبت نشده است.</p>}

      {alternateLanguages.length > 0 && <>
        <h4>زبان‌های جایگزین ({(data.alternateLanguages?.totalCount ?? 0).toLocaleString("fa-IR")})</h4>
        <div className="detail-collection">
          {alternateLanguages.map((item, index) => <div className="detail-row" key={item.language + item.url + index}>
            <b>{item.language}</b><a href={item.url} target="_blank" rel="noreferrer" dir="ltr">{item.url}</a>
          </div>)}
        </div>
      </>}

      {structuredData.length > 0 && <>
        <h4>داده‌های ساختاریافته ({(data.structuredData?.totalCount ?? 0).toLocaleString("fa-IR")})</h4>
        <div className="detail-collection">
          {structuredData.map((item, index) => <details className="structured-item" key={index}>
            <summary>{item.types.length ? item.types.join("، ") : "نوع نامشخص"}</summary>
            <pre dir="ltr">{JSON.stringify(item.jsonLd, null, 2)}</pre>
          </details>)}
        </div>
      </>}

      <small className="detail-foot">نسخه موتور امتیازدهی: {data.seoScoringVersion || "—"} · زمان خزش: {dateText(data.crawledAt)}</small>
    </div>
  </div>;
}