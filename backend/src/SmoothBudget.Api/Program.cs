using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Auth;
using SmoothBudget.Api.Budget;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using SmoothBudget.Api.Data;
using SmoothBudget.Api.Hosting;
using SmoothBudget.Api.Home;
using SmoothBudget.Api.Import;
using SmoothBudget.Api.Plaid;
using SmoothBudget.Core.Security;
using SmoothBudget.Api.Seeding;
using SmoothBudget.Api.Transactions;
using SmoothBudget.Api.Accounts;

// Local development reads secrets from the git-ignored .env at the repo root. In CI and hosting,
// real environment variables are used instead and no .env file exists.
DotNetEnv.Env.TraversePath().NoClobber().Load();

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

var connectionString = SmoothBudget.Api.Hosting.HostingSetup.ConnectionString(config.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Set ConnectionStrings__Default (see .env.example)."));
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));

// Login cookies are signed with keys kept in the database, so a redeploy doesn't sign you out.
builder.Services.AddDataProtection().SetApplicationName("SmoothBudget").PersistKeysToDbContext<AppDbContext>();

// Behind a host's TLS proxy (Render): trust its X-Forwarded-Proto/For so cookies are Secure and rate limits see your IP.
var behindProxy = config.GetValue("Hosting:BehindProxy", false);
if (behindProxy)
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear(); // the proxy's address isn't fixed; only its last hop is trusted (ForwardLimit 1)
        o.KnownProxies.Clear();
    });

builder.Services.AddSingleton(TimeProvider.System);

builder.Services
    .AddIdentity<AppUser, IdentityRole<Guid>>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = 10;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<HouseholdClaimsFactory>();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "sb_auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromDays(30);
    o.SlidingExpiration = true;
    // This is a JSON API: answer 401/403 instead of redirecting to a login page.
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();

var authPermitPerMinute = config.GetValue("RateLimits:AuthPermitPerMinute", 10);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AuthEndpoints.RateLimitPolicy, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = authPermitPerMinute, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddScoped<CurrentMonthLoader>();
builder.Services.AddScoped<HomeSummaryService>();
builder.Services.AddScoped<SmoothBudget.Api.Shared.SharedService>();
builder.Services.AddScoped<BudgetSummaryService>();
builder.Services.AddScoped<BudgetMonthService>();
builder.Services.AddScoped<BudgetGeneratorService>();
builder.Services.AddScoped<DemoSeeder>();
builder.Services.AddScoped<TransferDetectionService>();
builder.Services.AddScoped<ImportService>();
builder.Services.AddScoped<CategorizationService>();
builder.Services.AddScoped<SmoothBudget.Api.Transactions.LateContributionService>();
builder.Services.AddScoped<CategoryDiscoveryService>();
builder.Services.AddScoped<SmoothBudget.Api.Debt.DebtService>();
builder.Services.AddScoped<SmoothBudget.Api.Debt.CardInterestService>();
builder.Services.AddScoped<SmoothBudget.Api.Bills.RecurringService>();
builder.Services.AddScoped<SmoothBudget.Api.Savings.SavingsService>();
builder.Services.AddScoped<SmoothBudget.Api.Budget.MoneyPlanService>();
builder.Services.AddScoped<SmoothBudget.Api.Payday.PaydayService>();
builder.Services.AddScoped<SmoothBudget.Api.Payday.IncomeHistory>();
// Smooth Life's shared timeline and task list (plan 4.2 and 4.3, DECISIONS.md 332): each sub app adds its sources here.
builder.Services.AddScoped<SmoothBudget.Api.Life.TimelineService>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITimelineSource, SmoothBudget.Api.Life.TripTimelineSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITimelineSource, SmoothBudget.Api.Life.PaydayTimelineSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITimelineSource, SmoothBudget.Api.Life.BillTimelineSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITimelineSource, SmoothBudget.Api.Life.CardDueTimelineSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITimelineSource, SmoothBudget.Api.Pets.PetTimelineSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITimelineSource, SmoothBudget.Api.Days.EventTimelineSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.TaskListService>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITaskSource, SmoothBudget.Api.Life.ReviewTaskSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITaskSource, SmoothBudget.Api.Life.PayTaskSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITaskSource, SmoothBudget.Api.Life.ShareRequestTaskSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITaskSource, SmoothBudget.Api.Life.BudgetNoticeTaskSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITaskSource, SmoothBudget.Api.Pets.PetCareTaskSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITaskSource, SmoothBudget.Api.Quests.UserTaskSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITimelineSource, SmoothBudget.Api.Quests.UserTaskTimelineSource>();
builder.Services.AddScoped<SmoothBudget.Api.Quests.QuestsService>();
builder.Services.AddScoped<SmoothBudget.Api.Quests.QuestService>();
builder.Services.AddScoped<SmoothBudget.Api.Quests.PayPeriodQuests>();
builder.Services.AddScoped<SmoothBudget.Api.Flights.FlightsService>();
builder.Services.AddScoped<SmoothBudget.Api.Flights.PersonalFlightsService>();
builder.Services.AddScoped<SmoothBudget.Api.Flights.FlightSearchService>();
// Hotel amenities (L13): OpenStreetMap's free Overpass API, from the server, with a generic app name.
builder.Services.AddSingleton<SmoothBudget.Api.Flights.HotelLookupOptions>();
builder.Services.AddHttpClient<SmoothBudget.Api.Flights.HotelLookupClient>((sp, http) =>
{
    http.Timeout = TimeSpan.FromSeconds(10);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("SmoothLife/1.0");
});
// Aircraft types (L13): the FAA's public registry, by tail number, from the server, with a generic app name.
builder.Services.AddSingleton<SmoothBudget.Api.Flights.AircraftRegistryOptions>();
builder.Services.AddHttpClient<SmoothBudget.Api.Flights.AircraftRegistryClient>((sp, http) =>
{
    http.Timeout = TimeSpan.FromSeconds(10);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("SmoothLife/1.0");
});
builder.Services.AddScoped<SmoothBudget.Api.Flights.FlightStatsService>();
builder.Services.AddScoped<SmoothBudget.Api.Flights.CrewReviewService>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITaskSource, SmoothBudget.Api.Flights.CrewReviewTaskSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITaskSource, SmoothBudget.Api.Quests.QuestTaskSource>();
builder.Services.AddScoped<SmoothBudget.Api.Life.ITimelineSource, SmoothBudget.Api.Quests.QuestTimelineSource>();
builder.Services.AddScoped<SmoothBudget.Api.Pets.PetsService>();
builder.Services.AddScoped<SmoothBudget.Api.Days.DaysService>();
builder.Services.AddScoped<SmoothBudget.Api.Days.CalendarFeedService>();
builder.Services.AddScoped<SmoothBudget.Api.Shared.SharingService>();
builder.Services.AddSingleton<BudgetRefreshTracker>();
builder.Services.AddScoped<AutoBudgetService>();
builder.Services.AddScoped<CategoryArchiveService>();

// Plaid (milestone 3). Credentials and the token-encryption key come only from environment variables.
var plaidOptions = new PlaidOptions
{
    ClientId = config["PLAID_CLIENT_ID"],
    Secret = config["PLAID_SECRET"],
    Environment = config["PLAID_ENV"] ?? "sandbox",
    WebhookUrl = config["PLAID_WEBHOOK_URL"],
    RedirectUri = config["PLAID_REDIRECT_URI"],
    TokenKey = config["PLAID_TOKEN_KEY"],
};
// "Update bank data" limits (DECISIONS.md 242); the defaults keep it to a few dollars a month at most.
if (int.TryParse(config["PLAID_BANK_CHECK_HOURS"], out var checkHours) && checkHours >= 0) plaidOptions.BankCheckCooldownHours = checkHours;
if (int.TryParse(config["PLAID_BANK_CHECKS_PER_MONTH"], out var checksPerMonth) && checksPerMonth >= 0) plaidOptions.BankChecksPerMonth = checksPerMonth;
if (int.TryParse(config["PLAID_BANK_CHECK_PRICE_CENTS"], out var checkPrice) && checkPrice >= 0) plaidOptions.BankCheckPriceCents = checkPrice;
builder.Services.AddSingleton(plaidOptions);
builder.Services.AddSingleton(sp => new SecretBox(sp.GetRequiredService<PlaidOptions>().TokenKey
    ?? throw new InvalidOperationException("Set PLAID_TOKEN_KEY (see .env.example).")));
builder.Services.AddHttpClient<PlaidClient>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<PlaidOptions>().BaseAddress;
    http.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddSingleton<PlaidItemLocks>();
builder.Services.AddSingleton<PlaidOAuthPending>();
builder.Services.AddSingleton<PlaidSyncQueue>();
builder.Services.AddScoped<PlaidSyncService>();
builder.Services.AddScoped<PlaidLinkService>();
builder.Services.AddScoped<IPlaidWebhookKeySource, PlaidApiKeySource>();
builder.Services.AddScoped<PlaidWebhookVerifier>();
builder.Services.AddHostedService<PlaidBackgroundSync>();
// Phone notifications (DECISIONS.md 151). Off until the VAPID keys are set.
builder.Services.AddSingleton(new SmoothBudget.Api.Notifications.PushOptions
{
    PublicKey = config["VAPID_PUBLIC_KEY"],
    PrivateKey = config["VAPID_PRIVATE_KEY"],
    Subject = config["VAPID_SUBJECT"] is { Length: > 0 } subject ? subject : "https://smoothbudget.onrender.com",
});
builder.Services.AddHttpClient<SmoothBudget.Api.Notifications.IPushSender, SmoothBudget.Api.Notifications.WebPushSender>(http => http.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddScoped<SmoothBudget.Api.Notifications.NotificationService>();
builder.Services.AddHostedService<SmoothBudget.Api.Notifications.NotificationBackground>();
// Live flight data (L7, DECISIONS.md 412). Off until AEROAPI_KEY is set; the monthly cap keeps the cost known.
var flightData = new SmoothBudget.Api.Flights.FlightDataOptions { ApiKey = config["AEROAPI_KEY"] };
if (int.TryParse(config["AEROAPI_MONTHLY_CAP_DOLLARS"], out var flightCap) && flightCap >= 0) flightData.MonthlyCapDollars = flightCap;
builder.Services.AddSingleton(flightData);
builder.Services.AddSingleton<SmoothBudget.Api.Flights.FlightDataMeter>();
builder.Services.AddSingleton<SmoothBudget.Api.Flights.AirportConditionsCache>();
builder.Services.AddHttpClient<SmoothBudget.Api.Flights.AeroApiClient>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<SmoothBudget.Api.Flights.FlightDataOptions>().BaseAddress;
    http.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddHttpClient<SmoothBudget.Api.Flights.LiveFeedClient>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(6);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("SmoothLife/1.0");
});
builder.Services.AddScoped<SmoothBudget.Api.Flights.FlightWatchService>();
builder.Services.AddScoped<SmoothBudget.Api.Flights.FlightLiveService>();
// Aviation weather (L8, DECISIONS.md 413): NOAA's free data API, from the server, with a generic app name.
builder.Services.AddSingleton<SmoothBudget.Api.Flights.AviationWeatherOptions>();
builder.Services.AddHttpClient<SmoothBudget.Api.Flights.AviationWeatherClient>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<SmoothBudget.Api.Flights.AviationWeatherOptions>().BaseAddress;
    http.Timeout = TimeSpan.FromSeconds(15);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("SmoothLife/1.0");
});
// NOAA's turbulence nowcast (DECISIONS.md 470): one public file an hour from NOMADS, read into memory when a briefing needs it.
builder.Services.AddSingleton(new SmoothBudget.Api.Flights.TurbulenceGridOptions
{
    Enabled = !string.Equals(Environment.GetEnvironmentVariable("TURBULENCE_GRID"), "off", StringComparison.OrdinalIgnoreCase),
});
builder.Services.AddSingleton<SmoothBudget.Api.Flights.TurbulenceGridCache>();
builder.Services.AddHttpClient<SmoothBudget.Api.Flights.TurbulenceGridClient>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<SmoothBudget.Api.Flights.TurbulenceGridOptions>().BaseAddress;
    http.Timeout = TimeSpan.FromSeconds(90);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("SmoothLife/1.0");
});
// The FAA's airport status (DECISIONS.md 474): free, from the server with a generic app name, kept 5 minutes.
builder.Services.AddSingleton<SmoothBudget.Api.Flights.AirportStatusOptions>();
builder.Services.AddHttpClient<SmoothBudget.Api.Flights.AirportStatusClient>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<SmoothBudget.Api.Flights.AirportStatusOptions>().BaseAddress;
    http.Timeout = TimeSpan.FromSeconds(15);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("SmoothLife/1.0");
});
builder.Services.AddScoped<SmoothBudget.Api.Flights.LegTimingService>();
builder.Services.AddScoped<SmoothBudget.Api.Flights.FlightBriefingService>();
builder.Services.AddHostedService<SmoothBudget.Api.Flights.FlightWatchBackground>();
// The commute planner (L10, DECISIONS.md 416): RTD's free schedule and live feed, from the server with a generic app name.
builder.Services.AddSingleton<SmoothBudget.Api.Flights.TransitOptions>();
builder.Services.AddSingleton<SmoothBudget.Api.Flights.TransitCache>();
builder.Services.AddHttpClient<SmoothBudget.Api.Flights.TransitClient>(http =>
{
    http.Timeout = TimeSpan.FromMinutes(2);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("SmoothLife/1.0");
});
builder.Services.AddScoped<SmoothBudget.Api.Flights.CommuteService>();
builder.Services.AddHostedService<SmoothBudget.Api.Flights.CommuteBackground>();
// Leave headroom over the 5 MB CSV limit for multipart framing.
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = ImportService.MaxFileBytes + 64 * 1024);

var app = builder.Build();

// `dotnet run -- seed` : migrate the database, create/reset the demo login, load fake data, exit.
if (args.Contains("seed"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    var password = config["SEED_DEMO_PASSWORD"]
        ?? throw new InvalidOperationException("Set SEED_DEMO_PASSWORD in .env (see .env.example).");
    await scope.ServiceProvider.GetRequiredService<DemoSeeder>().SeedDemoUserAsync(password);
    Console.WriteLine($"Seeded fake data. Log in as {DemoSeeder.DemoEmail} with SEED_DEMO_PASSWORD from .env.");
    return;
}

if (config.GetValue("Database:MigrateOnStartup", app.Environment.IsDevelopment()))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

if (behindProxy) app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseSecurityHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    // Behind a proxy the host redirects HTTP to HTTPS itself, and its health checks arrive over plain HTTP.
    if (!behindProxy) app.UseHttpsRedirection();
}
app.UseWebsite();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseBudgetChangeTracking(); // any change you make refreshes the automatic budget

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
app.MapAuthEndpoints();
app.MapDemoEndpoints();
app.MapImportEndpoints();
app.MapAccountBalanceEndpoints();
app.MapAccountManagementEndpoints();
app.MapTransactionEndpoints();
app.MapBudgetEndpoints();
app.MapPlaidEndpoints();
app.MapPartnerEndpoints();
SmoothBudget.Api.Shared.SharedEndpoints.MapSharedEndpoints(app);
SmoothBudget.Api.Debt.DebtEndpoints.MapDebtEndpoints(app);
SmoothBudget.Api.Bills.RecurringEndpoints.MapRecurringEndpoints(app);
SmoothBudget.Api.Savings.SavingsEndpoints.MapSavingsEndpoints(app);
SmoothBudget.Api.Payday.PaydayEndpoints.MapPaydayEndpoints(app);
SmoothBudget.Api.Notifications.NotificationEndpoints.MapNotificationEndpoints(app);
SmoothBudget.Api.Life.LifeEndpoints.MapLifeEndpoints(app);
SmoothBudget.Api.Pets.PetsEndpoints.MapPetsEndpoints(app);
SmoothBudget.Api.Days.DaysEndpoints.MapDaysEndpoints(app);
SmoothBudget.Api.Days.CalendarFeedEndpoints.MapCalendarFeedEndpoints(app);
SmoothBudget.Api.Quests.QuestsEndpoints.MapQuestsEndpoints(app);
SmoothBudget.Api.Quests.QuestEndpoints.MapQuestEndpoints(app);
SmoothBudget.Api.Flights.FlightsEndpoints.MapFlightsEndpoints(app);
app.MapGet("/api/home/summary", (HttpContext ctx, HomeSummaryService svc, CancellationToken ct) => svc.GetAsync(ctx.User.HouseholdId(), ct))
    .RequireAuthorization();
SmoothBudget.Api.Home.HomeApps.MapHomeAppsEndpoints(app);

app.Run();

public partial class Program;
