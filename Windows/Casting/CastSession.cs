namespace HomeManager.WindowsApp.Casting;

internal static class CastSession
{
    // A fresh control connection leaves the relay's monitoring loop as the only reader
    // of its own socket. Volume and transport commands also work with existing media.
    public static async Task CommandAsync(Receiver[] targets, string command, double volume)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await Task.WhenAll(targets.Select(async target =>
        {
            using var client = new CastClient(target);
            await client.OpenAsync(timeout.Token);
            await client.ControlAsync(command, timeout.Token, volume);
        }));
    }

    public static async Task StreamAsync(Receiver[] targets, Action ready, CancellationToken stop)
    {
        var clients = targets.Select(r => new CastClient(r)).ToArray();
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(stop);
        startup.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            await Task.WhenAll(clients.Select(c => c.OpenAsync(startup.Token)));
            startup.Token.ThrowIfCancellationRequested();
            using var relay = new AudioRelay(clients.Select(c => (c.LocalAddress, c.Target.Address)));
            relay.Start();
            await Task.WhenAll(clients.Select(c => c.LoadAsync(relay.Url(c.LocalAddress, c.Target.Address), startup.Token)));
            while (clients.Any(c => !relay.Receiving(c.Target.Address)))
            {
                if (relay.Failure is Exception error) throw error;
                await Task.Delay(150, startup.Token);
            }
            ready();
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(4), stop);
                if (relay.Failure is Exception error) throw error;
                if (clients.Any(c => !relay.Receiving(c.Target.Address)))
                    throw new IOException("A receiver stopped reading the stream.");
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(TimeSpan.FromSeconds(6));
                await Task.WhenAll(clients.Select(c => c.MonitorAsync(limit.Token)));
            }
        }
        finally
        {
            // The using block closes local capture before any network cleanup.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await Task.WhenAll(clients.Select(async client =>
            {
                try { await client.StopOwnedAsync(limit.Token); }
                catch { /* A receiver that already closed its player cannot acknowledge STOP. */ }
                finally { client.Dispose(); }
            }));
        }
    }
}
