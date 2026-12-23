using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;

namespace Tavoletta;

enum LinkState { Searching, ServiceMissing, NoDevice, NotPaired, AppClosed, Incompatible, PenRefused, Connected }

/// <summary>
/// Un solo thread dedicato riceve i campioni dall'iPad e muove la penna: nessuna coda, nessun passaggio tra thread.
/// </summary>
sealed class TabletLink : IDisposable
{
    const int PollMicroseconds = 20_000, RetryMs = 500, PingsKept = 100;
    // In condizioni normali arrivano circa 4 campioni per volta: oltre 16 in attesa significa essere in ritardo.
    const int LateBytes = 16 * Protocol.PenSize;

    static readonly long PingEvery = Ticks(100);
    // Windows annulla una penna appoggiata e ferma dopo circa 550 ms (misurato).
    static readonly long RefreshEvery = Ticks(100);
    // L'iPad risponde a ogni ping: se tace così a lungo il collegamento è morto, anche se nessuno l'ha chiuso.
    static readonly long SilenceLimit = Ticks(750);

    readonly int muxPort;
    readonly Func<PenConfig, IPen> createPen;
    readonly Thread thread;
    readonly ManualResetEventSlim stop = new();

    // Usati solo dal thread del collegamento.
    readonly byte[] incoming = new byte[64 * 1024], outgoing = new byte[Protocol.PenSize];
    readonly PenTracker tracker = new();
    readonly FingerTracker fingers = new();
    PenConfig? applied;
    IPen? pen;
    bool areaChanged;
    int skipped;
    long connectedAt, lastPen, lastFingers;
    Mapping? fingerMapping;

    // Scritti dal thread del collegamento, letti dalla finestra.
    readonly double[] roundTrips = new double[PingsKept];
    int roundTripCount;
    long samples;
    volatile Mapping? mapping;
    volatile LinkState state;
    volatile string? problem;

    volatile PenConfig config;

    public TabletLink(PenConfig config, int muxPort = UsbMux.DefaultPort, Func<PenConfig, IPen>? createPen = null)
    {
        this.config = config;
        this.muxPort = muxPort;
        this.createPen = createPen ?? (c => new SyntheticPen(c.Monitor));
        thread = new Thread(Run) { Name = "Collegamento iPad", IsBackground = true, Priority = ThreadPriority.Highest };
        thread.Start();
    }

    /// <summary>Si può sostituire in ogni momento: vale dal messaggio successivo.</summary>
    public PenConfig Config { get => config; set => config = value; }

    public LinkState State => state;

    /// <summary>Dettaglio tecnico per gli stati Incompatible e PenRefused.</summary>
    public string? Problem => problem;

    /// <summary>Area di disegno dell'ultimo iPad collegato, in punti.</summary>
    public Size? Surface => mapping?.Surface;

    /// <summary>Campioni ricevuti dall'avvio.</summary>
    public long Samples => Volatile.Read(ref samples);

    /// <summary>Andata e ritorno in millisecondi, sugli ultimi 100 ping (circa 10 secondi).</summary>
    public (double Median, double P95)? RoundTrip()
    {
        int count = Math.Min(Volatile.Read(ref roundTripCount), PingsKept);
        if (count == 0) return null;
        var sorted = roundTrips.AsSpan(0, count).ToArray();
        Array.Sort(sorted);
        return (sorted[(int)Math.Ceiling(count * 0.5) - 1], sorted[(int)Math.Ceiling(count * 0.95) - 1]);
    }

    public void Dispose()
    {
        stop.Set();
        thread.Join(1000);
    }

    void Run()
    {
        while (!stop.IsSet)
        {
            try
            {
                PreparePen();
                state = ConnectAndServe();
            }
            catch (Exception e) when (e is SocketException or IOException)
            {
                state = LinkState.Searching;
            }
            catch (ProtocolException e)
            {
                (problem, state) = (e.Message, LinkState.Incompatible);
            }
            catch (Win32Exception e)
            {
                (problem, state) = (e.Message, LinkState.PenRefused);
                DropPen();
            }
            stop.Wait(RetryMs);
        }
        DropPen();
    }

    /// <summary>Prova i dispositivi collegati e serve il primo che risponde. Restituisce il motivo per cui non è collegato.</summary>
    LinkState ConnectAndServe()
    {
        List<UsbDevice> devices;
        try
        {
            devices = UsbMux.ListDevices(muxPort);
        }
        catch (Exception e) when (e is SocketException or IOException or ProtocolException)
        {
            return LinkState.ServiceMissing;
        }

        var reason = devices.Count == 0 ? LinkState.NoDevice : LinkState.NotPaired;
        foreach (var device in devices)
        {
            using var socket = UsbMux.Connect(muxPort, device.Id, Protocol.Port);
            if (socket != null && Serve(socket)) return LinkState.Searching;
            if (UsbMux.IsPaired(muxPort, device.Udid)) reason = LinkState.AppClosed;
        }
        return reason;
    }

    /// <summary>Resta qui finché dura il collegamento. Falso se l'app non si è mai presentata.</summary>
    bool Serve(Socket socket)
    {
        bool greeted = false;
        int waiting = 0;
        long heard = connectedAt = Stopwatch.GetTimestamp(), nextPing = connectedAt;
        mapping = null;
        roundTripCount = 0;
        try
        {
            while (!stop.IsSet)
            {
                if (config != applied)
                {
                    PreparePen();
                    if (mapping != null) SetSurface(mapping.Surface);
                }
                if (areaChanged) SendArea(socket);

                long now = Stopwatch.GetTimestamp();
                if (now - heard > SilenceLimit) break;
                if (now >= nextPing)
                {
                    socket.Send(outgoing.AsSpan(0, Protocol.WriteToken(outgoing, MessageType.Ping, (ulong)now)));
                    nextPing = now + PingEvery;
                }
                if (tracker.InContact && now - lastPen > RefreshEvery)
                {
                    tracker.Refresh(pen!);
                    lastPen = now;
                }
                if (fingers.InContact && now - lastFingers > RefreshEvery)
                {
                    fingers.Refresh(pen!);
                    lastFingers = now;
                }

                // L'attesa finisce appena arriva un byte: il limite serve solo a ping e penna ferma.
                if (!socket.Poll(PollMicroseconds, SelectMode.SelectRead)) continue;
                int received = socket.Receive(incoming, waiting, incoming.Length - waiting, SocketFlags.None);
                if (received == 0) break;
                heard = Stopwatch.GetTimestamp();
                waiting += received;
                int used = Consume(incoming.AsSpan(0, waiting));
                waiting -= used;
                incoming.AsSpan(used, waiting).CopyTo(incoming);
                greeted = mapping != null;
            }
        }
        catch (SocketException) { }
        finally
        {
            fingers.Lift(pen!);
            tracker.Reset(pen!);
        }
        return greeted;
    }

    /// <summary>Esegue i messaggi completi e restituisce i byte usati.</summary>
    internal int Consume(ReadOnlySpan<byte> data)
    {
        int position = 0;
        while (true)
        {
            int size = Protocol.Read(data[position..], out var type, out var payload);
            if (size == 0) return position;
            position += size;
            switch (type)
            {
                case MessageType.Pen when mapping is { } map:
                    var sample = Protocol.ReadPen(payload);
                    samples++;
                    lastPen = Stopwatch.GetTimestamp();
                    // In ritardo si saltano movimenti, tanti più quanti sono i messaggi in attesa. "Giù" e "su" mai.
                    if (sample.Phase == PenPhase.Move && skipped < (data.Length - position) / LateBytes)
                    {
                        skipped++;
                        break;
                    }
                    skipped = 0;
                    tracker.Handle(pen!, map, sample);
                    break;

                case MessageType.Fingers when fingerMapping is { } full:
                    lastFingers = Stopwatch.GetTimestamp();
                    fingers.Handle(pen!, full, Protocol.ReadFingers(payload));
                    break;

                case MessageType.Command when mapping != null:
                    pen!.Press(Protocol.ReadCommand(payload));
                    break;

                case MessageType.Pong:
                    long now = Stopwatch.GetTimestamp(), sent = (long)Protocol.ReadToken(payload);
                    if (sent < connectedAt || sent > now) throw new ProtocolException("risposta a un ping mai inviato");
                    roundTrips[roundTripCount % PingsKept] = (now - sent) * 1000.0 / Stopwatch.Frequency;
                    Volatile.Write(ref roundTripCount, roundTripCount + 1);
                    break;

                case MessageType.Surface:
                    SetSurface(Protocol.ReadSurface(payload));
                    state = LinkState.Connected;
                    break;

                default:
                    throw new ProtocolException($"messaggio {type} inatteso");
            }
        }
    }

    void SetSurface(Size surface)
    {
        tracker.Lift(pen!);
        fingers.Lift(pen!);
        mapping = new Mapping(surface, applied!);
        // Le dita usano sempre tutto l'iPad: con un'area attiva piccola il gesto sarebbe ingigantito.
        fingerMapping = new Mapping(surface, applied! with { AreaSize = 1, AreaX = 0.5, AreaY = 0.5 });
        areaChanged = true;
    }

    void SendArea(Socket socket)
    {
        areaChanged = false;
        var map = mapping!;
        socket.Send(outgoing.AsSpan(0, Protocol.WriteArea(outgoing, map.X, map.Y, map.Width, map.Height)));
    }

    /// <summary>Applica le scelte dell'utente. La penna si ricrea solo se cambiano i monitor.</summary>
    void PreparePen()
    {
        var wanted = config;
        if (pen != null && (applied!.Monitor != wanted.Monitor || applied.DisplayVersion != wanted.DisplayVersion))
        {
            tracker.Lift(pen);
            fingers.Lift(pen);
            DropPen();
        }
        pen ??= createPen(wanted);
        applied = wanted;
    }

    void DropPen()
    {
        pen?.Dispose();
        pen = null;
    }

    static long Ticks(int milliseconds) => milliseconds * Stopwatch.Frequency / 1000;
}
