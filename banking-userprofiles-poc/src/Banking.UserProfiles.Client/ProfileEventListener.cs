using Banking.UserProfiles.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Banking.UserProfiles.Client;

/// <summary>
/// Keeps one SSE connection to the API change feed and invalidates local copies. On every (re)connect the local
/// cache is cleared because events may have been missed while disconnected. The API sends keep-alives; silence
/// for 45s is treated as a dead connection.
/// </summary>
public sealed class ProfileEventListener(IHttpClientFactory factory, LocalProfileCache cache, ProfileEventLog events,
    ILogger<ProfileEventListener> log) : BackgroundService
{
    public const string HttpClientName = "user-profile-events";

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var backoff = TimeSpan.FromSeconds(1);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var http = factory.CreateClient(HttpClientName);
                using var req = new HttpRequestMessage(HttpMethod.Get, "api/events");
                req.Headers.Accept.Add(new("text/event-stream"));
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, stop);
                resp.EnsureSuccessStatusCode();

                cache.Clear();
                events.Connected = true;
                backoff = TimeSpan.FromSeconds(1);
                log.LogInformation("Connected to profile change feed");

                await using var stream = await resp.Content.ReadAsStreamAsync(stop);
                using var reader = new StreamReader(stream);
                string? data = null;
                while (true)
                {
                    using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    readTimeout.CancelAfter(TimeSpan.FromSeconds(45));
                    var line = await reader.ReadLineAsync(readTimeout.Token);
                    if (line is null) break; // server closed
                    if (line.StartsWith("data:", StringComparison.Ordinal)) data = line[5..].Trim();
                    else if (line.Length == 0 && data is not null) { Apply(ProfileEventJson.Deserialize(data)); data = null; }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning("Change feed interrupted: {Message}", ex.Message); }

            events.Connected = false;
            try { await Task.Delay(backoff, stop); } catch (OperationCanceledException) { break; }
            backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, 15));
        }
    }

    private void Apply(ProfileEvent e)
    {
        switch (e.Kind)
        {
            case ProfileEventKind.UserChanged:
                // Only drop copies older than the change (our own just-written copy is already at e.Version).
                if (cache.TryGet(e.UserId, out var entry) && entry.Profile.Version < e.Version) cache.Remove(e.UserId);
                break;
            case ProfileEventKind.RoleChanged:
                cache.RemoveWhereRole(e.RoleName ?? "");
                break;
            case ProfileEventKind.EvictAll:
                cache.Clear();
                break;
        }
        events.Add(e);
    }
}
