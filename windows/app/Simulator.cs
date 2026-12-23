using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Tavoletta;

/// <summary>
/// Finge il servizio di Apple e un iPad con l'app aperta, su una porta locale: serve alla prova senza iPad e ai test.
/// </summary>
sealed class Simulator : IDisposable
{
    public const int SamplesPerFrame = 4, FramesPerSecond = 60;

    /// <summary>iPad di nona generazione in orizzontale, in punti.</summary>
    public static readonly Size Surface = new(1080, 810);

    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly Lock sending = new();
    readonly ManualResetEventSlim ready = new();
    volatile Socket? app;
    RectangleF area;

    /// <summary>Situazioni da provare.</summary>
    public volatile bool Attached = true, Paired = true, AppOpen = true, Answering = true;

    public Simulator()
    {
        listener.Start();
        new Thread(Run) { Name = "iPad simulato", IsBackground = true }.Start();
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>Aspetta che il programma si colleghi e comunichi l'area attiva.</summary>
    public bool WaitReady(int milliseconds) => ready.Wait(milliseconds);

    /// <summary>Come staccare il cavo.</summary>
    public void Unplug() => app?.Dispose();

    public void Dispose()
    {
        listener.Stop();
        Unplug();
    }

    /// <summary>Invia i campioni con il ritmo di un iPad vero: 60 gruppi al secondo da 4 campioni.</summary>
    public void Play(IReadOnlyList<PenSample> stroke)
    {
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < stroke.Count; i += SamplesPerFrame)
        {
            long due = start + i / SamplesPerFrame * Stopwatch.Frequency / FramesPerSecond;
            while (Stopwatch.GetTimestamp() < due) Thread.Sleep(0);
            Send(stroke.Skip(i).Take(SamplesPerFrame));
        }
    }

    public void Send(IEnumerable<PenSample> samples)
    {
        var data = new List<byte>();
        Span<byte> message = stackalloc byte[Protocol.PenSize];
        foreach (var sample in samples) data.AddRange(message[..Protocol.WritePen(message, sample)]);
        Send(data.ToArray());
    }

    public void Send(ReadOnlySpan<byte> data)
    {
        try
        {
            lock (sending) app?.Send(data);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }   // cavo staccato o prova chiusa a metà
    }

    /// <summary>Tre tratti dentro l'area attiva: un cerchio, una linea che si calca e si alleggerisce, una spirale con la penna inclinata.</summary>
    public List<PenSample>[] Drawing()
    {
        double radius = 0.3 * Math.Min(area.Width * Surface.Width, area.Height * Surface.Height);
        return
        [
            Stroke(240, t => (Around(0.25, radius, t), 0.6, Math.PI / 2, 0)),
            Stroke(160, t => (At(0.45 + 0.1 * t, 0.2 + 0.6 * t), Math.Sin(Math.PI * t), Math.PI / 3, 0)),
            Stroke(240, t => (Around(0.75, radius * t, 3 * t), t, Math.PI / 4, 2 * Math.PI * t))
        ];

        PointF At(double u, double v) => new((float)(area.X + area.Width * u), (float)(area.Y + area.Height * v));

        PointF Around(double u, double r, double turns)
        {
            var center = At(u, 0.5);
            return new((float)(center.X + r * Math.Cos(2 * Math.PI * turns) / Surface.Width),
                (float)(center.Y + r * Math.Sin(2 * Math.PI * turns) / Surface.Height));
        }

        static List<PenSample> Stroke(int count, Func<double, (PointF At, double Pressure, double Altitude, double Azimuth)> point) =>
            Enumerable.Range(0, count).Select(i =>
            {
                var p = point(i / (count - 1.0));
                var phase = i == 0 ? PenPhase.Down : i == count - 1 ? PenPhase.Up : PenPhase.Move;
                return new PenSample(phase, p.At.X, p.At.Y, p.Pressure, p.Altitude, p.Azimuth, (ulong)i * 1_000_000 / (SamplesPerFrame * FramesPerSecond));
            }).ToList();
    }

    void Run()
    {
        while (true)
        {
            try
            {
                using var client = listener.AcceptSocket();
                client.NoDelay = true;
                if (AnswerAsAppleService(client)) ServeAsTablet(client);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException or InvalidOperationException)
            {
                if (!listener.Server.IsBound) return;
            }
        }
    }

    /// <summary>Vero se la connessione è diventata il collegamento diretto con l'app.</summary>
    bool AnswerAsAppleService(Socket client)
    {
        var request = UsbMux.Receive(client);
        switch (UsbMux.Get(request, "MessageType")?.Value)
        {
            case "ListDevices":
                // Un telefono visto in Wi-Fi e l'iPad con il cavo: il programma deve scegliere il secondo.
                UsbMux.Send(client, "<dict><key>DeviceList</key><array>" + Device(3, "Network", "telefono")
                    + (Attached ? Device(7, "USB", "ipad") : "") + "</array></dict>");
                return false;
            case "ReadPairRecord":
                UsbMux.Send(client, Paired ? "<dict><key>PairRecordData</key><data>AA==</data></dict>" : Result(2));
                return false;
            case "Connect":
                bool right = UsbMux.Integer(request, "DeviceID") == 7 && UsbMux.Integer(request, "PortNumber") == 0xFC6C;
                bool accepted = right && Paired && AppOpen;
                UsbMux.Send(client, Result(accepted ? 0 : right ? 3 : 2));
                return accepted;
            default:
                UsbMux.Send(client, Result(1));
                return false;
        }

        static string Result(int number) => $"<dict><key>MessageType</key><string>Result</string><key>Number</key><integer>{number}</integer></dict>";

        static string Device(int id, string connection, string udid) =>
            $"<dict><key>DeviceID</key><integer>{id}</integer><key>MessageType</key><string>Attached</string><key>Properties</key><dict>" +
            $"<key>ConnectionType</key><string>{connection}</string><key>DeviceID</key><integer>{id}</integer>" +
            $"<key>SerialNumber</key><string>{udid}</string></dict></dict>";
    }

    void ServeAsTablet(Socket client)
    {
        var buffer = new byte[4096];
        int waiting = 0;
        app = client;
        try
        {
            Span<byte> message = stackalloc byte[Protocol.PenSize];
            Send(message[..Protocol.WriteSurface(message, Surface)]);
            while (true)
            {
                int received = client.Receive(buffer, waiting, buffer.Length - waiting, SocketFlags.None);
                if (received == 0) return;
                waiting += received;
                int position = 0;
                while (Protocol.Read(buffer.AsSpan(position, waiting - position), out var type, out var payload) is > 0 and var size)
                {
                    position += size;
                    if (type == MessageType.Ping && Answering) Send(message[..Protocol.WriteToken(message, MessageType.Pong, Protocol.ReadToken(payload))]);
                    if (type != MessageType.Area) continue;
                    area = Protocol.ReadArea(payload);
                    ready.Set();
                }
                waiting -= position;
                buffer.AsSpan(position, waiting).CopyTo(buffer);
            }
        }
        finally
        {
            ready.Reset();
            app = null;
        }
    }
}
