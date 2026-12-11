using System.Text.Json;
using System.Text.Json.Serialization;
using Orleans;

namespace Banking.UserProfiles.Contracts;

/// <summary>Resolved user profile: direct + role-derived permissions are pre-computed so readers never join.</summary>
[GenerateSerializer]
public sealed record UserProfileDto(
    [property: Id(0)] long Id,
    [property: Id(1)] string Username,
    [property: Id(2)] string Email,
    [property: Id(3)] string FullName,
    [property: Id(4)] string Status,
    [property: Id(5)] long Version,
    [property: Id(6)] string[] Roles,
    [property: Id(7)] string[] DirectPermissions,
    [property: Id(8)] string[] EffectivePermissions,
    [property: Id(9)] DateTimeOffset UpdatedAt)
{
    [JsonIgnore]
    public bool IsActive => string.Equals(Status, "ACTIVE", StringComparison.OrdinalIgnoreCase);

    public bool HasPermission(string permission) =>
        IsActive && Array.Exists(EffectivePermissions, p => string.Equals(p, permission, StringComparison.OrdinalIgnoreCase));
}

[GenerateSerializer]
public sealed record UserSummary(
    [property: Id(0)] long Id,
    [property: Id(1)] string Username,
    [property: Id(2)] string Email,
    [property: Id(3)] string Status);

[GenerateSerializer]
public sealed record UserPage(
    [property: Id(0)] int Page,
    [property: Id(1)] int PageSize,
    [property: Id(2)] int Total,
    [property: Id(3)] UserSummary[] Items);

/// <summary>Where an answer came from: lets callers/diagnostics prove whether the DB was hit.</summary>
[GenerateSerializer]
public sealed record CacheInfo(
    [property: Id(0)] string Source,
    [property: Id(1)] string Node,
    [property: Id(2)] DateTimeOffset LoadedAt,
    [property: Id(3)] long AgeMs);

[GenerateSerializer]
public sealed record ProfileLookup(
    [property: Id(0)] UserProfileDto? Profile,
    [property: Id(1)] CacheInfo Info);

public enum OutcomeStatus { Ok = 0, NotFound = 1, VersionConflict = 2, Invalid = 3 }

/// <summary>Null collections mean "leave unchanged". ExpectedVersion enables optimistic concurrency.</summary>
[GenerateSerializer]
public sealed record UpdateAccessCommand(
    [property: Id(0)] string[]? Roles,
    [property: Id(1)] string[]? DirectPermissions,
    [property: Id(2)] long? ExpectedVersion,
    [property: Id(3)] string ChangedBy,
    [property: Id(4)] string? Reason);

[GenerateSerializer]
public sealed record UpdateOutcome(
    [property: Id(0)] OutcomeStatus Status,
    [property: Id(1)] UserProfileDto? Profile,
    [property: Id(2)] string? Message);

[GenerateSerializer]
public sealed record RoleInfo(
    [property: Id(0)] string Name,
    [property: Id(1)] string[] Permissions);

[GenerateSerializer]
public sealed record AccessCatalog(
    [property: Id(0)] RoleInfo[] Roles,
    [property: Id(1)] string[] Permissions);

[GenerateSerializer]
public sealed record RoleUpdateOutcome(
    [property: Id(0)] OutcomeStatus Status,
    [property: Id(1)] int AffectedUsers,
    [property: Id(2)] string? Message);

[GenerateSerializer]
public sealed record WarmupResult(
    [property: Id(0)] int Requested,
    [property: Id(1)] int Loaded,
    [property: Id(2)] int Failed,
    [property: Id(3)] long ElapsedMs);

public enum ProfileEventKind { UserChanged = 1, RoleChanged = 2, EvictAll = 3 }

/// <summary>
/// Cache-coordination event. Delivery is at-least-once and may be reordered, so consumers must treat it as
/// an idempotent "your copy may be stale" hint and compare versions.
/// </summary>
[GenerateSerializer, Immutable]
public sealed record ProfileEvent(
    [property: Id(0)] long EventId,
    [property: Id(1)] ProfileEventKind Kind,
    [property: Id(2)] long UserId,
    [property: Id(3)] long Version,
    [property: Id(4)] string? RoleName,
    [property: Id(5)] DateTimeOffset OccurredAt,
    [property: Id(6)] string ChangedBy);

/// <summary>Per-silo cache statistics, served by each silo's admin endpoint (plain JSON, not a grain call).</summary>
public sealed record CacheNodeStats(
    string Node, int Cached, int Capacity,
    long Hits, long Misses, long Revalidations, long RevalidationReloads,
    long TtlExpirations, long LruEvictions, long BroadcastsReceived, long BroadcastEvictions,
    long[] CachedIds);

public sealed record OutboxMessage(long Id, string Payload);

public static class ProfileEventJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(ProfileEvent e) => JsonSerializer.Serialize(e, Options);

    public static ProfileEvent Deserialize(string json) =>
        JsonSerializer.Deserialize<ProfileEvent>(json, Options) ?? throw new InvalidOperationException("Empty event payload");
}
