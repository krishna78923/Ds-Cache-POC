using Banking.UserProfiles.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Banking.UserProfiles.Messaging;

public sealed class OutboxDispatcherOptions
{
    public string Owner { get; set; } = Environment.MachineName;
    public int BatchSize { get; set; } = 100;
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>A claimed-but-unfinished row becomes claimable again after this (crash recovery, at-least-once).</summary>
    public TimeSpan ClaimTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(1);
}

/// <summary>
/// Transactional-outbox relay. Runs on EVERY silo; rows are claimed atomically so each event is published by
/// one silo at a time. Delivery is at-least-once and possibly out of order: consumers compare versions.
/// </summary>
public sealed class OutboxDispatcher(
    IOutboxStore store, IProfileEventPublisher publisher, IOutboxSignal signal,
    IOptions<OutboxDispatcherOptions> options, ILogger<OutboxDispatcher> log) : BackgroundService
{
    private readonly OutboxDispatcherOptions _o = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var lastPurge = DateTime.UtcNow;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var batch = await store.ClaimBatchAsync(_o.Owner, _o.BatchSize, _o.ClaimTimeout, stop);
                if (batch.Count == 0)
                {
                    await signal.WaitAsync(_o.PollInterval, stop).ConfigureAwait(false);
                }
                else
                {
                    var done = new List<long>(batch.Count);
                    try
                    {
                        foreach (var m in batch)
                        {
                            var evt = ProfileEventJson.Deserialize(m.Payload) with { EventId = m.Id };
                            await publisher.PublishAsync(evt, stop);
                            done.Add(m.Id);
                        }
                    }
                    finally
                    {
                        // Only successfully published rows are acknowledged; the rest are retried after ClaimTimeout.
                        await store.MarkDispatchedAsync(done, CancellationToken.None);
                    }
                }

                if (DateTime.UtcNow - lastPurge > TimeSpan.FromMinutes(10))
                {
                    var purged = await store.PurgeDispatchedAsync(_o.Retention, stop);
                    if (purged > 0) log.LogInformation("Outbox purged {Count} dispatched rows", purged);
                    lastPurge = DateTime.UtcNow;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Outbox dispatch failed; retrying");
                try { await Task.Delay(TimeSpan.FromSeconds(2), stop); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
