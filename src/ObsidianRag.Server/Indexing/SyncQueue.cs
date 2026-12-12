using System.Threading.Channels;
using Microsoft.Extensions.Options;
using ObsidianRag.Server.Options;

namespace ObsidianRag.Server.Indexing;

/// <summary>
/// Coalescing trigger: any number of requests while one is pending collapse into a single sync,
/// because that sync always goes to the newest remote HEAD.
/// </summary>
public sealed class SyncQueue
{
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private int _fullRequested;

    public void Request(string reason, bool full = false)
    {
        if (full) Interlocked.Exchange(ref _fullRequested, 1);
        _signal.Writer.TryWrite(true);
        LastReason = reason;
    }

    public string? LastReason { get; private set; }

    internal async Task<bool> WaitAsync(CancellationToken ct)
    {
        await _signal.Reader.ReadAsync(ct);
        return Interlocked.Exchange(ref _fullRequested, 0) == 1;
    }
}

/// <summary>Single consumer of <see cref="SyncQueue"/>, plus the startup and periodic fallback triggers.</summary>
public sealed class SyncWorker(
    SyncQueue queue,
    IServiceScopeFactory scopes,
    IOptions<VaultOptions> options,
    ILogger<SyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        queue.Request("startup");
        _ = PeriodicAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            bool full;
            try { full = await queue.WaitAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }

            try
            {
                using var scope = scopes.CreateScope();
                var indexer = scope.ServiceProvider.GetRequiredService<VaultIndexer>();
                await indexer.SyncAsync(full, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Recorded in sync_state.last_error; the next trigger retries from the same sha.
                logger.LogError(ex, "Vault sync failed (trigger: {Reason})", queue.LastReason);
            }
        }
    }

    private async Task PeriodicAsync(CancellationToken ct)
    {
        var minutes = options.Value.SyncIntervalMinutes;
        if (minutes <= 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
        try
        {
            while (await timer.WaitForNextTickAsync(ct)) queue.Request("timer");
        }
        catch (OperationCanceledException) { }
    }
}
