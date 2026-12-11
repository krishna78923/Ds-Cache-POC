using Orleans;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Banking.UserProfiles.Api;
using Banking.UserProfiles.Contracts;
using Banking.UserProfiles.Messaging;
using Orleans.Configuration;
using Orleans.Hosting;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

builder.UseOrleansClient(client =>
{
    client.Configure<ClusterOptions>(o =>
    {
        o.ClusterId = cfg["Orleans:ClusterId"] ?? "banking-poc";
        o.ServiceId = cfg["Orleans:ServiceId"] ?? "user-profiles";
    });
    var gateways = cfg.GetSection("Orleans:Gateways").Get<string[]>() ?? ["127.0.0.1:30000", "127.0.0.1:30001"];
    client.UseStaticClustering(gateways.Select(EndpointParser.Resolve).ToArray());
});

builder.Services.AddProfileEventPublisher();
builder.Services.AddSingleton<EventFanout>();
builder.Services.AddHostedService<ProfileEventBridge>();
builder.Services.AddHttpClient("silo-admin", c => c.Timeout = TimeSpan.FromSeconds(3));

var apiKeys = cfg.GetSection("ApiKeys").Get<Dictionary<string, string>>() ?? new();

var app = builder.Build();
var log = app.Logger;

// 1) Fail CLOSED: any infrastructure failure becomes 503, never a guessed/stale "allowed".
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
    catch (Exception ex)
    {
        log.LogError(ex, "Unhandled error on {Path}", ctx.Request.Path);
        if (!ctx.Response.HasStarted)
        {
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await ctx.Response.WriteAsJsonAsync(new { title = "User profile service unavailable", detail = "Failing closed; retry later." });
        }
    }
});

// 2) API-key authentication per consuming application (POC; use OIDC / mTLS in production).
app.Use(async (ctx, next) =>
{
    if (!ctx.Request.Path.StartsWithSegments("/api")) { await next(); return; }
    var presented = ctx.Request.Headers["X-Api-Key"].ToString();
    string? client = null;
    foreach (var (key, name) in apiKeys)
        if (presented.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(presented)))
            client = name;
    if (client is null)
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await ctx.Response.WriteAsJsonAsync(new { title = "Missing or invalid X-Api-Key" });
        return;
    }
    ctx.Items["actor"] = client;
    await next();
});

static string Actor(HttpContext c) => (string)c.Items["actor"]!;

static IResult ToResult(UpdateOutcome o, HttpContext ctx)
{
    switch (o.Status)
    {
        case OutcomeStatus.Ok:
            ctx.Response.Headers.ETag = $"W/\"{o.Profile!.Version}\"";
            return Results.Ok(o.Profile);
        case OutcomeStatus.NotFound: return Results.NotFound(new { title = o.Message });
        case OutcomeStatus.VersionConflict: return Results.Json(new { title = o.Message, current = o.Profile }, statusCode: 409);
        default: return Results.Json(new { title = o.Message }, statusCode: 422);
    }
}

// ---------------- health ----------------
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (IClusterClient c) =>
{
    try { await c.GetGrain<IDirectoryGrain>(0).PingAsync(); return Results.Ok(new { status = "ready" }); }
    catch { return Results.StatusCode(503); }
});

var api = app.MapGroup("/api");

// ---------------- users ----------------
api.MapGet("/users", async (IClusterClient c, int? page, int? pageSize) =>
    Results.Ok(await c.GetGrain<IDirectoryGrain>(0).GetPageAsync(page ?? 1, pageSize ?? 50)));

api.MapGet("/users/{id:long}", async (long id, bool? fresh, HttpContext ctx, IClusterClient c) =>
{
    var r = await c.GetGrain<IUserProfileGrain>(id).GetAsync(fresh == true);
    if (r.Profile is null) return Results.NotFound(new { title = $"User {id} not found" });

    var etag = $"W/\"{r.Profile.Version}\"";
    ctx.Response.Headers.ETag = etag;
    ctx.Response.Headers.CacheControl = "private, no-cache"; // clients may store but must revalidate (cheap 304)
    ctx.Response.Headers["X-Cache-Source"] = r.Info.Source;
    ctx.Response.Headers["X-Cache-Node"] = r.Info.Node;
    if (ctx.Request.Headers.IfNoneMatch.ToString() == etag) return Results.StatusCode(StatusCodes.Status304NotModified);
    return Results.Ok(r.Profile);
});

api.MapGet("/users/{id:long}/diagnostics", async (long id, bool? fresh, IClusterClient c) =>
{
    var r = await c.GetGrain<IUserProfileGrain>(id).GetAsync(fresh == true);
    return r.Profile is null ? Results.NotFound() : Results.Ok(new { userId = id, version = r.Profile.Version, cache = r.Info });
});

api.MapPut("/users/{id:long}/roles", async (long id, RolesRequest body, HttpContext ctx, IClusterClient c) =>
    body.Roles is null ? Results.BadRequest(new { title = "roles is required" })
        : ToResult(await c.GetGrain<IUserProfileGrain>(id).UpdateAccessAsync(
            new UpdateAccessCommand(body.Roles, null, body.ExpectedVersion, Actor(ctx), body.Reason)), ctx));

api.MapPut("/users/{id:long}/permissions", async (long id, PermissionsRequest body, HttpContext ctx, IClusterClient c) =>
    body.Permissions is null ? Results.BadRequest(new { title = "permissions is required" })
        : ToResult(await c.GetGrain<IUserProfileGrain>(id).UpdateAccessAsync(
            new UpdateAccessCommand(null, body.Permissions, body.ExpectedVersion, Actor(ctx), body.Reason)), ctx));

api.MapPut("/users/{id:long}/access", async (long id, AccessRequest body, HttpContext ctx, IClusterClient c) =>
    body.Roles is null && body.Permissions is null ? Results.BadRequest(new { title = "roles and/or permissions required" })
        : ToResult(await c.GetGrain<IUserProfileGrain>(id).UpdateAccessAsync(
            new UpdateAccessCommand(body.Roles, body.Permissions, body.ExpectedVersion, Actor(ctx), body.Reason)), ctx));

// Authorization decision. Strong (database-verified) by default; fresh=false trades a little staleness for speed.
api.MapGet("/users/{id:long}/authorize", async (long id, string permission, bool? fresh, IClusterClient c) =>
{
    var r = await c.GetGrain<IUserProfileGrain>(id).GetAsync(fresh ?? true);
    var allowed = r.Profile?.HasPermission(permission) ?? false;
    return Results.Ok(new { userId = id, permission, allowed, version = r.Profile?.Version, status = r.Profile?.Status, source = r.Info.Source });
});

// ---------------- roles ----------------
api.MapGet("/roles", async (IClusterClient c) => Results.Ok(await c.GetGrain<IDirectoryGrain>(0).GetCatalogAsync()));

api.MapPut("/roles/{name}/permissions", async (string name, RolePermissionsRequest body, HttpContext ctx, IClusterClient c) =>
{
    if (body.Permissions is null) return Results.BadRequest(new { title = "permissions is required" });
    var o = await c.GetGrain<IDirectoryGrain>(0).UpdateRolePermissionsAsync(name, body.Permissions, Actor(ctx), body.Reason);
    return o.Status switch
    {
        OutcomeStatus.Ok => Results.Ok(new { role = name, affectedUsers = o.AffectedUsers, message = o.Message }),
        OutcomeStatus.NotFound => Results.NotFound(new { title = o.Message }),
        _ => Results.Json(new { title = o.Message }, statusCode: 422)
    };
});

// ---------------- cache administration & visibility ----------------
api.MapPost("/cache/warmup", async (IClusterClient c, int? count, long? startId) =>
    Results.Ok(await c.GetGrain<IDirectoryGrain>(0).WarmupAsync(count ?? 1000, startId ?? 1)));

api.MapPost("/users/{id:long}/cache/evict", async (long id, IClusterClient c) =>
{
    await c.GetGrain<IUserProfileGrain>(id).EvictAsync();
    return Results.NoContent();
});

api.MapPost("/cache/evict-all", async (HttpContext ctx, IProfileEventPublisher publisher) =>
{
    await publisher.PublishAsync(new ProfileEvent(0, ProfileEventKind.EvictAll, 0, 0, null, DateTimeOffset.UtcNow, Actor(ctx)), ctx.RequestAborted);
    return Results.Accepted();
});

// Which silo holds how many cached profiles (and optionally which ones), with hit/miss/eviction counters.
api.MapGet("/cache/nodes", async (IHttpClientFactory f, int? ids) =>
{
    var urls = cfg.GetSection("Silos:AdminUrls").Get<string[]>() ?? [];
    var adminKey = cfg["Silos:AdminKey"];
    var results = await Task.WhenAll(urls.Select(async url =>
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{url.TrimEnd('/')}/stats?ids={ids ?? 0}");
            if (!string.IsNullOrEmpty(adminKey)) req.Headers.Add("X-Admin-Key", adminKey);
            using var resp = await f.CreateClient("silo-admin").SendAsync(req);
            resp.EnsureSuccessStatusCode();
            return (object)(await resp.Content.ReadFromJsonAsync<JsonElement>());
        }
        catch (Exception ex) { return new { url, error = ex.Message }; }
    }));
    return Results.Ok(results);
});

// ---------------- change feed for consuming applications (Server-Sent Events) ----------------
api.MapGet("/events", async (HttpContext ctx, EventFanout fanout) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";
    var ct = ctx.RequestAborted;
    await ctx.Response.WriteAsync(": connected\n\n", ct);
    await ctx.Response.Body.FlushAsync(ct);

    using var sub = fanout.Subscribe();
    try
    {
        while (!ct.IsCancellationRequested)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                var e = await sub.Reader.ReadAsync(wait.Token);
                await ctx.Response.WriteAsync($"id: {e.EventId}\nevent: profile\ndata: {ProfileEventJson.Serialize(e)}\n\n", ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await ctx.Response.WriteAsync(": keepalive\n\n", ct); // lets clients detect dead connections
            }
            await ctx.Response.Body.FlushAsync(ct);
        }
    }
    catch (OperationCanceledException) { /* client disconnected */ }
});

await app.RunAsync();
