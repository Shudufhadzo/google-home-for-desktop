using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using NAudio.Lame;
using NAudio.Wave;

namespace HomeManager.WindowsApp.Casting;

// One encoder feeds every authorised receiver. No filesystem writes, wildcard bind or URL logging.
internal sealed class AudioRelay : Stream
{
    private readonly CancellationTokenSource closing = new();
    private readonly List<TcpListener> listeners = [];
    private readonly ConcurrentDictionary<TcpClient, Channel<byte[]>> outputs = new();
    private readonly ConcurrentDictionary<TcpClient, IPAddress> streaming = new();
    private readonly Dictionary<IPAddress, string> paths = [];
    private readonly SemaphoreSlim capacity = new(24);
    private WasapiLoopbackCapture? capture;
    private LameMP3FileWriter? writer;
    private Task? pump;
    private volatile Exception? failure;
    public bool Receiving(IPAddress address) => streaming.Values.Contains(address);
    public Exception? Failure => failure;

    public AudioRelay(IEnumerable<(IPAddress Local, IPAddress Remote)> endpoints)
    {
        var pairs = endpoints.ToList();
        foreach (var pair in pairs)
            paths[pair.Remote] = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) + ".mp3";
        try
        {
            foreach (var local in pairs.Select(p => p.Local).Distinct())
            {
                var listener = new TcpListener(local, 0);
                listener.Start(16);
                listeners.Add(listener);
                _ = AcceptAsync(listener, closing.Token);
            }
        }
        catch { Dispose(); throw; }
    }

    public string Url(IPAddress local, IPAddress remote)
        => "http://" + listeners.Single(l => ((IPEndPoint)l.LocalEndpoint).Address.Equals(local)).LocalEndpoint + paths[remote];

    private async Task AcceptAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var peer = await listener.AcceptTcpClientAsync(ct);
                var ip = ((IPEndPoint)peer.Client.RemoteEndPoint!).Address;
                if (paths.TryGetValue(ip, out string? path) && capacity.Wait(0))
                    _ = ServeAsync(peer, ip, path, ct);
                else peer.Dispose();
            }
        }
        catch (Exception e) { if (!ct.IsCancellationRequested) failure = e; }
    }

    private async Task ServeAsync(TcpClient peer, IPAddress ip, string path, CancellationToken ct)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            var stream = peer.GetStream();
            var header = new byte[8192];
            int size = 0;
            while (size < header.Length)
            {
                int read = await stream.ReadAsync(header.AsMemory(size), deadline.Token);
                if (read == 0) return;
                size += read;
                if (header.AsSpan(0,size).IndexOf("\r\n\r\n"u8) >= 0) break;
            }
            if (size == header.Length) return;
            string request = Encoding.ASCII.GetString(header, 0, size);
            bool head = request.StartsWith($"HEAD {path} HTTP/1.", StringComparison.Ordinal);
            if (!head && !request.StartsWith($"GET {path} HTTP/1.", StringComparison.Ordinal)) return;
            await stream.WriteAsync("HTTP/1.0 200 OK\r\nContent-Type: audio/mpeg\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n"u8.ToArray(), deadline.Token);
            if (head) return;
            var chunks = Channel.CreateBounded<byte[]>(32);
            outputs[peer] = chunks;
            await foreach (var chunk in chunks.Reader.ReadAllAsync(ct))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                await stream.WriteAsync(chunk, deadline.Token);
                streaming[peer] = ip;
                deadline.CancelAfter(Timeout.Infinite);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            outputs.TryRemove(peer, out _);
            streaming.TryRemove(peer, out _);
            peer.Dispose();
            capacity.Release();
        }
    }

    internal static WaveFormat EncoderFormat(WaveFormat source)
    {
        var format = source is WaveFormatExtensible ext ? ext.ToStandardWaveFormat() : source;
        if ((format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32) ||
            (format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == 16))
            return format;
        throw new InvalidOperationException("Select a 16-bit PCM or 32-bit floating point audio output.");
    }

    public void Start()
    {
        capture = new WasapiLoopbackCapture();
        var format = EncoderFormat(capture.WaveFormat);
        if (format.Channels > 2 || format.SampleRate is not (32000 or 44100 or 48000))
            throw new InvalidOperationException("Choose a mono or stereo Windows output at 44.1 or 48 kHz.");
        var buffer = new BufferedWaveProvider(format) { ReadFully = true, DiscardOnBufferOverflow = true };
        capture.DataAvailable += (_, data) => buffer.AddSamples(data.Buffer, 0, data.BytesRecorded);
        capture.RecordingStopped += (_, e) => failure = e.Exception ?? new IOException("Audio capture stopped.");
        writer = new LameMP3FileWriter(this, format, 192);
        capture.StartRecording();
        pump = PumpAsync(buffer, writer, closing.Token);
    }

    private async Task PumpAsync(BufferedWaveProvider input, LameMP3FileWriter encoder, CancellationToken ct)
    {
        try
        {
            // Keep Cast alive with silence when WASAPI delivers no packets.
            byte[] pcm = new byte[input.WaveFormat.AverageBytesPerSecond / 10];
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                input.Read(pcm, 0, pcm.Length);
                encoder.Write(pcm, 0, pcm.Length);
            }
        }
        catch (Exception e) { if (!ct.IsCancellationRequested) failure = e; }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (count == 0 || outputs.IsEmpty) return;
        var chunk = buffer.AsSpan(offset, count).ToArray();
        foreach (var output in outputs)
            if (!output.Value.Writer.TryWrite(chunk)) output.Key.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (!disposing || closing.IsCancellationRequested) return;
        closing.Cancel();
        foreach (var listener in listeners) listener.Stop();
        foreach (var client in outputs.Keys) client.Dispose();
        capture?.Dispose();
        pump?.GetAwaiter().GetResult();
        writer?.Dispose();
        base.Dispose(disposing);
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
