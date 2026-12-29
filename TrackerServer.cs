using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HutchTrackerConnector;

/// <summary>How the trackers reach the game now.</summary>
internal enum LinkState { Off, Starting, Listening, ThroughSni, PortTaken }

/// <summary>
/// Answers the trackers of this computer the way SNI and QUsb2Snes do (a WebSocket on port 23074), so that they need no
/// change. When SNI is already there (a tracker opened first starts its own), the game joins it instead, as one of
/// its devices. Only this computer can connect, and only reading is answered: nothing here writes to the game.
/// </summary>
internal sealed class TrackerServer : IDisposable
{
    public const int Port = 23074;
    private const int SniPort = 65398;       // where SNI waits for emulators' scripts
    private const int MostClients = 16, MostText = 0x4000, MostBytes = 0x20000;
    private const string Device = "Triforge";

    private readonly Picture _picture;
    private readonly string _version;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private int _clients;
    private long _lastRead = long.MinValue / 2;

    public TrackerServer(Picture picture, string version, Action<string> log)
    {
        (_picture, _version, _log) = (picture, version, log);
        State = LinkState.Starting;
        _ = Task.Run(Run);
    }

    /// <summary>How the trackers reach the game now.</summary>
    public LinkState State { get; private set; }

    /// <summary>A tracker read the game in the last seconds.</summary>
    public bool IsRead => Environment.TickCount64 - Interlocked.Read(ref _lastRead) < 5000;

    public void Dispose()
    {
        _stop.Cancel();
        State = LinkState.Off;
    }

    private void Now(LinkState state, string line)
    {
        if (_stop.IsCancellationRequested || State == state) return;
        State = state;
        _log(line);
    }

    private async Task Run()
    {
        var stop = _stop.Token;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (!await IsAnswered(stop) && Listen() is { Count: > 0 } listeners)
                {
                    Now(LinkState.Listening, $"Trackers can connect (port {Port}).");
                    try { await Task.WhenAll(listeners.Select(l => Accept(l, stop))); }
                    finally { foreach (var l in listeners) l.Stop(); }
                }
                else if (!await JoinSni(stop))
                {
                    Now(LinkState.PortTaken, $"Another program uses port {Port}: trackers cannot reach the game until it closes.");
                }
                await Task.Delay(2000, stop);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _log($"The link to the trackers stopped: {e.Message}"); }
    }

    // Something else answers on the port already
    private static async Task<bool> IsAnswered(CancellationToken stop)
    {
        using var probe = new TcpClient();
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
        wait.CancelAfter(1000);
        try { await probe.ConnectAsync(IPAddress.Loopback, Port, wait.Token); return true; }
        catch (SocketException) { return false; }
        catch (OperationCanceledException) { stop.ThrowIfCancellationRequested(); return false; }
    }

    private static List<TcpListener> Listen()
    {
        var listeners = new List<TcpListener>();
        // "localhost" is either of them, as the tracker's system likes
        foreach (var address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
        {
            var l = new TcpListener(address, Port) { ExclusiveAddressUse = true };
            try { l.Start(); listeners.Add(l); }
            catch (SocketException) when (address.Equals(IPAddress.IPv6Loopback)) { }   // no IPv6 here: the first is enough
            catch (SocketException) { break; }
        }
        return listeners;
    }

    private async Task Accept(TcpListener listener, CancellationToken stop)
    {
        while (true)
        {
            var client = await listener.AcceptTcpClientAsync(stop);
            _ = Task.Run(() => Serve(client, stop), stop);
        }
    }

    private async Task Serve(TcpClient client, CancellationToken stop)
    {
        using (client)
        {
            try
            {
                if (Interlocked.Increment(ref _clients) > MostClients) return;
                client.NoDelay = true;
                var stream = client.GetStream();
                string key;
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    wait.CancelAfter(5000);
                    key = await ReadKey(stream, wait.Token);
                }
                if (key == null)
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 426 Upgrade Required\r\nUpgrade: websocket\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), stop);
                    return;
                }
                string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), stop);
                using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(20) });
                await Talk(socket, stop);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or WebSocketException or SocketException or ObjectDisposedException) { }
            catch (Exception e) { _log($"A tracker's connection failed: {e.Message}"); }
            finally { Interlocked.Decrement(ref _clients); }
        }
    }

    // The request that opens a WebSocket: its key, null when it is anything else
    private static async Task<string> ReadKey(NetworkStream stream, CancellationToken stop)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (head.Length < 0x4000 && !(head.Length >= 4 && head[^1] == '\n' && head[^2] == '\r' && head[^3] == '\n'))
        {
            if (await stream.ReadAsync(one, stop) == 0) return null;
            head.Append((char)one[0]);
        }
        var lines = head.ToString().Split("\r\n");
        if (!lines[0].StartsWith("GET ", StringComparison.Ordinal)) return null;
        foreach (var line in lines)
            if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase)) return line[18..].Trim();
        return null;
    }

    private async Task Talk(WebSocket socket, CancellationToken stop)
    {
        var buffer = new byte[0x1000];
        var text = new MemoryStream();
        while (socket.State == WebSocketState.Open)
        {
            var part = await socket.ReceiveAsync(buffer, stop);
            if (part.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, stop);
                return;
            }
            if (part.MessageType != WebSocketMessageType.Text) continue;   // (the bytes of a write, not taken)
            text.Write(buffer, 0, part.Count);
            if (text.Length > MostText) return;
            if (!part.EndOfMessage) continue;
            var asked = Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
            text.SetLength(0);
            if (Parse(asked) is not var (opcode, operands)) continue;

            string[] results = opcode switch
            {
                "DeviceList" => new[] { Device },
                "AppVersion" => new[] { $"{Device}-{_version}" },
                "Info" => new[] { _version, Device, _picture.Title ?? "", "NO_FILE_CMD", "NO_CONTROL_CMD", "NO_ROM_WRITE" },
                _ => null,
            };
            if (results != null)
                await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { Results = results }), WebSocketMessageType.Text, true, stop);
            // trackers know an answer by its size: what cannot be read gets none, as with a console
            else if (opcode == "GetAddress" && Read(operands) is { } bytes)
                await socket.SendAsync(bytes, WebSocketMessageType.Binary, true, stop);
        }
    }

    private static (string Opcode, string[] Operands)? Parse(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("Opcode", out var opcode)) return null;
            if (json.RootElement.TryGetProperty("Space", out var space) && space.ToString() is not ("SNES" or "")) return null;
            var operands = json.RootElement.TryGetProperty("Operands", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(o => o.ToString()).ToArray() : Array.Empty<string>();
            return (opcode.ToString(), operands);
        }
        catch (JsonException) { return null; }
    }

    // Pairs of an address and a size, in hexadecimal; all their bytes in one answer
    private byte[] Read(string[] operands)
    {
        if (operands.Length < 2 || operands.Length % 2 != 0) return null;
        var all = new MemoryStream();
        for (int i = 0; i < operands.Length; i += 2)
        {
            if (!int.TryParse(operands[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int address)
                || !int.TryParse(operands[i + 1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int size)
                || address < 0 || size <= 0 || size > MostBytes - all.Length
                || _picture.Read(address, size) is not { } bytes) return null;
            all.Write(bytes);
        }
        Interlocked.Exchange(ref _lastRead, Environment.TickCount64);
        return all.ToArray();
    }

    // SNI is there: the game joins it as an emulator's script would, a line for each question and each answer
    private async Task<bool> JoinSni(CancellationToken stop)
    {
        using var client = new TcpClient();
        try
        {
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                wait.CancelAfter(1000);
                await client.ConnectAsync(IPAddress.Loopback, SniPort, wait.Token);
            }
            client.NoDelay = true;
            using var stream = client.GetStream();
            using var lines = new StreamReader(stream, Encoding.ASCII);
            bool joined = false;
            while (await lines.ReadLineAsync(stop) is { } line)
            {
                if (!joined) Now(LinkState.ThroughSni, "SNI is running: the game joined it as a device.");
                joined = true;
                var q = line.Split('|');
                string answer = q[0] switch
                {
                    "Version" => "Version|SNI Connector|4|Bizhawk\n",   // (the name that has SNI take plain bytes)
                    "Read" when q.Length >= 3 => Hex(q) + "\n",
                    _ => null,
                };
                if (answer != null) await stream.WriteAsync(Encoding.ASCII.GetBytes(answer), stop);
            }
            State = LinkState.Starting;
            return joined;
        }
        catch (Exception e) when (e is SocketException or IOException) { return false; }
        catch (OperationCanceledException) { stop.ThrowIfCancellationRequested(); return false; }
    }

    // SNI always waits for an answer: zeros for what cannot be read
    private string Hex(string[] q)
    {
        if (!int.TryParse(q[1], out int at) || !int.TryParse(q[2], out int size) || at < 0 || size <= 0 || size > MostBytes) return "";
        int address = (q.Length > 3 ? q[3] : "") switch
        {
            "WRAM" => 0xF50000 + at,
            "CARTROM" => at,
            "CARTRAM" => -1,
            _ => at is >= 0x7E0000 and < 0x800000 ? at - 0x7E0000 + 0xF50000
                : (at & 0x8000) != 0 ? (at >> 16 & 0x7F) << 15 | at & 0x7FFF : -1,
        };
        var bytes = address < 0 ? null : _picture.Read(address, size);
        if (bytes != null) Interlocked.Exchange(ref _lastRead, Environment.TickCount64);
        return Convert.ToHexString(bytes ?? new byte[size]);
    }
}
