using System.Diagnostics;

namespace HomeManager.WindowsApp.Casting;

internal sealed record CastReading(CastStatus? Status, long Timestamp)
{
    public double? Elapsed => Status?.PositionAfter(Stopwatch.GetElapsedTime(Timestamp));
}

// One reader per selected destination. Never borrow the relay or command sockets.
// Long-running reads, including TLS setup and JSON parsing, run off the UI thread.
internal static class CastObserver
{
    public static async Task ObserveAsync(Receiver target, Action<CastReading> publish, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            using var client = new CastClient(target);
            try
            {
                using (var connect = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    connect.CancelAfter(TimeSpan.FromSeconds(5));
                    await client.OpenAsync(connect.Token).ConfigureAwait(false);
                }
                while (!stop.IsCancellationRequested)
                {
                    CastStatus status;
                    using (var read = CancellationTokenSource.CreateLinkedTokenSource(stop))
                    {
                        read.CancelAfter(TimeSpan.FromSeconds(4));
                        status = await client.ReadStatusAsync(read.Token).ConfigureAwait(false);
                    }
                    publish(new(status, Stopwatch.GetTimestamp()));
                    await Task.Delay(TimeSpan.FromSeconds(2), stop).ConfigureAwait(false);
                }
            }
            catch (Exception) when (stop.IsCancellationRequested) { return; }
            catch (Exception)
            {
                // Media queries can fail even if the receiver provided a fresh level.
                // Reconnect after a failed read: the last frame may be incomplete.
                CastStatus? volumeOnly = client.LastVolume is double level
                    ? new(level, client.LastMuted, null, null, null, null, null, null, null, null, 0)
                    : null;
                publish(new(volumeOnly, Stopwatch.GetTimestamp()));
                try { await Task.Delay(TimeSpan.FromSeconds(3), stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }
}
