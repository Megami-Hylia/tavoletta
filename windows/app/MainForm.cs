using Microsoft.Win32;
using System.Diagnostics;

namespace Tavoletta;

sealed class MainForm : Form
{
    readonly Label status = new() { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(3, 3, 3, 12) };
    readonly Label ping = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    readonly Label rate = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    readonly Label warning = new() { AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = Color.Firebrick, Visible = false };
    readonly ComboBox screens = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly TrackBar areaSize = Slider((int)(Settings.MinArea * 100), 100);
    readonly TrackBar areaX = Slider(0, 100);
    readonly TrackBar areaY = Slider(0, 100);
    readonly TrackBar pressure = Slider(-100, 100);
    readonly PictureBox preview = new() { Dock = DockStyle.Fill, Height = 130, AccessibleName = "Anteprima dell'area attiva e della curva di pressione" };
    readonly TableLayoutPanel table = new() { AutoSize = true, ColumnCount = 2, Padding = new Padding(12), Dock = DockStyle.Fill };
    readonly System.Windows.Forms.Timer clock = new() { Interval = 500 }, saving = new() { Interval = 500 };
    readonly TabletLink link;

    Settings settings = Settings.Load();
    int displayVersion;
    long lastSamples, lastTime = Stopwatch.GetTimestamp();

    public MainForm()
    {
        Text = "Tavoletta";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        status.Font = new Font(Font.FontFamily, 11, FontStyle.Bold);
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        AddWide(status);
        AddRow("Ping (andata e ritorno)", ping);
        AddRow("Campioni al secondo", rate);
        AddRow("&Monitor", screens);
        AddRow("&Grandezza dell'area attiva", areaSize);
        AddRow("Posizione &orizzontale", areaX);
        AddRow("Posizione &verticale", areaY);
        AddRow("&Pressione (morbida - dura)", pressure);
        AddWide(preview);
        var test = new Button { Text = "Prova &senza iPad", AutoSize = true };
        AddWide(test);
        AddWide(warning);
        Controls.Add(table);

        areaSize.Value = (int)Math.Round(settings.AreaSize * 100);
        areaX.Value = (int)Math.Round(settings.AreaX * 100);
        areaY.Value = (int)Math.Round(settings.AreaY * 100);
        pressure.Value = (int)Math.Round(Math.Log(settings.PressureGamma, Settings.MaxGamma) * 100);
        ListScreens();
        link = new TabletLink(settings.ToConfig(displayVersion));

        // Solo le azioni dell'utente: se un monitor manca per un momento la scelta salvata non deve cambiare.
        screens.SelectionChangeCommitted += (_, _) => Apply(settings with { Monitor = ((ScreenItem)screens.SelectedItem!).Name });
        foreach (var slider in new[] { areaSize, areaX, areaY, pressure }) slider.ValueChanged += (_, _) => Apply(settings with
        {
            AreaSize = areaSize.Value / 100.0,
            AreaX = areaX.Value / 100.0,
            AreaY = areaY.Value / 100.0,
            PressureGamma = Math.Pow(Settings.MaxGamma, pressure.Value / 100.0)
        });
        preview.Paint += PaintPreview;
        test.Click += (_, _) =>
        {
            using var form = new TestForm(link.Config);
            form.ShowDialog(this);
        };
        clock.Tick += (_, _) => ShowStatus();
        saving.Tick += (_, _) => Save();
        SystemEvents.DisplaySettingsChanged += DisplaysChanged;
        ShowStatus();
        clock.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        if (saving.Enabled) Save();
        link.Dispose();
        base.OnFormClosed(e);
    }

    void Apply(Settings changed)
    {
        settings = changed;
        link.Config = settings.ToConfig(displayVersion);
        preview.Invalidate();
        saving.Stop();      // una sola scrittura quando il cursore si ferma
        saving.Start();
    }

    void Save()
    {
        saving.Stop();
        try
        {
            settings.Save();
            warning.Visible = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warning.Text = $"Impostazioni non salvate: {e.Message}";
            warning.Visible = true;
        }
    }

    void DisplaysChanged(object? sender, EventArgs e)
    {
        displayVersion++;
        ListScreens();
        link.Config = settings.ToConfig(displayVersion);
        preview.Invalidate();
    }

    void ListScreens()
    {
        screens.Items.Clear();
        foreach (var screen in Screen.AllScreens) screens.Items.Add(new ScreenItem(screen.DeviceName, Describe(screen)));
        string chosen = settings.FindScreen().DeviceName;
        screens.SelectedItem = screens.Items.Cast<ScreenItem>().First(item => item.Name == chosen);
    }

    static string Describe(Screen screen)
    {
        var (here, main) = (screen.Bounds, Screen.PrimaryScreen!.Bounds);
        string place = screen.Primary ? "principale"
            : here.Right <= main.Left ? "a sinistra"
            : here.Left >= main.Right ? "a destra"
            : here.Bottom <= main.Top ? "sopra" : "sotto";
        return $"{here.Width} × {here.Height}, {place} ({screen.DeviceName.TrimStart('\\', '.')})";
    }

    void ShowStatus()
    {
        var state = link.State;
        string text = state switch
        {
            LinkState.Connected => "Collegato: puoi disegnare.",
            LinkState.NoDevice => "Collega l'iPad al PC con il cavo e sbloccalo.",
            LinkState.NotPaired => "Sblocca l'iPad e tocca Autorizza, poi inserisci il codice.",
            LinkState.AppClosed => "Apri l'app Tavoletta sull'iPad.",
            LinkState.ServiceMissing => "Manca il servizio di Apple per il cavo USB. Installa iTunes dal sito di Apple e riavvia il PC. Se usi l'app Dispositivi Apple, tienila aperta.",
            LinkState.Incompatible => $"L'app sull'iPad e questo programma non sono della stessa versione: reinstallali entrambi ({link.Problem}).",
            LinkState.PenRefused => $"Windows ha rifiutato la penna: {link.Problem?.TrimEnd('.')}. Se disegni in un programma aperto come amministratore, apri come amministratore anche Tavoletta.",
            _ => "Cerco l'iPad…"
        };
        if (status.Text != text)    // riscriverlo ogni volta farebbe ripetere la frase ai lettori di schermo
        {
            status.Text = text;
            status.ForeColor = state == LinkState.Connected ? Color.DarkGreen : SystemColors.ControlText;
        }

        long now = Stopwatch.GetTimestamp(), samples = link.Samples;
        bool connected = state == LinkState.Connected;
        rate.Text = connected ? $"{(samples - lastSamples) / Stopwatch.GetElapsedTime(lastTime, now).TotalSeconds:F0}" : "-";
        ping.Text = connected && link.RoundTrip() is var (median, p95) ? $"mediana {median:F2} ms, 95° percentile {p95:F2} ms" : "-";
        (lastSamples, lastTime) = (samples, now);
    }

    void PaintPreview(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var surface = link.Surface ?? Simulator.Surface;
        var map = new Mapping(surface, link.Config);
        float height = preview.Height - 12, width = height * surface.Width / surface.Height, curveX = preview.Width - height - 8;

        // A sinistra l'iPad con l'area attiva, a destra la curva: forza in orizzontale, pressione in verticale.
        using var area = new SolidBrush(Color.FromArgb(90, SystemColors.Highlight));
        g.DrawRectangle(SystemPens.ControlDarkDark, 6, 6, width, height);
        g.FillRectangle(area, 6 + (float)map.X * width, 6 + (float)map.Y * height, (float)map.Width * width, (float)map.Height * height);
        g.DrawRectangle(SystemPens.ControlDarkDark, curveX, 6, height, height);
        g.DrawLines(SystemPens.Highlight, Enumerable.Range(0, 51).Select(i =>
            new PointF(curveX + i / 50f * height, 6 + height - map.ToPressure(i / 50.0) / 1024f * height)).ToArray());
    }

    static TrackBar Slider(int minimum, int maximum) =>
        new() { Minimum = minimum, Maximum = maximum, TickStyle = TickStyle.None, LargeChange = 10, Dock = DockStyle.Fill, AutoSize = false, Height = 30 };

    void AddRow(string label, Control control)
    {
        // L'etichetta viene subito prima del controllo: Alt+lettera ci porta e i lettori di schermo la leggono.
        table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        table.Controls.Add(control);
    }

    void AddWide(Control control)
    {
        table.Controls.Add(control);
        table.SetColumnSpan(control, 2);
    }

    sealed record ScreenItem(string Name, string Text)
    {
        public override string ToString() => Text;
    }
}
