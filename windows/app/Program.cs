using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Tavoletta;

static unsafe partial class Program
{
    /// <summary>Con --prova disegna i tratti simulati, scrive l'esito ed esce con 0 se è tutto a posto.</summary>
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        KeepFullSpeed();

        if (args is ["--prova"])
        {
            using var test = new TestForm(Settings.Load().ToConfig(0), closeWhenDone: true);
            Application.Run(test);
            Console.WriteLine(test.Report);
            return test.Passed == true ? 0 : 1;
        }

        using var single = new Mutex(true, "Tavoletta", out bool first);
        if (!first)
        {
            MessageBox.Show("Tavoletta è già aperta.", "Tavoletta");
            return 1;
        }
        Application.Run(new MainForm());
        return 0;
    }

    /// <summary>Mentre si disegna questa finestra è coperta: senza questa richiesta Windows può rallentare il programma.</summary>
    static void KeepFullSpeed()
    {
        const int powerThrottling = 4;
        var state = new PowerThrottling { Version = 1, ControlMask = 1, StateMask = 0 };
        SetProcessInformation(Process.GetCurrentProcess().Handle, powerThrottling, &state, sizeof(PowerThrottling));
    }

    /// <summary>PROCESS_POWER_THROTTLING_STATE; bit 1 = velocità di esecuzione.</summary>
    struct PowerThrottling { public uint Version, ControlMask, StateMask; }

    [LibraryImport("kernel32")]
    private static partial int SetProcessInformation(nint process, int informationClass, void* information, int size);
}
