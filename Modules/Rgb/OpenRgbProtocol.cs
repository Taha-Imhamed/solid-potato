using System.Buffers.Binary;
using System.Text;

namespace MultiKeyDashboard.Modules.Rgb;

/// <summary>
/// OpenRGB SDK network protocol (Documentation/OpenRGBSDK.md in the OpenRGB repository).
/// Every packet is a 16-byte header ("ORGB", device index, packet id, payload size; little-endian)
/// followed by the payload. Strings are a uint16 length (including the trailing NUL) and the bytes.
/// Colours are 4 bytes: R, G, B, unused.
/// </summary>
internal static class OpenRgbPacket
{
    public const uint RequestControllerCount = 0;
    public const uint RequestControllerData = 1;
    public const uint RequestProtocolVersion = 40;
    public const uint SetClientName = 50;
    public const uint DeviceListUpdated = 100;
    public const uint UpdateLeds = 1050;
    public const uint UpdateZoneLeds = 1051;
    public const uint UpdateSingleLed = 1052;
    public const uint SetCustomMode = 1100;
    public const uint UpdateMode = 1101;

    /// <summary>Highest protocol version this client understands. Version 5+ servers send version-4 data when asked to.</summary>
    public const uint ClientProtocolVersion = 4;

    public const int HeaderSize = 16;
    public static ReadOnlySpan<byte> Magic => "ORGB"u8;

    public static byte[] Build(uint deviceIndex, uint packetId, ReadOnlySpan<byte> payload)
    {
        var buffer = new byte[HeaderSize + payload.Length];
        Magic.CopyTo(buffer);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), deviceIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8), packetId);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12), (uint)payload.Length);
        payload.CopyTo(buffer.AsSpan(HeaderSize));
        return buffer;
    }

    /// <summary>UPDATELEDS payload: data_size, num_colors, colours.</summary>
    public static byte[] LedsPayload(ReadOnlySpan<uint> colors)
    {
        int size = 4 + 2 + colors.Length * 4;
        var data = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)size);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)colors.Length);
        for (int i = 0; i < colors.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(6 + i * 4), colors[i]);
        return data;
    }

    /// <summary>UPDATEZONELEDS payload: data_size, zone_idx, num_colors, colours.</summary>
    public static byte[] ZoneLedsPayload(uint zone, ReadOnlySpan<uint> colors)
    {
        int size = 4 + 4 + 2 + colors.Length * 4;
        var data = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), zone);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)colors.Length);
        for (int i = 0; i < colors.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10 + i * 4), colors[i]);
        return data;
    }

    /// <summary>UPDATEMODE payload: data_size, mode_idx, mode data (fields depend on the protocol version).</summary>
    public static byte[] ModePayload(int modeIndex, RgbMode mode, uint protocol)
    {
        var w = new PacketWriter();
        w.U32(0); // size, patched below
        w.I32(modeIndex);
        w.Str(mode.Name);
        w.I32(mode.Value);
        w.U32(mode.Flags);
        w.U32(mode.SpeedMin);
        w.U32(mode.SpeedMax);
        if (protocol >= 3)
        {
            w.U32(mode.BrightnessMin);
            w.U32(mode.BrightnessMax);
        }
        w.U32(mode.ColorsMin);
        w.U32(mode.ColorsMax);
        w.U32(mode.Speed);
        if (protocol >= 3) w.U32(mode.Brightness);
        w.U32(mode.Direction);
        w.U32(mode.ColorMode);
        w.U16((ushort)mode.Colors.Length);
        foreach (uint c in mode.Colors) w.U32(c);
        var bytes = w.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
        return bytes;
    }

    public static byte[] ClientName(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        var data = new byte[bytes.Length + 1];
        bytes.CopyTo(data, 0);
        return data;
    }

    public static byte[] U32Payload(uint value)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, value);
        return data;
    }

    /// <summary>Colour as OpenRGB stores it: 0x00BBGGRR (bytes R, G, B, 0).</summary>
    public static uint Rgb(byte r, byte g, byte b) => (uint)(r | (g << 8) | (b << 16));

    public static (byte R, byte G, byte B) Split(uint c) => ((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));

    /// <summary>Parses a REQUEST_CONTROLLER_DATA reply in the given protocol version.</summary>
    public static RgbController ParseController(int index, ReadOnlySpan<byte> data, uint protocol)
    {
        var r = new PacketReader(data);
        uint dataSize = r.U32();
        if (dataSize > data.Length) throw new FormatException("Controller data is truncated.");

        var c = new RgbController { Index = index };
        c.Type = r.I32();
        c.Name = r.Str();
        if (protocol >= 1) c.Vendor = r.Str();
        c.Description = r.Str();
        c.Version = r.Str();
        c.Serial = r.Str();
        c.Location = r.Str();

        int modeCount = r.U16();
        c.ActiveMode = r.I32();
        for (int i = 0; i < modeCount; i++)
        {
            var m = new RgbMode { Name = r.Str(), Value = r.I32(), Flags = r.U32(), SpeedMin = r.U32(), SpeedMax = r.U32() };
            if (protocol >= 3)
            {
                m.BrightnessMin = r.U32();
                m.BrightnessMax = r.U32();
            }
            m.ColorsMin = r.U32();
            m.ColorsMax = r.U32();
            m.Speed = r.U32();
            if (protocol >= 3) m.Brightness = r.U32();
            m.Direction = r.U32();
            m.ColorMode = r.U32();
            int colors = r.U16();
            m.Colors = new uint[colors];
            for (int k = 0; k < colors; k++) m.Colors[k] = r.U32();
            c.Modes.Add(m);
        }

        int zoneCount = r.U16();
        for (int i = 0; i < zoneCount; i++)
        {
            var z = new RgbZone { Name = r.Str(), Type = r.I32(), LedsMin = r.U32(), LedsMax = r.U32(), LedsCount = r.U32() };
            int matrixLen = r.U16();
            if (matrixLen > 0)
            {
                z.MatrixHeight = r.U32();
                z.MatrixWidth = r.U32();
                r.Skip(matrixLen - 8);
            }
            if (protocol >= 4)
            {
                int segments = r.U16();
                for (int s = 0; s < segments; s++)
                {
                    z.Segments.Add(new RgbSegment { Name = r.Str(), Type = r.I32(), StartIndex = r.U32(), LedsCount = r.U32() });
                }
            }
            if (protocol >= 5) r.U32(); // zone flags (only when a newer version was negotiated)
            c.Zones.Add(z);
        }

        int ledCount = r.U16();
        for (int i = 0; i < ledCount; i++)
        {
            string name = r.Str();
            r.U32(); // led value
            c.LedNames.Add(name);
        }

        int colorCount = r.U16();
        c.Colors = new uint[colorCount];
        for (int i = 0; i < colorCount; i++) c.Colors[i] = r.U32();
        return c;
    }
}

internal sealed class RgbController
{
    public int Index { get; set; }
    public int Type { get; set; }
    public string Name { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Description { get; set; } = "";
    public string Version { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Location { get; set; } = "";
    public int ActiveMode { get; set; }
    public List<RgbMode> Modes { get; } = new();
    public List<RgbZone> Zones { get; } = new();
    public List<string> LedNames { get; } = new();
    public uint[] Colors { get; set; } = Array.Empty<uint>();

    /// <summary>Stable id across reconnects and restarts (index can change when hardware changes).</summary>
    public string Key => $"{Name}|{Location}|{Serial}";

    public int LedCount => Colors.Length;

    /// <summary>The mode the device was in before this app took over ("Direct" is the usual custom mode).</summary>
    public RgbMode? OriginalMode => ActiveMode >= 0 && ActiveMode < Modes.Count ? Modes[ActiveMode] : null;

    public static string TypeName(int type) => type switch
    {
        0 => "Motherboard",
        1 => "Memory",
        2 => "Graphics card",
        3 => "Cooler",
        4 => "LED strip",
        5 => "Keyboard",
        6 => "Mouse",
        7 => "Mouse mat",
        8 => "Headset",
        9 => "Headset stand",
        10 => "Gamepad",
        11 => "Light",
        12 => "Speaker",
        13 => "Virtual",
        14 => "Storage",
        15 => "Case",
        16 => "Microphone",
        17 => "Accessory",
        18 => "Keypad",
        _ => "Device"
    };
}

internal sealed class RgbMode
{
    public string Name { get; set; } = "";
    public int Value { get; set; }
    public uint Flags { get; set; }
    public uint SpeedMin { get; set; }
    public uint SpeedMax { get; set; }
    public uint BrightnessMin { get; set; }
    public uint BrightnessMax { get; set; }
    public uint ColorsMin { get; set; }
    public uint ColorsMax { get; set; }
    public uint Speed { get; set; }
    public uint Brightness { get; set; }
    public uint Direction { get; set; }
    public uint ColorMode { get; set; }
    public uint[] Colors { get; set; } = Array.Empty<uint>();
}

internal sealed class RgbZone
{
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public uint LedsMin { get; set; }
    public uint LedsMax { get; set; }
    public uint LedsCount { get; set; }
    public uint MatrixHeight { get; set; }
    public uint MatrixWidth { get; set; }
    public List<RgbSegment> Segments { get; } = new();
}

internal sealed class RgbSegment
{
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public uint StartIndex { get; set; }
    public uint LedsCount { get; set; }
}

internal ref struct PacketReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _pos;

    public PacketReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _pos = 0;
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _pos + count > _data.Length) throw new FormatException("Controller data ended early.");
        var span = _data.Slice(_pos, count);
        _pos += count;
        return span;
    }

    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public void Skip(int count) => Take(count);

    public string Str()
    {
        int len = U16();
        var bytes = Take(len);
        int end = bytes.IndexOf((byte)0);
        if (end >= 0) bytes = bytes[..end];
        return Encoding.UTF8.GetString(bytes);
    }
}

internal sealed class PacketWriter
{
    private readonly List<byte> _bytes = new();

    public void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); _bytes.AddRange(b.ToArray()); }
    public void I32(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); _bytes.AddRange(b.ToArray()); }
    public void U16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); _bytes.AddRange(b.ToArray()); }

    public void Str(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        U16((ushort)(bytes.Length + 1));
        _bytes.AddRange(bytes);
        _bytes.Add(0);
    }

    public byte[] ToArray() => _bytes.ToArray();
}
