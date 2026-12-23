using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Tavoletta;

// Uso: dotnet run --project windows/test

static class Test
{
    static readonly PenConfig Config = new(new Rectangle(0, 0, 2560, 1440), 1, 0.5, 0.5, 1, 0);
    static readonly Size Ipad = Simulator.Surface;
    static int failures;

    static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Run("protocollo: byte identici ai vettori comuni con Swift", GoldenVectors);
        Run("protocollo: codifica e decodifica", RoundTrip);
        Run("protocollo: messaggi spezzati e attaccati", Fragments);
        Run("protocollo: messaggi non validi rifiutati", Invalid);
        Run("protocollo: byte casuali, nessun errore imprevisto", Fuzz);
        Run("inclinazione: valori noti", TiltTable);
        Run("inclinazione: ritorno agli angoli di partenza", TiltInverse);
        Run("area attiva: i cerchi restano cerchi su ogni monitor", Circles);
        Run("pressione: estremi e curva", Pressure);
        Run("impostazioni: limiti e file rovinati", SettingsFile);
        Run("contatti: ogni giù ha il suo su", Contacts);
        Run("contatti: tratti fuori dall'area attiva", OutsideArea);
        // Ognuno ha il suo iPad simulato: insieme durano quanto il più lento.
        var threads = new (string Name, Action Test)[]
        {
            ("collegamento: tre tratti completi, nessuna allocazione", FullSession),
            ("collegamento: penna ferma tenuta viva", Stationary),
            ("collegamento: cavo staccato, penna su e nuovo collegamento", Unplug),
            ("collegamento: iPad muto, penna su", Silence),
            ("collegamento: arretrato unito senza perdere giù e su", Backlog),
            ("collegamento: impostazioni cambiate in corsa", LiveSettings),
            ("collegamento: penna rifiutata da Windows e ricreata", Refused),
            ("collegamento: messaggi per ogni problema", Problems),
            ("collegamento: due dita, annulla e ripeti", Fingers),
            ("collegamento: cavo staccato con le dita appoggiate", FingersUnplugged),
        }.Select(t => new Thread(() => Run(t.Name, t.Test))).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Console.WriteLine(failures == 0 ? "\nTutti i test superati." : $"\nTest falliti: {failures}");
        return failures == 0 ? 0 : 1;
    }

    static void Run(string name, Action test)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            test();
            Console.WriteLine($"ok      {name} ({Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms)");
        }
        catch (Exception e)
        {
            Interlocked.Increment(ref failures);
            Console.WriteLine($"ERRORE  {name}\n        {e}");
        }
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void Near(double actual, double expected, double tolerance, string what) =>
        Check(Math.Abs(actual - expected) <= tolerance, $"{what}: {actual} invece di {expected}");

    static double Radians(double degrees) => degrees * Math.PI / 180;

    // ---- protocollo

    static void GoldenVectors()
    {
        var vectors = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "vettori.txt"))
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => line.Split(' ', 2))
            .ToDictionary(parts => parts[0], parts => Convert.FromHexString(parts[1].Replace(" ", "")));
        Check(vectors.Count == 7, "servono 7 vettori");

        var pen = new PenSample(PenPhase.Move, 0.25, 0.75, 0.6, Radians(30), Radians(270), 1234567890123);
        const ulong token = 0x0102030405060708;
        var buffer = new byte[Protocol.PenSize];

        Same("superficie", Protocol.WriteSurface(buffer, new Size(1080, 810)));
        Same("penna", Protocol.WritePen(buffer, pen));
        Same("ping", Protocol.WriteToken(buffer, MessageType.Ping, token));
        Same("pong", Protocol.WriteToken(buffer, MessageType.Pong, token));
        Same("area", Protocol.WriteArea(buffer, 0, 0.125, 1, 0.75));
        Same("dita", Protocol.WriteFingers(buffer, new FingerSample(PenPhase.Move, 0.25, 0.75, 1, 0)));
        Same("comando", Protocol.WriteCommand(buffer, Shortcut.Redo));
        var two = Protocol.ReadFingers(Payload("dita", MessageType.Fingers));
        Check(two is { Phase: PenPhase.Move, X2: 1, Y2: 0 }, "dita lette male");
        Near(two.X1, 0.25, 1e-5, "x del primo dito");
        Near(two.Y1, 0.75, 1e-5, "y del primo dito");
        Check(Protocol.ReadCommand(Payload("comando", MessageType.Command)) == Shortcut.Redo, "comando letto male");

        Check(Protocol.ReadSurface(Payload("superficie", MessageType.Surface)) == new Size(1080, 810), "superficie letta male");
        Check(Protocol.ReadToken(Payload("ping", MessageType.Ping)) == token, "ping letto male");
        Check(Protocol.ReadToken(Payload("pong", MessageType.Pong)) == token, "pong letto male");
        var read = Protocol.ReadPen(Payload("penna", MessageType.Pen));
        Check(read.Phase == PenPhase.Move && read.TimeUs == pen.TimeUs, "fase o istante letti male");
        Near(read.X, 0.25, 1e-5, "x");
        Near(read.Y, 0.75, 1e-5, "y");
        Near(read.Pressure, 0.6, 1e-5, "pressione");
        Near(read.Altitude, Radians(30), 1e-4, "altitudine");
        Near(read.Azimuth, Radians(270), 1e-4, "azimut");

        void Same(string name, int size) => Check(vectors[name].AsSpan().SequenceEqual(buffer.AsSpan(0, size)),
            $"{name}: {Convert.ToHexString(buffer, 0, size)} invece di {Convert.ToHexString(vectors[name])}");

        ReadOnlySpan<byte> Payload(string name, MessageType expected)
        {
            int size = Protocol.Read(vectors[name], out var type, out var payload);
            Check(size == vectors[name].Length && type == expected, $"{name}: intestazione letta male");
            return payload;
        }
    }

    static void RoundTrip()
    {
        var buffer = new byte[Protocol.PenSize];
        foreach (var phase in Enum.GetValues<PenPhase>())
            for (int i = 0; i <= 1000; i++)
            {
                double t = i / 1000.0;
                var sent = new PenSample(phase, t, 1 - t, t, t * Math.PI / 2, t * 2 * Math.PI, (ulong)i * 1_000_000_007);
                Check(Protocol.Read(buffer.AsSpan(0, Protocol.WritePen(buffer, sent)), out var type, out var payload) == Protocol.PenSize, "lunghezza");
                var got = Protocol.ReadPen(payload);
                Check(type == MessageType.Pen && got.Phase == phase && got.TimeUs == sent.TimeUs, "fase o istante");
                Near(got.X, sent.X, 0.51 / 65535, "x");
                Near(got.Y, sent.Y, 0.51 / 65535, "y");
                Near(got.Pressure, sent.Pressure, 0.51 / 65535, "pressione");
                Near(got.Altitude, sent.Altitude, 0.51 / 65535 * Math.PI / 2, "altitudine");
                // 360 gradi e 0 gradi sono lo stesso angolo.
                Near(Math.IEEERemainder(got.Azimuth - sent.Azimuth, 2 * Math.PI), 0, 0.51 / 65536 * 2 * Math.PI, "azimut");
            }

        // Valori fuori scala: limitati, mai "avvolti" dall'altra parte dello schermo.
        Protocol.WritePen(buffer, new PenSample(PenPhase.Down, -0.5, 1.5, 7, 9, -Math.PI / 2, 0));
        var clamped = Protocol.ReadPen(buffer.AsSpan(Protocol.HeaderSize));
        Check(clamped is { X: 0, Y: 1, Pressure: 1 }, "valori fuori scala non limitati");
        Near(clamped.Azimuth, 1.5 * Math.PI, 1e-4, "azimut negativo");
    }

    static void Fragments()
    {
        var stream = new byte[2 * Protocol.PenSize];
        int first = Protocol.WriteToken(stream, MessageType.Pong, 42);
        int total = first + Protocol.WritePen(stream.AsSpan(first), default);
        for (int length = 0; length < first; length++)
            Check(Protocol.Read(stream.AsSpan(0, length), out _, out _) == 0, $"{length} byte non bastano");
        for (int length = first; length < total; length++)
        {
            Check(Protocol.Read(stream.AsSpan(0, length), out var type, out _) == first && type == MessageType.Pong, "primo messaggio");
            Check(Protocol.Read(stream.AsSpan(first, length - first), out _, out _) == 0, "secondo messaggio incompleto");
        }
        Check(Protocol.Read(stream.AsSpan(first, total - first), out var last, out _) == Protocol.PenSize && last == MessageType.Pen, "secondo messaggio");
    }

    static void Invalid()
    {
        byte[][] wrong =
        [
            [0, 3, 8, 0], [1, 3, 8, 0],                 // versione
            [2, 0, 0, 0], [2, 8, 8, 0], [2, 255, 8, 0], // tipo
            [2, 3, 7, 0], [2, 3, 9, 0], [2, 2, 19, 1], [2, 1, 255, 255], [2, 6, 8, 0], [2, 7, 2, 0], // lunghezza
        ];
        foreach (var header in wrong)
            Refuses(() => Protocol.Read(header, out _, out _), Convert.ToHexString(header));
        Refuses(() => Protocol.ReadPen(new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }), "fase 3");
        Refuses(() => Protocol.ReadFingers(new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0 }), "fase 3 delle dita");
        Refuses(() => Protocol.ReadCommand(new byte[] { 0 }), "comando 0");
        Refuses(() => Protocol.ReadCommand(new byte[] { 3 }), "comando 3");
        Refuses(() => Protocol.ReadSurface(new byte[] { 0, 0, 10, 0 }), "larghezza zero");
        Refuses(() => Protocol.ReadSurface(new byte[] { 10, 0, 0, 0 }), "altezza zero");
    }

    static void Refuses(Action action, string what)
    {
        try
        {
            action();
        }
        catch (ProtocolException)
        {
            return;
        }
        throw new Exception($"accettato: {what}");
    }

    static void Fuzz()
    {
        var random = new Random(1);
        var data = new byte[64];
        for (int i = 0; i < 200_000; i++)
        {
            random.NextBytes(data);
            data[0] = 2;                        // altrimenti quasi tutto si ferma alla versione
            data[1] = (byte)random.Next(9);
            if (random.Next(2) == 0) (data[2], data[3]) = ((byte)(data[1] switch { 1 => 4, 2 => 19, 6 => 9, 7 => 1, _ => 8 }), 0);
            try
            {
                int size = Protocol.Read(data.AsSpan(0, random.Next(65)), out var type, out var payload);
                if (size == 0) continue;
                if (type == MessageType.Surface) Protocol.ReadSurface(payload);
                if (type == MessageType.Fingers) Protocol.ReadFingers(payload);
                if (type == MessageType.Command) Protocol.ReadCommand(payload);
                if (type != MessageType.Pen) continue;
                var s = Protocol.ReadPen(payload);
                Check(s is { X: >= 0 and <= 1, Y: >= 0 and <= 1, Pressure: >= 0 and <= 1, Altitude: >= 0 and <= Math.PI / 2, Azimuth: >= 0 and < 2 * Math.PI }, $"{s}");
            }
            catch (ProtocolException) { }
        }
    }

    // ---- inclinazione, area, pressione

    static void TiltTable()
    {
        foreach (var (altitude, azimuth, x, y) in new[]
        {
            (90, 0, 0, 0), (90, 137, 0, 0),
            (30, 0, 60, 0), (30, 90, 0, 60), (30, 180, -60, 0), (30, 270, 0, -60),
            (60, 0, 30, 0), (45, 45, 35, 35), (45, 225, -35, -35), (45, 315, 35, -35),
            (0, 0, 89, 0),
        })
            Check(Tilt.FromAngles(Radians(altitude), Radians(azimuth)) == (x, y),
                $"altitudine {altitude}, azimut {azimuth}: {Tilt.FromAngles(Radians(altitude), Radians(azimuth))} invece di ({x}, {y})");
    }

    static void TiltInverse()
    {
        for (int altitude = 20; altitude <= 80; altitude += 5)
            for (int azimuth = 0; azimuth < 360; azimuth += 5)
            {
                var (x, y) = Tilt.FromAngles(Radians(altitude), Radians(azimuth));
                double slopeX = Math.Tan(Radians(x)), slopeY = Math.Tan(Radians(y));
                Near(Math.Atan2(1, Math.Sqrt(slopeX * slopeX + slopeY * slopeY)), Radians(altitude), Radians(1), $"altitudine da {altitude}/{azimuth}");
                // Vicino alla verticale l'arrotondamento al grado pesa di più sulla direzione.
                Near(Math.IEEERemainder(Math.Atan2(slopeY, slopeX) - Radians(azimuth), 2 * Math.PI), 0, Radians(altitude > 60 ? 5 : 2), $"azimut da {altitude}/{azimuth}");
            }
    }

    static void Circles()
    {
        Rectangle[] monitors = [new(0, 0, 2560, 1440), new(-1920, 191, 1920, 1080), new(2560, -400, 1080, 1920), new(0, 0, 3440, 1440), new(0, 0, 1024, 768)];
        Size[] surfaces = [Ipad, new(1194, 834), new(810, 1080)];
        foreach (var monitor in monitors)
            foreach (var surface in surfaces)
                foreach (double size in new[] { 1, 0.5, 0.2 })
                    foreach (double at in new[] { 0, 0.5, 1 })
                    {
                        var map = new Mapping(surface, new PenConfig(monitor, size, at, 1 - at, 1, 0));
                        string what = $"{monitor} {surface} {size} {at}";
                        Check(map.X >= 0 && map.Y >= 0 && map.X + map.Width <= 1 + 1e-12 && map.Y + map.Height <= 1 + 1e-12, $"area fuori dall'iPad: {what}");
                        Near(Math.Max(map.Width, map.Height), size, 1e-12, $"area non massima: {what}");

                        // Un cerchio di 100 punti sull'iPad: stessi pixel di raggio in ogni direzione.
                        var center = map.ToMonitor(0.5, 0.5);
                        double radius = 0;
                        for (int degrees = 0; degrees < 360; degrees += 15)
                        {
                            var (u, v) = map.ToMonitor(0.5 + 100 * Math.Cos(Radians(degrees)) / surface.Width, 0.5 + 100 * Math.Sin(Radians(degrees)) / surface.Height);
                            double pixels = Math.Sqrt(Math.Pow((u - center.U) * monitor.Width, 2) + Math.Pow((v - center.V) * monitor.Height, 2));
                            if (degrees == 0) radius = pixels;
                            Near(pixels, radius, 1e-9, $"cerchio deformato: {what}");
                        }
                        Check(map.ToMonitor(map.X, map.Y) == (0, 0), $"angolo in alto a sinistra: {what}");
                        Near(map.ToMonitor(map.X + map.Width, map.Y + map.Height).U, 1, 1e-9, $"bordo destro: {what}");
                    }
    }

    static void Pressure()
    {
        foreach (double gamma in new[] { 0.3, 1, 3 })
        {
            var map = new Mapping(Ipad, Config with { Gamma = gamma });
            Check(map.ToPressure(0) == 1 && map.ToPressure(1) == 1024, $"estremi con curva {gamma}");
            for (int i = 1; i <= 1000; i++)
                Check(map.ToPressure(i / 1000.0) >= map.ToPressure((i - 1) / 1000.0), $"non crescente con curva {gamma}");
        }
        Check(new Mapping(Ipad, Config).ToPressure(0.5) == 512, "curva neutra");
        Check(new Mapping(Ipad, Config with { Gamma = 0.5 }).ToPressure(0.25) == 512, "curva morbida");
    }

    static void SettingsFile()
    {
        var wild = Settings.Parse("""{ "Monitor": null, "AreaSize": -4, "AreaX": 7, "AreaY": 1e300, "PressureGamma": 0, "Sconosciuta": 1 }""");
        Check(wild == new Settings { AreaSize = Settings.MinArea, AreaX = 1, AreaY = 1, PressureGamma = 1 / Settings.MaxGamma }, $"{wild}");
        Check(Settings.Parse("{}") == new Settings() && Settings.Parse("null") == new Settings(), "valori mancanti");
        var saved = new Settings { Monitor = @"\\.\DISPLAY1", AreaSize = 0.7, AreaX = 0.1, AreaY = 0.9, PressureGamma = 1.5 };
        Check(Settings.Parse(System.Text.Json.JsonSerializer.Serialize(saved)) == saved, "andata e ritorno");
        Check(new Settings { Monitor = "monitor scollegato" }.FindScreen().Primary, "monitor mancante");
        foreach (string broken in new[] { "", "{", "[]", """{ "AreaSize": "grande" }""" })
            try
            {
                Settings.Parse(broken);
                throw new Exception($"accettato: {broken}");
            }
            catch (System.Text.Json.JsonException) { }
    }

    // ---- contatti

    static PenSample Sample(PenPhase phase, double x = 0.5, double y = 0.5) => new(phase, x, y, 0.5, Math.PI / 2, 0, 0);

    static string Track(params PenSample[] samples)
    {
        var pen = new RecordingPen();
        var tracker = new PenTracker();
        var map = new Mapping(Ipad, Config);
        foreach (var sample in samples) tracker.Handle(pen, map, sample);
        tracker.Reset(pen);
        pen.CheckSequence();
        return pen.Sequence;
    }

    static void Contacts()
    {
        const PenPhase down = PenPhase.Down, move = PenPhase.Move, up = PenPhase.Up;
        Expect("DUUS", down, move, up);         // l'ultimo punto arriva come movimento, poi il "su"
        Expect("DUS", down, up);
        Expect("DS", down);                     // collegamento finito a penna giù
        Expect("DSDUS", down, down, up);        // "su" mancante
        Expect("", up);
        Expect("DUS", move, up);                // ricollegamento a penna appoggiata
        Expect("DUSDUS", down, up, down, up);
        Expect("DUS", down, up, up);

        static void Expect(string expected, params PenPhase[] phases)
        {
            string actual = Track(phases.Select(phase => Sample(phase)).ToArray());
            Check(actual == expected, $"{string.Join(' ', phases)}: {actual} invece di {expected}");
        }
    }

    static void OutsideArea()
    {
        // iPad 4:3 su monitor 16:9: l'area attiva va da y 0.125 a y 0.875.
        Check(Track(Sample(PenPhase.Down, 0.5, 0.05), Sample(PenPhase.Move), Sample(PenPhase.Up)) == "", "tratto iniziato fuori");
        Check(Track(Sample(PenPhase.Down, 0.5, 0.05), Sample(PenPhase.Up), Sample(PenPhase.Down), Sample(PenPhase.Up)) == "DUS", "tratto successivo");
        Check(Track(Sample(PenPhase.Down, 0.5, 0.12), Sample(PenPhase.Up)) == "DUS", "tratto iniziato appena oltre il bordo");

        var pen = new RecordingPen();
        var tracker = new PenTracker();
        var map = new Mapping(Ipad, Config);
        tracker.Handle(pen, map, Sample(PenPhase.Down));
        tracker.Handle(pen, map, Sample(PenPhase.Move, 0.5, 0));
        Check(pen.Log[^1] is { Contact: Contact.Update, V: 0 }, "un tratto che esce resta sul bordo");
    }

    // ---- collegamento completo con l'iPad simulato

    static void FullSession()
    {
        using var ipad = new Simulator();
        var pen = new RecordingPen();
        using var link = new TabletLink(Config, ipad.Port, _ => pen);
        Check(ipad.WaitReady(3000), "nessun collegamento");
        var strokes = ipad.Drawing();
        foreach (var stroke in strokes) ipad.Play(stroke);
        Until(() => link.Samples == strokes.Sum(s => s.Count) && pen.Log.Count > 0 && pen.Log[^1].Contact == Contact.Up, "campioni mancanti");

        Check(link.State == LinkState.Connected && link.Surface == Ipad, "stato");
        pen.CheckSequence();
        Check(pen.Log.Count(e => e.Contact == Contact.Down) == 3 && pen.Log.Count(e => e.Contact == Contact.Up) == 3, "tre tratti");
        Check(pen.Log.Count == strokes.Sum(s => s.Count) + 3, $"{pen.Log.Count} contatti: ogni campione deve produrne uno, più i tre su");
        Check(link.RoundTrip() is { Median: > 0 and < 50 }, "ping non misurato");
        // Dopo il primo tratto (compilazione del codice) ricezione, ping e iniezione non devono più allocare.
        long allocated = pen.Log[^1].Allocated - pen.Log[strokes[0].Count + 1].Allocated;
        Check(allocated == 0, $"{allocated} byte allocati durante il disegno");
    }

    static void Stationary()
    {
        using var ipad = new Simulator();
        var pen = new RecordingPen();
        using var link = new TabletLink(Config, ipad.Port, _ => pen);
        Check(ipad.WaitReady(3000), "nessun collegamento");
        ipad.Send([Sample(PenPhase.Down)]);
        Thread.Sleep(1500);
        var log = pen.Log.ToArray();
        Check(log.Length > 8 && log[0].Contact == Contact.Down && log.Skip(1).All(e => e.Contact == Contact.Update), "la penna doveva restare giù");
        double longest = log.Zip(log.Skip(1), (a, b) => Stopwatch.GetElapsedTime(a.Time, b.Time).TotalMilliseconds).Max();
        Check(longest < 300, $"{longest:F0} ms senza aggiornare la penna");
    }

    static byte[] Message(PenPhase phase, double x1 = 0.4, double y1 = 0.5, double x2 = 0.6, double y2 = 0.5)
    {
        var data = new byte[Protocol.FingersSize];
        Protocol.WriteFingers(data, new FingerSample(phase, x1, y1, x2, y2));
        return data;
    }

    static byte[] Message(Shortcut shortcut)
    {
        var data = new byte[Protocol.HeaderSize + 1];
        Protocol.WriteCommand(data, shortcut);
        return data;
    }

    static void Fingers()
    {
        using var ipad = new Simulator();
        var pen = new RecordingPen();
        // Area della penna ridotta: le dita devono usare comunque tutto l'iPad.
        using var link = new TabletLink(Config with { AreaSize = 0.5, AreaX = 0 }, ipad.Port, _ => pen);
        Check(ipad.WaitReady(3000), "nessun collegamento");
        ipad.Send(Message(PenPhase.Down));
        ipad.Send(Message(PenPhase.Move, 0.3, 0.5, 0.7, 0));
        Until(() => pen.Gestures.ToArray() is { Length: >= 2 } g && g[1].Contact == Contact.Update, "dita giù");
        var move = pen.Gestures.ToArray()[1];
        Near(move.U1, 0.3, 1e-4, "primo dito");
        Near(move.V1, 0.5, 1e-4, "primo dito");
        Check(move.V2 == 0, "il dito fuori dal monitor resta sul bordo");
        Thread.Sleep(600);
        Check(pen.Gestures.ToArray() is { Length: > 4 } still && still.Skip(1).All(g => g.Contact == Contact.Update), "dita ferme non tenute vive");
        ipad.Send(Message(PenPhase.Up));
        ipad.Send(Message(PenPhase.Up));
        ipad.Send(Message(Shortcut.Undo));
        ipad.Send(Message(Shortcut.Redo));
        Until(() => pen.Pressed.ToArray() is [Shortcut.Undo, Shortcut.Redo], "annulla e ripeti");
        var all = pen.Gestures.ToArray();
        Check(all.Count(g => g.Contact == Contact.Up) == 1 && all[^1].Contact == Contact.Up, "un solo su");
        Check((all[^1].U1, all[^1].V2) == (all[^2].U1, all[^2].V2), "il su deve restare nell'ultimo punto");
        Check(pen.Log.Count == 0, "la penna non doveva muoversi");
    }

    static void FingersUnplugged()
    {
        using var ipad = new Simulator();
        var pen = new RecordingPen();
        using var link = new TabletLink(Config, ipad.Port, _ => pen);
        Check(ipad.WaitReady(3000), "nessun collegamento");
        ipad.Send(Message(PenPhase.Down));
        Until(() => pen.Gestures.Count == 1, "dita giù");
        ipad.Unplug();
        Until(() => pen.Gestures.ToArray()[^1].Contact == Contact.Up, "dita su");
    }

    static void Unplug()
    {
        using var ipad = new Simulator();
        var pen = new RecordingPen();
        using var link = new TabletLink(Config, ipad.Port, _ => pen);
        Check(ipad.WaitReady(3000), "nessun collegamento");
        ipad.Send([Sample(PenPhase.Down), Sample(PenPhase.Move)]);
        Until(() => pen.Sequence == "DU", "penna giù");
        long cut = Stopwatch.GetTimestamp();
        ipad.Unplug();
        Until(() => pen.Sequence == "DUS", "penna su");
        double delay = Stopwatch.GetElapsedTime(cut, pen.Log[^1].Time).TotalMilliseconds;
        Check(delay < 50, $"penna sollevata dopo {delay:F1} ms");

        Until(() => link.State == LinkState.Connected && ipad.WaitReady(0), "ricollegamento");
        ipad.Send([Sample(PenPhase.Down), Sample(PenPhase.Up)]);
        Until(() => pen.Sequence == "DUSDUS", "tratto dopo il ricollegamento");
    }

    static void Silence()
    {
        using var ipad = new Simulator();
        var pen = new RecordingPen();
        using var link = new TabletLink(Config, ipad.Port, _ => pen);
        Check(ipad.WaitReady(3000), "nessun collegamento");
        ipad.Send([Sample(PenPhase.Down)]);
        ipad.Answering = false;
        long start = Stopwatch.GetTimestamp();
        Until(() => pen.Sequence.EndsWith('S'), "penna su");
        double delay = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Check(delay is > 500 and < 1000, $"penna sollevata dopo {delay:F0} ms");
    }

    static void Backlog()
    {
        using var ipad = new Simulator();
        var pen = new RecordingPen();
        using var link = new TabletLink(Config, ipad.Port, _ => pen);
        Check(ipad.WaitReady(3000), "nessun collegamento");

        // Quattro tratti da 200 campioni consegnati tutti insieme, come dopo un blocco del cavo.
        var strokes = Enumerable.Range(0, 4).Select(n => Enumerable.Range(0, 200).Select(i =>
            Sample(i == 0 ? PenPhase.Down : i == 199 ? PenPhase.Up : PenPhase.Move, 0.1 + 0.2 * n + i * 0.0005)).ToList()).ToList();
        pen.Hold.Reset();
        ipad.Send([Sample(PenPhase.Down, 0.01), Sample(PenPhase.Up, 0.01)]);    // il thread si ferma qui
        Until(() => pen.Holding, "penna ferma");
        ipad.Send(strokes.SelectMany(s => s));
        Thread.Sleep(50);
        pen.Hold.Set();
        Until(() => link.Samples == 802 && pen.Sequence.EndsWith('S') && pen.Sequence.Count(c => c == 'S') == 5, "arretrato");

        pen.CheckSequence();
        var log = pen.Log.Skip(3).ToList();
        Check(log.Count(e => e.Contact == Contact.Down) == 4, "giù perso");
        Check(log.Count < 400, $"{log.Count} contatti: l'arretrato non è stato unito");
        Check(log.Zip(log.Skip(1)).All(p => p.Second.U >= p.First.U), "ordine cambiato");
        foreach (var stroke in strokes)
        {
            var last = new Mapping(Ipad, Config).ToMonitor(stroke[^1].X, 0.5).U;
            Check(log.Any(e => e.Contact == Contact.Up && Math.Abs(e.U - last) < 1e-4), "ultimo punto del tratto perso");
        }
    }

    static void LiveSettings()
    {
        using var ipad = new Simulator();
        var pens = new List<RecordingPen>();
        using var link = new TabletLink(Config, ipad.Port, _ => { pens.Add(new RecordingPen()); return pens[^1]; });
        Check(ipad.WaitReady(3000), "nessun collegamento");
        var before = ipad.Drawing()[0][0];

        link.Config = Config with { AreaSize = 0.5 };
        Until(() => ipad.Drawing()[0][0] != before, "l'iPad non ha ricevuto la nuova area");
        Check(pens.Count == 1, "la penna non andava ricreata");

        ipad.Send([Sample(PenPhase.Down)]);
        Until(() => pens[0].Sequence == "D", "penna giù");
        link.Config = link.Config with { Monitor = new Rectangle(-1920, 191, 1920, 1080) };
        Until(() => pens.Count == 2, "la penna andava ricreata sul nuovo monitor");
        Check(pens[0].Sequence.EndsWith('S') && pens[0].Disposed, "la vecchia penna andava sollevata e distrutta");
        ipad.Send([Sample(PenPhase.Move)]);
        Until(() => pens[1].Sequence.StartsWith('D'), "il tratto riprende sulla nuova penna");
    }

    static void Refused()
    {
        using var ipad = new Simulator();
        var pens = new List<RecordingPen>();
        using var link = new TabletLink(Config, ipad.Port, _ => { pens.Add(new RecordingPen()); return pens[^1]; });
        Check(ipad.WaitReady(3000), "nessun collegamento");
        pens[0].Refuse = true;
        ipad.Send([Sample(PenPhase.Down)]);
        Until(() => link.State == LinkState.PenRefused && link.Problem != null, "stato");
        Until(() => link.State == LinkState.Connected && pens.Count == 2 && ipad.WaitReady(0), "nuova penna");
        Check(pens[0].Disposed, "la penna rifiutata andava distrutta");
        ipad.Send([Sample(PenPhase.Down), Sample(PenPhase.Up)]);
        Until(() => pens[1].Sequence == "DUS", "tratto con la nuova penna");
    }

    static void Problems()
    {
        using var ipad = new Simulator();
        Check(UsbMux.ListDevices(ipad.Port) is [{ Id: 7, Udid: "ipad" }], "deve vedere l'iPad con il cavo e non il telefono in Wi-Fi");
        ipad.Attached = false;
        using var link = new TabletLink(Config, ipad.Port, _ => new RecordingPen());
        Until(() => link.State == LinkState.NoDevice, "iPad non collegato");
        (ipad.Attached, ipad.Paired) = (true, false);
        Until(() => link.State == LinkState.NotPaired, "iPad non autorizzato");
        (ipad.Paired, ipad.AppOpen) = (true, false);
        Until(() => link.State == LinkState.AppClosed, "app chiusa");
        ipad.AppOpen = true;
        Until(() => link.State == LinkState.Connected, "app aperta");
        ipad.Send(new byte[] { 1, 2, 19, 0 });
        Until(() => link.State == LinkState.Incompatible && link.Problem!.Contains('1'), "versione diversa");
        Until(() => link.State == LinkState.Connected, "nuovo collegamento");

        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        int port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        using var missing = new TabletLink(Config, port, _ => new RecordingPen());
        Until(() => missing.State == LinkState.ServiceMissing, "servizio di Apple assente");
    }

    static void Until(Func<bool> condition, string what)
    {
        long start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > 5) throw new Exception($"dopo 5 secondi ancora no: {what}");
            Thread.Sleep(1);
        }
    }
}

/// <summary>Penna finta che annota tutto. Il registro è preallocato per non disturbare la misura delle allocazioni.</summary>
sealed class RecordingPen : IPen
{
    public readonly record struct Entry(Contact Contact, double U, double V, long Time, long Allocated);

    public readonly List<Entry> Log = new(5000);
    public readonly ManualResetEventSlim Hold = new(true);
    public volatile bool Holding, Refuse, Disposed;

    public readonly List<(Contact Contact, double U1, double V1, double U2, double V2)> Gestures = new(1000);
    public readonly List<Shortcut> Pressed = [];

    public void Touch(Contact contact, double u1, double v1, double u2, double v2) => Gestures.Add((contact, u1, v1, u2, v2));

    public void Press(Shortcut shortcut) => Pressed.Add(shortcut);

    public string Sequence => string.Concat(Log.ToArray().Select(e => "DUS"[(int)e.Contact]));

    public void Inject(Contact contact, double u, double v, uint pressure, int tiltX, int tiltY)
    {
        if (Refuse) throw new System.ComponentModel.Win32Exception(5);
        if (!Hold.IsSet)
        {
            Holding = true;
            Hold.Wait();
        }
        Log.Add(new Entry(contact, u, v, Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread()));
    }

    /// <summary>Mai un movimento o un "su" senza "giù", mai due "giù" di fila.</summary>
    public void CheckSequence()
    {
        bool down = false;
        foreach (var entry in Log)
        {
            if (down == (entry.Contact == Contact.Down)) throw new Exception($"sequenza non valida: {Sequence}");
            down = entry.Contact != Contact.Up;
        }
        if (down) throw new Exception("penna rimasta giù");
    }

    public void Dispose() => Disposed = true;
}
