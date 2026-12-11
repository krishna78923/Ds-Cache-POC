using Banking.UserProfiles.Contracts;

namespace Banking.UserProfiles.Messaging;

public sealed class OutboxSignal : IOutboxSignal
{
    private readonly SemaphoreSlim _gate = new(0, 1);

    public void Notify()
    {
        try { _gate.Release(); } catch (SemaphoreFullException) { /* already signalled */ }
    }

    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct) => await _gate.WaitAsync(timeout, ct);
}
