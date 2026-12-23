namespace Tavoletta;

/// <summary>Scelte dell'utente che servono alla penna. Immutabile: si sostituisce in blocco.</summary>
/// <param name="DisplayVersion">Cambia quando Windows cambia la disposizione dei monitor.</param>
sealed record PenConfig(Rectangle Monitor, double AreaSize, double AreaX, double AreaY, double Gamma, int DisplayVersion);

/// <summary>
/// Area attiva, in frazioni della superficie dell'iPad: il rettangolo più grande con le proporzioni
/// del monitor, ridotto di AreaSize. La scala è uguale nei due assi, quindi i cerchi restano cerchi.
/// </summary>
sealed class Mapping
{
    public readonly Size Surface;
    public readonly double X, Y, Width, Height;
    readonly double gamma;

    public Mapping(Size surface, PenConfig config)
    {
        double surfaceRatio = (double)surface.Width / surface.Height;
        double monitorRatio = (double)config.Monitor.Width / config.Monitor.Height;
        Surface = surface;
        Width = config.AreaSize * Math.Min(1, monitorRatio / surfaceRatio);
        Height = config.AreaSize * Math.Min(1, surfaceRatio / monitorRatio);
        X = (1 - Width) * config.AreaX;
        Y = (1 - Height) * config.AreaY;
        gamma = config.Gamma;
    }

    /// <summary>Posizione sul monitor, 0-1; fuori da questo intervallo il punto è fuori dall'area attiva.</summary>
    public (double U, double V) ToMonitor(double x, double y) => ((x - X) / Width, (y - Y) / Height);

    /// <summary>Pressione di Windows Ink, 1-1024. Mai 0: una penna appoggiata senza pressione sembrerebbe sollevata.</summary>
    public uint ToPressure(double pressure) => (uint)Math.Clamp(Math.Round(Math.Pow(pressure, gamma) * 1024), 1, 1024);
}

static class Tilt
{
    /// <summary>
    /// Da altitudine e azimut di UIKit ai gradi di Windows: tiltX positivo verso destra, tiltY positivo verso l'utente.
    /// UIKit misura l'azimut in senso orario a partire da destra, quindi gli assi coincidono.
    /// </summary>
    public static (int X, int Y) FromAngles(double altitude, double azimuth)
    {
        // A 0 gradi la tangente è zero; la Pencil reale non può scendere così in basso.
        double tan = Math.Tan(Math.Clamp(altitude, 0.01, Math.PI / 2));
        return (Degrees(Math.Cos(azimuth) / tan), Degrees(Math.Sin(azimuth) / tan));

        static int Degrees(double slope) => (int)Math.Round(Math.Atan(slope) * (180 / Math.PI));
    }
}

enum Contact { Down, Update, Up }

/// <summary>Se Windows rifiuta un contatto lancia Win32Exception: la penna va distrutta, e con lei il contatto aperto.</summary>
interface IPen : IDisposable
{
    /// <summary>Posizione 0-1 sul monitor, pressione 1-1024, inclinazione in gradi.</summary>
    void Inject(Contact contact, double u, double v, uint pressure, int tiltX, int tiltY);

    /// <summary>Due dita insieme, come su uno schermo touch; posizioni 0-1 sul monitor.</summary>
    void Touch(Contact contact, double u1, double v1, double u2, double v2);

    /// <summary>Scorciatoia da tastiera al programma in primo piano.</summary>
    void Press(Shortcut shortcut);
}

/// <summary>Trasforma i campioni in contatti di Windows, garantendo che ogni "giù" abbia il suo "su".</summary>
sealed class PenTracker
{
    // Un tratto iniziato appena oltre il bordo vale lo stesso; più lontano è fuori dall'area attiva.
    const double EdgeTolerance = 0.02;

    bool ignored;
    double u, v;
    uint pressure;
    int tiltX, tiltY;

    public bool InContact { get; private set; }

    public void Handle(IPen pen, Mapping map, in PenSample s)
    {
        if (s.Phase == PenPhase.Down)
        {
            Lift(pen);
            ignored = false;
        }
        if (ignored || (s.Phase == PenPhase.Up && !InContact)) return;

        var (x, y) = map.ToMonitor(s.X, s.Y);
        if (!InContact && (Math.Min(x, y) < -EdgeTolerance || Math.Max(x, y) > 1 + EdgeTolerance))
        {
            ignored = true;
            return;
        }
        u = Math.Clamp(x, 0, 1);
        v = Math.Clamp(y, 0, 1);
        pressure = map.ToPressure(s.Pressure);
        (tiltX, tiltY) = Tilt.FromAngles(s.Altitude, s.Azimuth);

        // Un movimento senza "giù" (ricollegamento con la penna appoggiata) riapre il tratto.
        pen.Inject(InContact ? Contact.Update : Contact.Down, u, v, pressure, tiltX, tiltY);
        InContact = true;

        // Windows ignora la posizione del "su": per questo l'ultimo punto è già stato inviato come movimento.
        if (s.Phase == PenPhase.Up) Lift(pen);
    }

    /// <summary>Ripete l'ultimo stato della penna appoggiata.</summary>
    public void Refresh(IPen pen) => pen.Inject(Contact.Update, u, v, pressure, tiltX, tiltY);

    public void Lift(IPen pen)
    {
        if (!InContact) return;
        InContact = false;
        pen.Inject(Contact.Up, u, v, pressure, tiltX, tiltY);
    }

    /// <summary>Fine del collegamento: solleva la penna e dimentica il tratto ignorato.</summary>
    public void Reset(IPen pen)
    {
        ignored = false;
        Lift(pen);
    }
}

/// <summary>Come PenTracker, per le due dita.</summary>
sealed class FingerTracker
{
    double u1, v1, u2, v2;

    public bool InContact { get; private set; }

    public void Handle(IPen pen, Mapping map, in FingerSample s)
    {
        if (s.Phase == PenPhase.Up)
        {
            Lift(pen);
            return;
        }
        if (s.Phase == PenPhase.Down) Lift(pen);
        (u1, v1) = Clamp(map.ToMonitor(s.X1, s.Y1));
        (u2, v2) = Clamp(map.ToMonitor(s.X2, s.Y2));
        pen.Touch(InContact ? Contact.Update : Contact.Down, u1, v1, u2, v2);
        InContact = true;

        static (double, double) Clamp((double U, double V) p) => (Math.Clamp(p.U, 0, 1), Math.Clamp(p.V, 0, 1));
    }

    /// <summary>Windows annulla anche le dita ferme.</summary>
    public void Refresh(IPen pen) => pen.Touch(Contact.Update, u1, v1, u2, v2);

    public void Lift(IPen pen)
    {
        if (!InContact) return;
        InContact = false;
        // Windows rifiuta un "su" in un punto diverso dall'ultimo.
        pen.Touch(Contact.Up, u1, v1, u2, v2);
    }
}
