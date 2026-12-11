using System.Net;
using System.Net.Http.Json;
using Banking.UserProfiles.Contracts;
using Microsoft.Extensions.Options;

namespace Banking.UserProfiles.Client;

public sealed record ProfileResult(UserProfileDto? Profile, string Source);
public sealed record UpdateResult(HttpStatusCode Status, UserProfileDto? Profile, string? Error)
{
    public bool Ok => Status == HttpStatusCode.OK;
}
public sealed record AuthorizationDecision(long UserId, string Permission, bool Allowed, long? Version, string? Status, string? Source);

/// <summary>
/// Typed SDK for the User Profile API. Reads go: local copy (fresh) -> conditional GET (If-None-Match, 304 when
/// unchanged) -> full GET. Writes update the local copy; other applications learn through the event feed.
/// </summary>
public sealed class UserProfileApiClient(HttpClient http, LocalProfileCache cache, IOptions<UserProfileClientOptions> options, TimeProvider time)
{
    private readonly UserProfileClientOptions _o = options.Value;

    public async Task<ProfileResult> GetAsync(long id, bool fresh = false, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var hasLocal = cache.TryGet(id, out var local);
        if (!fresh && hasLocal && now - local.StoredAt < _o.LocalTtl)
            return new ProfileResult(local.Profile, "local");

        using var req = new HttpRequestMessage(HttpMethod.Get, $"api/users/{id}{(fresh ? "?fresh=true" : "")}");
        if (hasLocal) req.Headers.TryAddWithoutValidation("If-None-Match", $"W/\"{local.Profile.Version}\"");
        using var resp = await http.SendAsync(req, ct);

        switch (resp.StatusCode)
        {
            case HttpStatusCode.NotModified:
                cache.Touch(id, time.GetUtcNow());
                return new ProfileResult(local.Profile, "api:304-revalidated");
            case HttpStatusCode.NotFound:
                cache.Remove(id);
                return new ProfileResult(null, "api:404");
            default:
                resp.EnsureSuccessStatusCode();
                var profile = (await resp.Content.ReadFromJsonAsync<UserProfileDto>(ProfileEventJson.Options, ct))!;
                cache.Set(profile, time.GetUtcNow());
                var source = resp.Headers.TryGetValues("X-Cache-Source", out var v) ? v.First() : "api";
                return new ProfileResult(profile, $"api:{source}");
        }
    }

    public Task<UpdateResult> UpdateRolesAsync(long id, string[] roles, long? expectedVersion = null, string? reason = null, CancellationToken ct = default) =>
        PutAsync($"api/users/{id}/roles", new { roles, expectedVersion, reason }, ct);

    public Task<UpdateResult> UpdatePermissionsAsync(long id, string[] permissions, long? expectedVersion = null, string? reason = null, CancellationToken ct = default) =>
        PutAsync($"api/users/{id}/permissions", new { permissions, expectedVersion, reason }, ct);

    public async Task<AuthorizationDecision?> AuthorizeAsync(long id, string permission, bool fresh = true, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<AuthorizationDecision>(
            $"api/users/{id}/authorize?permission={Uri.EscapeDataString(permission)}&fresh={fresh.ToString().ToLowerInvariant()}",
            ProfileEventJson.Options, ct);

    private async Task<UpdateResult> PutAsync<T>(string url, T body, CancellationToken ct)
    {
        using var resp = await http.PutAsJsonAsync(url, body, ProfileEventJson.Options, ct);
        if (resp.StatusCode == HttpStatusCode.OK)
        {
            var profile = (await resp.Content.ReadFromJsonAsync<UserProfileDto>(ProfileEventJson.Options, ct))!;
            cache.Set(profile, time.GetUtcNow());
            return new UpdateResult(resp.StatusCode, profile, null);
        }
        return new UpdateResult(resp.StatusCode, null, await resp.Content.ReadAsStringAsync(ct));
    }
}
