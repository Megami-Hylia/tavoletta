using System.Text.Json;

namespace Tavoletta;

/// <summary>Impostazioni in %APPDATA%\Tavoletta\impostazioni.json.</summary>
sealed record Settings
{
    public const double MinArea = 0.2, MaxGamma = 3;

    /// <summary>Nome del monitor secondo Windows, per esempio \\.\DISPLAY1; vuoto = principale.</summary>
    public string Monitor { get; init; } = "";
    /// <summary>1 = l'area più grande possibile con le proporzioni del monitor.</summary>
    public double AreaSize { get; init; } = 1;
    /// <summary>0 = a sinistra, 1 = a destra.</summary>
    public double AreaX { get; init; } = 0.5;
    /// <summary>0 = in alto, 1 = in basso.</summary>
    public double AreaY { get; init; } = 0.5;
    /// <summary>Esponente della curva di pressione: sotto 1 basta meno forza, sopra 1 ne serve di più.</summary>
    public double PressureGamma { get; init; } = 1;

    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tavoletta", "impostazioni.json");

    static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            return Parse(File.ReadAllText(FilePath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Settings();
        }
    }

    /// <summary>Il file si può modificare a mano: i valori fuori scala vengono riportati nei limiti.</summary>
    public static Settings Parse(string json)
    {
        var s = JsonSerializer.Deserialize<Settings>(json) ?? new Settings();
        return s with
        {
            Monitor = s.Monitor ?? "",
            AreaSize = Math.Clamp(s.AreaSize, MinArea, 1),
            AreaX = Math.Clamp(s.AreaX, 0, 1),
            AreaY = Math.Clamp(s.AreaY, 0, 1),
            PressureGamma = Math.Clamp(s.PressureGamma, 1 / MaxGamma, MaxGamma)
        };
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        // Prima un file provvisorio: se il PC si spegne a metà restano le impostazioni di prima.
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, Format));
        File.Move(FilePath + ".tmp", FilePath, overwrite: true);
    }

    /// <summary>Il monitor scelto o, se non è collegato, il principale.</summary>
    public Screen FindScreen() => Array.Find(Screen.AllScreens, s => s.DeviceName == Monitor) ?? Screen.PrimaryScreen!;

    public PenConfig ToConfig(int displayVersion) => new(FindScreen().Bounds, AreaSize, AreaX, AreaY, PressureGamma, displayVersion);
}
