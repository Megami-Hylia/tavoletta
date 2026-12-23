using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Tavoletta;

/// <summary>Penna virtuale di Windows Ink, legata a un monitor.</summary>
sealed unsafe partial class SyntheticPen : IPen
{
    const uint TouchType = 2, PenType = 3, FeedbackDefault = 1, FeedbackNone = 3, UsePhysicalSize = 1, NearestMonitor = 2;
    const uint InRange = 0x2, InContact = 0x4, FlagDown = 0x10000, FlagUpdate = 0x20000, FlagUp = 0x40000;
    const uint HasPressure = 0x1, HasTiltX = 0x4, HasTiltY = 0x8;
    const int VirtualScreenLeft = 76, VirtualScreenTop = 77;
    const uint KeyboardInput = 1, KeyUp = 2;
    const ushort ShiftKey = 0x10, ControlKey = 0x11;
    const int ErrorNotReady = 21, ErrorInvalidParameter = 87;

    static readonly TimeSpan RetryLimit = TimeSpan.FromMilliseconds(10);

    readonly nint device;
    readonly int left, top, width, height;
    readonly Rectangle monitor;
    nint touchDevice;

    /// <param name="wholePixels">Usa la penna disponibile su ogni Windows 11, precisa al pixel intero.</param>
    public SyntheticPen(Rectangle monitor, bool wholePixels = false)
    {
        // Da Windows 11 24H2 la posizione può essere più fine del pixel: la scala è la più grande che sta in 16 bit.
        this.monitor = monitor;
        int scale = Math.Max(1, ushort.MaxValue / Math.Max(monitor.Width, monitor.Height));
        (width, height) = (monitor.Width * scale, monitor.Height * scale);
        var center = new NativePoint(monitor.X + monitor.Width / 2, monitor.Y + monitor.Height / 2);
        var creation = new DeviceCreation
        {
            Type = PenType, MaxCount = 1, Feedback = FeedbackDefault, Monitor = MonitorFromPoint(center, NearestMonitor),
            Width = (uint)width, Height = (uint)height, Options = UsePhysicalSize
        };
        try
        {
            // Su un monitor in verticale Windows potrebbe ruotare anche queste unità: non verificato, lì si usano i pixel.
            if (!wholePixels && monitor.Width >= monitor.Height) device = CreateSyntheticPointerDevice2(&creation);
        }
        catch (EntryPointNotFoundException) { }
        if (device != 0) return;

        // Qui invece le coordinate sono in pixel dall'angolo in alto a sinistra dell'intero desktop, non del monitor principale.
        (width, height) = (monitor.Width, monitor.Height);
        left = monitor.Left - GetSystemMetrics(VirtualScreenLeft);
        top = monitor.Top - GetSystemMetrics(VirtualScreenTop);
        device = CreateSyntheticPointerDevice(PenType, 1, FeedbackDefault);
        if (device == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public void Inject(Contact contact, double u, double v, uint pressure, int tiltX, int tiltY)
    {
        PointerTypeInfo info = default;
        info.Type = info.Pen.Pointer.Type = PenType;
        info.Pen.Pointer.Flags = Flags(contact);
        // La penna precisa legge le unità himetric, l'altra i pixel: ognuna ignora il campo che non usa.
        info.Pen.Pointer.Pixel = info.Pen.Pointer.Himetric = new NativePoint(
            left + Math.Min(width - 1, (int)(u * width)),
            top + Math.Min(height - 1, (int)(v * height)));
        info.Pen.Mask = HasPressure | HasTiltX | HasTiltY;
        info.Pen.Pressure = pressure;
        info.Pen.TiltX = tiltX;
        info.Pen.TiltY = tiltY;

        Send(device, &info, 1);
    }

    public void Touch(Contact contact, double u1, double v1, double u2, double v2)
    {
        // Creato al primo gesto: chi non li usa non aggiunge al PC uno schermo touch.
        if (touchDevice == 0) touchDevice = CreateSyntheticPointerDevice(TouchType, 2, FeedbackNone);
        if (touchDevice == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var fingers = stackalloc PointerTypeInfo[2];
        fingers[0] = Finger(0, u1, v1);
        fingers[1] = Finger(1, u2, v2);
        Send(touchDevice, fingers, 2);

        PointerTypeInfo Finger(uint id, double u, double v)
        {
            PointerTypeInfo info = default;
            info.Type = info.Pen.Pointer.Type = TouchType;
            info.Pen.Pointer.Id = id;
            info.Pen.Pointer.Flags = Flags(contact);
            info.Pen.Pointer.Pixel = new NativePoint(
                monitor.Left - GetSystemMetrics(VirtualScreenLeft) + Math.Min(monitor.Width - 1, (int)(u * monitor.Width)),
                monitor.Top - GetSystemMetrics(VirtualScreenTop) + Math.Min(monitor.Height - 1, (int)(v * monitor.Height)));
            return info;
        }
    }

    public void Press(Shortcut shortcut)
    {
        ReadOnlySpan<ushort> keys = shortcut == Shortcut.Redo ? [ControlKey, ShiftKey, 'Z'] : [ControlKey, 'Z'];
        var inputs = stackalloc KeyInput[2 * keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            inputs[i] = new KeyInput { Type = KeyboardInput, Key = keys[i] };
            inputs[2 * keys.Length - 1 - i] = new KeyInput { Type = KeyboardInput, Key = keys[i], Flags = KeyUp };
        }
        SendInput((uint)(2 * keys.Length), inputs, sizeof(KeyInput));
    }

    static uint Flags(Contact contact) => contact switch
    {
        Contact.Down => InRange | InContact | FlagDown,
        Contact.Update => InRange | InContact | FlagUpdate,
        _ => FlagUp
    };

    static void Send(nint device, PointerTypeInfo* info, uint count)
    {
        long start = Stopwatch.GetTimestamp();
        while (InjectSyntheticPointerInput(device, info, count) == 0)
        {
            // Windows rifiuta a caso i dati troppo vicini ai precedenti (circa 0,1 ms): vanno ripetuti identici, o si perde un "su".
            int error = Marshal.GetLastPInvokeError();
            if (error is not (ErrorNotReady or ErrorInvalidParameter) || Stopwatch.GetElapsedTime(start) > RetryLimit)
                throw new Win32Exception(error);
            Thread.SpinWait(50);
        }
    }

    public void Dispose()
    {
        DestroySyntheticPointerDevice(device);
        if (touchDevice != 0) DestroySyntheticPointerDevice(touchDevice);
    }

    [LibraryImport("user32")]
    private static partial uint SendInput(uint count, KeyInput* inputs, int size);

    [LibraryImport("user32", SetLastError = true)]
    private static partial nint CreateSyntheticPointerDevice2(DeviceCreation* parameters);

    [LibraryImport("user32", SetLastError = true)]
    private static partial nint CreateSyntheticPointerDevice(uint type, uint maxCount, uint feedback);

    [LibraryImport("user32", SetLastError = true)]
    private static partial int InjectSyntheticPointerInput(nint device, PointerTypeInfo* info, uint count);

    [LibraryImport("user32")]
    private static partial void DestroySyntheticPointerDevice(nint device);

    [LibraryImport("user32")]
    private static partial nint MonitorFromPoint(NativePoint point, uint flags);

    [LibraryImport("user32")]
    private static partial int GetSystemMetrics(int index);

    /// <summary>SYNTHETIC_DEVICE_CREATION_PARAMS</summary>
    struct DeviceCreation
    {
        public uint Type, MaxCount, Feedback;
        public nint Monitor;
        public uint Width, Height, Options;
    }

    /// <summary>INPUT con KEYBDINPUT: l'unione è lunga quanto il caso del mouse.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct KeyInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }

    /// <summary>POINTER_TYPE_INFO: l'unione è lunga quanto il caso più grande, quello del tocco.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 152)]
    struct PointerTypeInfo
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public PointerPenInfo Pen;
    }
}

record struct NativePoint(int X, int Y);

/// <summary>POINTER_INFO</summary>
struct PointerInfo
{
    public uint Type, Id, Frame, Flags;
    public nint Device, Window;
    public NativePoint Pixel, Himetric, PixelRaw, HimetricRaw;
    public uint Time, HistoryCount;
    public int InputData;
    public uint KeyStates;
    public ulong PerformanceCount;
    public int ButtonChange;
}

/// <summary>POINTER_PEN_INFO</summary>
struct PointerPenInfo
{
    public PointerInfo Pointer;
    public uint PenFlags, Mask, Pressure, Rotation;
    public int TiltX, TiltY;
}
