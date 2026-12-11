using Banking.UserProfiles.Client;

// A stand-in for "another banking application" (cards, payments, branch portal...). Run 4 copies on different ports.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddUserProfileClient(builder.Configuration);
var app = builder.Build();

var appName = builder.Configuration["App:Name"] ?? "consumer";

app.MapGet("/health", () => Results.Ok(new { app = appName, status = "ok" }));

app.MapGet("/users/{id:long}", async (long id, bool? fresh, UserProfileApiClient api) =>
{
    var r = await api.GetAsync(id, fresh == true);
    return r.Profile is null
        ? Results.NotFound(new { app = appName, source = r.Source })
        : Results.Ok(new { app = appName, source = r.Source, profile = r.Profile });
});

app.MapGet("/users/{id:long}/authorize", async (long id, string permission, bool? fresh, UserProfileApiClient api) =>
    Results.Ok(new { app = appName, decision = await api.AuthorizeAsync(id, permission, fresh ?? true) }));

app.MapPut("/users/{id:long}/roles", async (long id, RolesBody body, UserProfileApiClient api) =>
{
    var r = await api.UpdateRolesAsync(id, body.Roles, body.ExpectedVersion, body.Reason);
    return r.Ok ? Results.Ok(new { app = appName, profile = r.Profile })
                : Results.Json(new { app = appName, status = (int)r.Status, error = r.Error }, statusCode: (int)r.Status);
});

app.MapPut("/users/{id:long}/permissions", async (long id, PermissionsBody body, UserProfileApiClient api) =>
{
    var r = await api.UpdatePermissionsAsync(id, body.Permissions, body.ExpectedVersion, body.Reason);
    return r.Ok ? Results.Ok(new { app = appName, profile = r.Profile })
                : Results.Json(new { app = appName, status = (int)r.Status, error = r.Error }, statusCode: (int)r.Status);
});

// What this application currently holds locally + what the change feed has told it.
app.MapGet("/local-cache", (LocalProfileCache cache, ProfileEventLog log) =>
    Results.Ok(new { app = appName, entries = cache.Count, ids = cache.Ids.Take(50), feedConnected = log.Connected, eventsReceived = log.Received }));

app.MapGet("/events", (ProfileEventLog log) => Results.Ok(new { app = appName, recent = log.Recent() }));

app.Run();

record RolesBody(string[] Roles, long? ExpectedVersion, string? Reason);
record PermissionsBody(string[] Permissions, long? ExpectedVersion, string? Reason);
