using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using SmoothBudget.Api.Plaid;
using SmoothBudget.Core.Security;

namespace SmoothBudget.Api.Tests;

/// <summary>A clock tests can set to any instant, forwards or backwards, in any test order.</summary>
public sealed class SettableClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void SetUtcNow(DateTimeOffset value) => _now = value;
}

/// <summary>
/// Boots the real API against a throwaway PostgreSQL database (created from the
/// ConnectionStrings__Default server, dropped afterwards) with a controllable clock.
/// Plaid is replaced by <see cref="FakePlaid"/> unless <see cref="UseRealPlaid"/> is overridden.
/// </summary>
public class TestApp : WebApplicationFactory<Program>
{
    public SettableClock Clock { get; } = new(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
    public FakePlaid Plaid { get; } = new();
    public FakeWebhookKeys WebhookKeys { get; } = new();
    public FakePushSender Push { get; } = new();
    /// <summary>The flight-data service and the free position feed, answering made-up recorded responses (L7).</summary>
    public FakeFlightData FlightData { get; } = new();
    public FakeFlightData LiveFeed { get; } = new();
    /// <summary>NOAA's aviation weather (L8), answering made-up recorded responses; empty lists otherwise.</summary>
    public FakeFlightData Weather { get; } = new() { Empty = "[]" };
    /// <summary>The transit agency (L10): the made-up schedule zip and a live feed, never RTD itself.</summary>
    public FakeTransit Transit { get; } = new();
    public string ConnectionString { get; }
    private readonly string _databaseName = $"smoothbudget_test_{Guid.NewGuid():N}";
    private readonly string _adminConnectionString;

    protected virtual bool UseRealPlaid => false;

    public TestApp()
    {
        DotNetEnv.Env.TraversePath().NoClobber().Load();
        var baseCs = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? throw new InvalidOperationException(
                "API tests need PostgreSQL. Set ConnectionStrings__Default (in .env locally; CI sets it).");
        var csb = new NpgsqlConnectionStringBuilder(baseCs);
        _adminConnectionString = csb.ConnectionString;
        csb.Database = _databaseName;
        ConnectionString = csb.ConnectionString;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development"); // migrates the test database on startup
        builder.UseSetting("ConnectionStrings:Default", ConnectionString);
        builder.UseSetting("RateLimits:AuthPermitPerMinute", "1000");
        // Existing tests set limits by hand; the automatic budget has its own tests, which switch it on.
        builder.UseSetting("Budget:AutoForNewHouseholds", "false");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            // Tests sign in at fixed dates (October 2026, say), but the test client drops a cookie past its expiry by the
            // real date: with the app's 30 days, every such sign-in stopped working once that date was a month gone.
            services.PostConfigure<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(
                Microsoft.AspNetCore.Identity.IdentityConstants.ApplicationScheme, o => o.ExpireTimeSpan = TimeSpan.FromDays(3650));
            // Never reach a real push service; notifications are on with throwaway keys.
            services.RemoveAll<SmoothBudget.Api.Notifications.PushOptions>();
            services.AddSingleton(new SmoothBudget.Api.Notifications.PushOptions { PublicKey = TestPushKeys.Public, PrivateKey = TestPushKeys.Private });
            services.RemoveAll<SmoothBudget.Api.Notifications.IPushSender>();
            services.AddSingleton<SmoothBudget.Api.Notifications.IPushSender>(Push);
            // Never the real flight-data service or feed: a test key, no background checks, and recorded answers.
            services.RemoveAll<SmoothBudget.Api.Flights.FlightDataOptions>();
            services.AddSingleton(new SmoothBudget.Api.Flights.FlightDataOptions { ApiKey = "test-key", RunInBackground = false, PerMinute = 10_000 });
            services.AddHttpClient<SmoothBudget.Api.Flights.AeroApiClient>().ConfigurePrimaryHttpMessageHandler(() => FlightData);
            services.AddHttpClient<SmoothBudget.Api.Flights.LiveFeedClient>().ConfigurePrimaryHttpMessageHandler(() => LiveFeed);
            services.AddHttpClient<SmoothBudget.Api.Flights.AviationWeatherClient>().ConfigurePrimaryHttpMessageHandler(() => Weather);
            // The FAA's airport status answers from the same recorded weather (rule "airport-status-information").
            services.AddHttpClient<SmoothBudget.Api.Flights.AirportStatusClient>().ConfigurePrimaryHttpMessageHandler(() => Weather);
            services.RemoveAll<SmoothBudget.Api.Flights.TransitOptions>();
            services.AddSingleton(new SmoothBudget.Api.Flights.TransitOptions { AirportStation = "Airport Station", RunInBackground = false });
            services.AddHttpClient<SmoothBudget.Api.Flights.TransitClient>().ConfigurePrimaryHttpMessageHandler(() => Transit);
            // Never OpenStreetMap from tests (L13): the hotel lookup is off.
            services.RemoveAll<SmoothBudget.Api.Flights.HotelLookupOptions>();
            services.AddSingleton(new SmoothBudget.Api.Flights.HotelLookupOptions { Enabled = false });
            // Never NOAA's turbulence grid from tests (DECISIONS.md 470): the estimate goes without it.
            services.RemoveAll<SmoothBudget.Api.Flights.TurbulenceGridOptions>();
            services.AddSingleton(new SmoothBudget.Api.Flights.TurbulenceGridOptions { Enabled = false });
            services.RemoveAll<SmoothBudget.Api.Flights.AircraftRegistryOptions>();
            services.AddSingleton(new SmoothBudget.Api.Flights.AircraftRegistryOptions { Enabled = false });

            if (UseRealPlaid)
                return;
            // Never touch the real Plaid from ordinary tests, even when .env has real sandbox keys.
            services.RemoveAll<PlaidOptions>();
            services.AddSingleton(new PlaidOptions
            {
                ClientId = "test-client-id", Secret = "test-secret", Environment = "sandbox", TokenKey = SecretBox.NewKey(),
            });
            services.AddHttpClient<PlaidClient>().ConfigurePrimaryHttpMessageHandler(() => Plaid);
            services.RemoveAll<IPlaidWebhookKeySource>();
            services.AddSingleton<IPlaidWebhookKeySource>(WebhookKeys);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        WebhookKeys.Dispose();
        NpgsqlConnection.ClearAllPools();
        // Test classes run in parallel, and Postgres can refuse a DROP DATABASE while another class is creating or
        // dropping its own; retry a few times rather than failing a run whose tests all passed.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_adminConnectionString);
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", conn);
                await cmd.ExecuteNonQueryAsync();
                break;
            }
            catch (PostgresException) when (attempt < 5)
            {
                await Task.Delay(200 * attempt);
            }
        }
        GC.SuppressFinalize(this);
    }
}

/// <summary>Records notifications instead of sending them. Endpoints listed in <see cref="Gone"/> answer as uninstalled.</summary>
public sealed class FakePushSender : SmoothBudget.Api.Notifications.IPushSender
{
    public System.Collections.Concurrent.ConcurrentQueue<(string Endpoint, SmoothBudget.Api.Notifications.PushMessage Message)> Sent { get; } = new();
    public System.Collections.Concurrent.ConcurrentDictionary<string, bool> Gone { get; } = new();

    public Task<bool> SendAsync(SmoothBudget.Api.Data.PushDevice device, SmoothBudget.Api.Notifications.PushMessage message, CancellationToken ct)
    {
        if (Gone.ContainsKey(device.Endpoint)) return Task.FromResult(false);
        Sent.Enqueue((device.Endpoint, message));
        return Task.FromResult(true);
    }
}

/// <summary>Keys in the right shape (a P-256 point and a 32-byte scalar) that never sign anything real.</summary>
public static class TestPushKeys
{
    public static readonly string Public = Convert.ToBase64String([4, .. Enumerable.Repeat((byte)7, 64)]).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static readonly string Private = Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>The transit agency's schedule (with an ETag, answering 304 when it hasn't changed) and live feed, made up.</summary>
public sealed class FakeTransit : HttpMessageHandler
{
    public byte[] Schedule { get; set; } = SmoothBudget.Tests.Shared.MadeUpTransit.Zip();
    public string ETag { get; set; } = "\"v1\"";
    public byte[] Live { get; set; } = SmoothBudget.Tests.Shared.MadeUpTransit.Feed();
    public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Requests.Enqueue(path);
        if (path.EndsWith(".pb", StringComparison.Ordinal))
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(Live) });
        if (request.Headers.IfNoneMatch.Any(t => t.Tag == ETag))
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotModified));
        var res = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(Schedule) };
        res.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(ETag);
        return Task.FromResult(res);
    }
}
