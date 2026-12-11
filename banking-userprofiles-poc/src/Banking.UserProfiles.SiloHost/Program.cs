using Orleans;
using System.Net;
using Banking.UserProfiles.Contracts;
using Banking.UserProfiles.Grains;
using Banking.UserProfiles.Messaging;
using Banking.UserProfiles.Persistence.Sqlite;
using Orleans.Configuration;
using Orleans.Hosting;
using Orleans.Runtime;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

var node = cfg["Silo:Name"] ?? Environment.MachineName;
builder.WebHost.UseUrls(cfg["Admin:Url"] ?? "http://0.0.0.0:8081");

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSqliteUserProfileStore(
    cfg.GetConnectionString("UserProfiles") ?? throw new InvalidOperationException("ConnectionStrings:UserProfiles is required"));
builder.Services.Configure<ProfileCacheOptions>(cfg.GetSection("ProfileCache"));
builder.Services.AddSingleton<ProfileCacheRegistry>();

var cache = cfg.GetSection("ProfileCache").Get<ProfileCacheOptions>() ?? new ProfileCacheOptions();
var siloPort = cfg.GetValue("Orleans:SiloPort", 11111);
var gatewayPort = cfg.GetValue("Orleans:GatewayPort", 30000);
var listenAny = cfg.GetValue("Orleans:ListenOnAny", false);

builder.UseOrleans(silo =>
{
    silo.Configure<ClusterOptions>(o =>
    {
        o.ClusterId = cfg["Orleans:ClusterId"] ?? "banking-poc";
        o.ServiceId = cfg["Orleans:ServiceId"] ?? "user-profiles";
    });
    silo.Configure<SiloOptions>(o => o.SiloName = node);

    var advertised = EndpointParser.ResolveAdvertised(cfg["Orleans:AdvertisedHost"]);
    silo.Configure<EndpointOptions>(o =>
    {
        o.AdvertisedIPAddress = advertised;
        o.SiloPort = siloPort;
        o.GatewayPort = gatewayPort;
        if (listenAny) // containers: bind all interfaces, advertise the container address
        {
            o.SiloListeningEndpoint = new IPEndPoint(IPAddress.Any, siloPort);
            o.GatewayListeningEndpoint = new IPEndPoint(IPAddress.Any, gatewayPort);
        }
    });

    // DEV/POC membership: silos find each other through a designated primary. For production replace this
    // single line with a real membership provider (ADO.NET, Azure Table, Redis, Consul, Kubernetes ...).
    silo.UseDevelopmentClustering(EndpointParser.Resolve(cfg["Orleans:PrimarySilo"] ?? "127.0.0.1:11111"));

    // Idle eviction of profile activations (Orleans activation collection).
    silo.Configure<GrainCollectionOptions>(o =>
    {
        o.ClassSpecificCollectionAge[typeof(UserProfileGrain).FullName!] = cache.IdleTimeout;
    });

    // Fire-and-forget: a grain that publishes is also a subscriber; awaiting delivery to itself would deadlock.
    silo.AddBroadcastChannel(ProfileChannel.Name, o => o.FireAndForgetDelivery = true);
});

// After UseOrleans on purpose: hosted services start in registration order, the dispatcher needs a running silo.
builder.Services.AddProfileMessaging(node);

var app = builder.Build();

// Fail fast (clear error) if the database or schema is missing, instead of failing on the first request.
await app.Services.GetRequiredService<IUserProfileStore>().PingAsync(CancellationToken.None);

var adminKey = cfg["Admin:Key"];
app.MapGet("/health/live", () => Results.Ok(new { status = "live", node }));
app.MapGet("/health/ready", async (IGrainFactory grains) =>
{
    try { await grains.GetGrain<IDirectoryGrain>(0).PingAsync(); return Results.Ok(new { status = "ready", node }); }
    catch { return Results.StatusCode(503); }
});
app.MapGet("/stats", (HttpContext ctx, ProfileCacheRegistry registry, int? ids) =>
{
    if (!string.IsNullOrEmpty(adminKey) && ctx.Request.Headers["X-Admin-Key"] != adminKey) return Results.Unauthorized();
    return Results.Ok(registry.Snapshot(Math.Clamp(ids ?? 0, 0, 5000)));
});

await app.RunAsync();
