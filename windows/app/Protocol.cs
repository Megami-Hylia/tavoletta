using System.Buffers.Binary;

namespace Tavoletta;

// Formato descritto in protocollo/PROTOCOLLO.md; l'altra metà è in ipad/Protocol.swift.

enum MessageType : byte { Surface = 1, Pen = 2, Ping = 3, Pong = 4, Area = 5, Fingers = 6, Command = 7 }

enum PenPhase : byte { Down = 0, Move = 1, Up = 2 }

enum Shortcut : byte { Undo = 1, Redo = 2 }

/// <summary>Due dita sulla superficie, posizioni 0-1. Vanno giù e si alzano insieme.</summary>
readonly record struct FingerSample(PenPhase Phase, double X1, double Y1, double X2, double Y2);

/// <summary>Posizione e pressione 0-1, angoli in radianti, istante in microsecondi dell'orologio dell'iPad.</summary>
readonly record struct PenSample(PenPhase Phase, double X, double Y, double Pressure, double Altitude, double Azimuth, ulong TimeUs);

sealed class ProtocolException(string message) : Exception(message);

static class Protocol
{
    public const byte Version = 2;
    public const ushort Port = 27900;
    public const int HeaderSize = 4;
    public const int PenSize = HeaderSize + 19;
    public const int FingersSize = HeaderSize + 9;

    // Lunghezza del contenuto; l'indice è MessageType.
    static ReadOnlySpan<byte> PayloadSizes => [0, 4, 19, 8, 8, 8, 9, 1];

    /// <summary>Legge il primo messaggio di <paramref name="data"/>. Restituisce i byte usati, 0 se il messaggio è incompleto.</summary>
    public static int Read(ReadOnlySpan<byte> data, out MessageType type, out ReadOnlySpan<byte> payload)
    {
        type = 0;
        payload = default;
        if (data.Length < HeaderSize) return 0;
        int size = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        if (data[0] != Version) throw new ProtocolException($"versione {data[0]} non supportata");
        if (data[1] == 0 || data[1] >= PayloadSizes.Length || size != PayloadSizes[data[1]])
            throw new ProtocolException($"messaggio di tipo {data[1]} e lunghezza {size} non valido");
        if (data.Length < HeaderSize + size) return 0;
        type = (MessageType)data[1];
        payload = data.Slice(HeaderSize, size);
        return HeaderSize + size;
    }

    public static PenSample ReadPen(ReadOnlySpan<byte> p)
    {
        return new PenSample(ReadPhase(p), ToUnit(p[1..]), ToUnit(p[3..]), ToUnit(p[5..]),
            ToUnit(p[7..]) * (Math.PI / 2),
            BinaryPrimitives.ReadUInt16LittleEndian(p[9..]) * (2 * Math.PI / 65536),
            BinaryPrimitives.ReadUInt64LittleEndian(p[11..]));
    }

    public static FingerSample ReadFingers(ReadOnlySpan<byte> p) =>
        new(ReadPhase(p), ToUnit(p[1..]), ToUnit(p[3..]), ToUnit(p[5..]), ToUnit(p[7..]));

    public static Shortcut ReadCommand(ReadOnlySpan<byte> p) =>
        p[0] is 1 or 2 ? (Shortcut)p[0] : throw new ProtocolException($"comando {p[0]} non valido");

    static PenPhase ReadPhase(ReadOnlySpan<byte> p) =>
        p[0] <= (byte)PenPhase.Up ? (PenPhase)p[0] : throw new ProtocolException($"fase {p[0]} non valida");

    public static Size ReadSurface(ReadOnlySpan<byte> p)
    {
        var size = new Size(BinaryPrimitives.ReadUInt16LittleEndian(p), BinaryPrimitives.ReadUInt16LittleEndian(p[2..]));
        return size is { Width: > 0, Height: > 0 } ? size : throw new ProtocolException("superficie dell'iPad vuota");
    }

    /// <summary>Area attiva in frazioni della superficie; la legge solo l'iPad simulato.</summary>
    public static RectangleF ReadArea(ReadOnlySpan<byte> p) =>
        new((float)ToUnit(p), (float)ToUnit(p[2..]), (float)ToUnit(p[4..]), (float)ToUnit(p[6..]));

    public static ulong ReadToken(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadUInt64LittleEndian(p);

    public static int WriteSurface(Span<byte> d, Size size)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(d[4..], (ushort)size.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(d[6..], (ushort)size.Height);
        return WriteHeader(d, MessageType.Surface);
    }

    public static int WritePen(Span<byte> d, in PenSample s)
    {
        d[4] = (byte)s.Phase;
        FromUnit(d[5..], s.X);
        FromUnit(d[7..], s.Y);
        FromUnit(d[9..], s.Pressure);
        FromUnit(d[11..], s.Altitude / (Math.PI / 2));
        // 65536 unità per giro: il troncamento a 16 bit riporta da solo qualunque angolo tra 0 e 360 gradi.
        BinaryPrimitives.WriteUInt16LittleEndian(d[13..], (ushort)(long)Math.Round(s.Azimuth * (65536 / (2 * Math.PI))));
        BinaryPrimitives.WriteUInt64LittleEndian(d[15..], s.TimeUs);
        return WriteHeader(d, MessageType.Pen);
    }

    public static int WriteFingers(Span<byte> d, in FingerSample s)
    {
        d[4] = (byte)s.Phase;
        FromUnit(d[5..], s.X1);
        FromUnit(d[7..], s.Y1);
        FromUnit(d[9..], s.X2);
        FromUnit(d[11..], s.Y2);
        return WriteHeader(d, MessageType.Fingers);
    }

    public static int WriteCommand(Span<byte> d, Shortcut command)
    {
        d[4] = (byte)command;
        return WriteHeader(d, MessageType.Command);
    }

    /// <summary>Ping e pong hanno lo stesso contenuto: un valore scelto dal PC e rimandato identico.</summary>
    public static int WriteToken(Span<byte> d, MessageType type, ulong token)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(d[4..], token);
        return WriteHeader(d, type);
    }

    public static int WriteArea(Span<byte> d, double x, double y, double width, double height)
    {
        FromUnit(d[4..], x);
        FromUnit(d[6..], y);
        FromUnit(d[8..], width);
        FromUnit(d[10..], height);
        return WriteHeader(d, MessageType.Area);
    }

    static int WriteHeader(Span<byte> d, MessageType type)
    {
        d[0] = Version;
        d[1] = (byte)type;
        BinaryPrimitives.WriteUInt16LittleEndian(d[2..], PayloadSizes[(int)type]);
        return HeaderSize + PayloadSizes[(int)type];
    }

    static double ToUnit(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadUInt16LittleEndian(p) / 65535.0;

    static void FromUnit(Span<byte> d, double value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(d, (ushort)Math.Round(Math.Clamp(value, 0, 1) * 65535));
}
