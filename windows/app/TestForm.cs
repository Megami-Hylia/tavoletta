using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Tavoletta;

/// <summary>
/// Foglio di prova: un iPad simulato disegna tre tratti attraverso tutto il programma, fino alla penna di Windows,
/// e il foglio controlla ciò che Windows gli consegna. Poi resta aperto: ci si può disegnare con l'iPad vero.
/// </summary>
sealed unsafe partial class TestForm : Form
{
    const int PointerUpdate = 0x245, PointerDown = 0x246, PointerUp = 0x247;
    const uint InContact = 0x4;

    /// <summary>Un punto come lo riceve qualunque programma di disegno; posizione in pixel sul desktop.</summary>
    public readonly record struct Ink(int Message, double X, double Y, uint Pressure, int TiltX, int TiltY, long Time);

    public readonly List<Ink> Received = [];

    readonly Simulator ipad = new();
    readonly TabletLink link;
    readonly Rectangle monitor;
    readonly bool closeWhenDone;
    readonly Label report = new() { AutoSize = true, ForeColor = Color.Gainsboro, Location = new Point(24, 24), Text = "Prova senza iPad: disegno tre tratti…" };
    readonly Bitmap canvas;
    readonly Graphics ink;
    int sent;

    /// <summary>Null finché la prova non è finita.</summary>
    public bool? Passed { get; private set; }

    public string Report { get; private set; } = "Prova interrotta.";

    public TestForm(PenConfig config, bool closeWhenDone = false, Func<PenConfig, IPen>? createPen = null)
    {
        this.closeWhenDone = closeWhenDone;
        monitor = config.Monitor;
        Text = "Tavoletta - prova";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = monitor;
        TopMost = true;
        DoubleBuffered = true;
        KeyPreview = true;
        BackColor = Color.FromArgb(24, 24, 28);
        Font = new Font(Font.FontFamily, 12);
        Controls.Add(report);

        canvas = new Bitmap(monitor.Width, monitor.Height);
        ink = Graphics.FromImage(canvas);
        ink.SmoothingMode = SmoothingMode.AntiAlias;
        ink.Clear(BackColor);
        link = new TabletLink(config, ipad.Port, createPen);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Bounds = monitor;   // di nuovo: passando a un monitor con un altro ingrandimento Windows cambia le misure
        new Thread(Draw) { IsBackground = true }.Start();
    }

    void Draw()
    {
        // Una finestra appena aperta per qualche istante non riceve la penna: il primo tratto finirebbe a quella sotto.
        Thread.Sleep(500);
        if (ipad.WaitReady(3000))
        {
            foreach (var stroke in ipad.Drawing())
            {
                ipad.Play(stroke);
                sent += stroke.Count;
                Thread.Sleep(50);
            }
        }
        Thread.Sleep(200);
        try
        {
            BeginInvoke(Finish);
        }
        catch (InvalidOperationException) { }   // finestra chiusa prima della fine
    }

    void Finish()
    {
        link.Dispose();
        ipad.Dispose();

        int downs = Received.Count(p => p.Message == PointerDown), ups = Received.Count(p => p.Message == PointerUp);
        var circle = Received.TakeWhile(p => p.Message != PointerUp).ToList();
        double width = circle.Count == 0 ? 0 : circle.Max(p => p.X) - circle.Min(p => p.X);
        double height = circle.Count == 0 ? 0 : circle.Max(p => p.Y) - circle.Min(p => p.Y);
        var (light, heavy) = Received.Count == 0 ? (0u, 0u) : (Received.Min(p => p.Pressure), Received.Max(p => p.Pressure));
        int tilt = Received.Count == 0 ? 0 : Received.Max(p => Math.Abs(p.TiltX));

        // Se il PC era occupato qualche movimento può essere stato unito agli altri: i tratti invece devono esserci tutti.
        Passed = sent > 0 && downs == 3 && ups == 3 && Received.Count - ups >= sent * 0.9
            && height > 0 && Math.Abs(width / height - 1) < 0.01 && light == 1 && heavy == 1024 && tilt == 45;
        Report = report.Text = $"""
            {(Passed.Value ? "Prova riuscita: la penna virtuale funziona." : "Prova non riuscita: questi numeri dicono dove si ferma.")}
            Tratti iniziati {downs} su 3, finiti {ups} su 3
            Campioni inviati {sent}, punti ricevuti da questa finestra {Received.Count - ups}
            Cerchio di {width:F1} × {height:F1} pixel
            Pressione da {light} a {heavy} (attesa da 1 a 1024), inclinazione fino a {tilt} gradi (attesa 45)

            Se l'iPad è collegato puoi disegnare qui. Esc per chiudere.
            """;
        if (closeWhenDone) Close();
    }

    protected override void WndProc(ref Message m)
    {
        // Se una finestra gestisce questi messaggi, Windows non li trasforma in clic del mouse.
        if (m.Msg is PointerUpdate or PointerDown or PointerUp && ReadPen(m.Msg, (uint)(m.WParam & 0xFFFF))) return;
        base.WndProc(ref m);
    }

    bool ReadPen(int message, uint pointer)
    {
        long time = Stopwatch.GetTimestamp();
        // Se la finestra resta indietro Windows raggruppa i punti: la cronologia li restituisce tutti, dal più recente.
        var history = stackalloc PointerPenInfo[128];
        uint count = 128;
        if (GetPointerPenInfoHistory(pointer, &count, history) == 0) return false;
        NativeRect device, display;
        if (GetPointerDeviceRects(history->Pointer.Device, &device, &display) == 0) return false;

        for (int i = (int)Math.Min(count, 128) - 1; i >= 0; i--)
        {
            ref var pen = ref history[i];
            if ((pen.Pointer.Flags & InContact) == 0 && message != PointerUp) continue;
            // Come fanno i programmi di disegno: la posizione fine viene dalle unità del dispositivo, non dai pixel.
            var point = new Ink(message,
                display.Left + (double)(pen.Pointer.HimetricRaw.X - device.Left) / (device.Right - device.Left) * (display.Right - display.Left),
                display.Top + (double)(pen.Pointer.HimetricRaw.Y - device.Top) / (device.Bottom - device.Top) * (display.Bottom - display.Top),
                pen.Pressure, pen.TiltX, pen.TiltY, time);
            if (message == PointerUpdate && Received.Count > 0) DrawSegment(Received[^1], point);
            Received.Add(point);
        }
        return true;
    }

    void DrawSegment(Ink from, Ink to)
    {
        float size = 1 + to.Pressure / 1024f * 14;
        var (a, b) = (new PointF((float)from.X - Left, (float)from.Y - Top), new PointF((float)to.X - Left, (float)to.Y - Top));
        using var pen = new Pen(Color.FromArgb(120, 200, 255), size) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        ink.DrawLine(pen, a, b);
        Invalidate(Rectangle.Inflate(Rectangle.Round(RectangleF.FromLTRB(
            Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y))), 10, 10));
    }

    protected override void OnPaint(PaintEventArgs e) => e.Graphics.DrawImage(canvas, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            link.Dispose();
            ipad.Dispose();
            ink.Dispose();
            canvas.Dispose();
        }
        base.Dispose(disposing);
    }

    struct NativeRect { public int Left, Top, Right, Bottom; }

    [LibraryImport("user32")]
    private static partial int GetPointerPenInfoHistory(uint pointer, uint* count, PointerPenInfo* history);

    [LibraryImport("user32")]
    private static partial int GetPointerDeviceRects(nint device, NativeRect* deviceRect, NativeRect* displayRect);
}
