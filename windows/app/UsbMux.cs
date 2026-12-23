using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Tavoletta;

readonly record struct UsbDevice(int Id, string Udid);

/// <summary>Il servizio di Apple (usbmuxd) che porta le connessioni TCP attraverso il cavo.</summary>
static class UsbMux
{
    public const int DefaultPort = 27015;

    const int HeaderSize = 16, MaxReply = 1 << 20, TimeoutMs = 3000;
    const uint HeaderVersion = 1, PlistMessage = 8;

    /// <summary>Dispositivi collegati con il cavo; quelli visti solo in Wi-Fi sono esclusi.</summary>
    public static List<UsbDevice> ListDevices(int muxPort)
    {
        using var socket = Open(muxPort);
        var devices = new List<UsbDevice>();
        foreach (var entry in Get(Request(socket, "ListDevices"), "DeviceList")?.Elements("dict") ?? [])
        {
            if (Get(entry, "Properties") is not { } properties || Get(properties, "ConnectionType")?.Value != "USB") continue;
            if (Integer(properties, "DeviceID") is { } id && Get(properties, "SerialNumber")?.Value is { } udid)
                devices.Add(new UsbDevice(id, udid));
        }
        return devices;
    }

    /// <summary>Apre una connessione verso una porta dell'iPad. Null se il servizio la rifiuta, per esempio perché l'app è chiusa.</summary>
    public static Socket? Connect(int muxPort, int deviceId, ushort port)
    {
        var socket = Open(muxPort);
        try
        {
            // La porta va in ordine di rete dentro un numero normale: 27900 (0x6CFC) diventa 0xFC6C.
            var reply = Request(socket, "Connect",
                $"<key>DeviceID</key><integer>{deviceId}</integer><key>PortNumber</key><integer>{BinaryPrimitives.ReverseEndianness(port)}</integer>");
            // Da qui in poi il socket è il collegamento diretto con l'app.
            if (Integer(reply, "Number") == 0) return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        socket.Dispose();
        return null;
    }

    /// <summary>Vero se il PC conserva l'autorizzazione dell'iPad. La risposta contiene chiavi private: non va mai scritta né mostrata.</summary>
    public static bool IsPaired(int muxPort, string udid)
    {
        using var socket = Open(muxPort);
        return Get(Request(socket, "ReadPairRecord", $"<key>PairRecordID</key><string>{SecurityElement.Escape(udid)}</string>"), "PairRecordData") != null;
    }

    static Socket Open(int muxPort)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true, ReceiveTimeout = TimeoutMs, SendTimeout = TimeoutMs
        };
        try
        {
            socket.Connect(IPAddress.Loopback, muxPort);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    static XElement Request(Socket socket, string type, string arguments = "")
    {
        Send(socket, $"<dict><key>MessageType</key><string>{type}</string><key>ClientVersionString</key><string>Tavoletta</string>" +
            $"<key>ProgName</key><string>Tavoletta</string><key>kLibUSBMuxVersion</key><integer>3</integer>{arguments}</dict>");
        return Receive(socket);
    }

    // Intestazione di 16 byte: lunghezza totale, versione, tipo, numero della richiesta.
    internal static void Send(Socket socket, string dictionary)
    {
        var body = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\">{dictionary}</plist>");
        var message = new byte[HeaderSize + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, message.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), HeaderVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(8), PlistMessage);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(12), 1);
        body.CopyTo(message, HeaderSize);
        socket.Send(message);
    }

    internal static XElement Receive(Socket socket)
    {
        var header = ReceiveExactly(socket, HeaderSize);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < HeaderSize or > MaxReply || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)) != PlistMessage)
            throw new ProtocolException("risposta del servizio Apple non riconosciuta");
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(ReceiveExactly(socket, length - HeaderSize)),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            return XElement.Load(reader).Element("dict") ?? throw new ProtocolException("risposta del servizio Apple vuota");
        }
        catch (XmlException e)
        {
            throw new ProtocolException($"risposta del servizio Apple illeggibile: {e.Message}");
        }
    }

    static byte[] ReceiveExactly(Socket socket, int count)
    {
        var data = new byte[count];
        for (int done = 0, n; done < count; done += n)
        {
            n = socket.Receive(data, done, count - done, SocketFlags.None);
            if (n == 0) throw new IOException("il servizio Apple ha chiuso la connessione");
        }
        return data;
    }

    internal static XElement? Get(XElement dictionary, string key) =>
        dictionary.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().FirstOrDefault();

    internal static int? Integer(XElement dictionary, string key) =>
        int.TryParse(Get(dictionary, key)?.Value, out int value) ? value : null;
}
