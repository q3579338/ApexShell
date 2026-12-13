using System.Buffers.Binary;

namespace SshWorkbench.Core;

// Wire format is independent of the terminal's configured character set.
// Advertise CRC-16, accept both CRC-16 and CRC-32 from peers.
internal static class ZWire
{
    internal const byte Esc = 0x18, End = 0x68, More = 0x69, AckMore = 0x6a, AckEnd = 0x6b;
    internal const byte Request = 0, Ready = 1, Init = 2, Ack = 3, FileInfo = 4, Skip = 5,
        Nak = 6, Finish = 8, Position = 9, Data = 10, Eof = 11;
    internal readonly record struct Frame(byte Type, uint Value, bool Wide = false);
    internal static ReadOnlySpan<byte> Prefix => "**\u0018B"u8;
    internal static readonly byte[] Cancel = [24,24,24,24,24,24,24,24,8,8,8,8,8,8,8,8];
    private static readonly ushort[] table = Enumerable.Range(0,256).Select(n =>
    {
        int c = n << 8;
        for (int j = 0; j < 8; j++) c = (c & 0x8000) == 0 ? c << 1 : (c << 1) ^ 0x1021;
        return (ushort)c;
    }).ToArray();

    private static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0;
        foreach (byte b in bytes) crc = (ushort)((crc << 8) ^ table[(crc >> 8) ^ b]);
        return crc;
    }

    private static bool Valid(ReadOnlySpan<byte> block, bool wide)
    {
        if (!wide) return Crc(block) == 0;
        uint crc = uint.MaxValue;
        foreach (var b in block)
        {
            crc ^= b;
            for (int n = 0; n < 8; n++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        return crc == 0xdebb20e3;
    }

    internal static byte[] Hex(byte type, uint value = 0)
    {
        Span<byte> header = stackalloc byte[7];
        header[0] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(header[1..], value);
        BinaryPrimitives.WriteUInt16BigEndian(header[5..], Crc(header[..5]));
        return System.Text.Encoding.ASCII.GetBytes("**\u0018B" + Convert.ToHexStringLower(header) +
            (type is Finish or Ack ? "\r\n" : "\r\n\u0011"));
    }

    private static void Quote(List<byte> bytes, byte b)
    {
        if ((b & 0x60) == 0) { bytes.Add(Esc); bytes.Add((byte)(b ^ 0x40)); }
        else bytes.Add(b);
    }

    internal static void Binary(List<byte> bytes, byte type, uint value)
    {
        bytes.AddRange([(byte)'*', Esc, (byte)'A']);
        Span<byte> header = stackalloc byte[7];
        header[0] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(header[1..], value);
        BinaryPrimitives.WriteUInt16BigEndian(header[5..], Crc(header[..5]));
        foreach (var b in header) Quote(bytes,b);
    }

    internal static void Packet(List<byte> bytes, ReadOnlySpan<byte> payload, byte end)
    {
        ushort crc = Crc(payload);
        crc = (ushort)((crc << 8) ^ table[(crc >> 8) ^ end]);
        foreach (var b in payload) Quote(bytes,b);
        bytes.Add(Esc);
        bytes.Add(end);
        Quote(bytes,(byte)(crc >> 8));
        Quote(bytes,(byte)crc);
        if (end == AckEnd) bytes.Add(0x11);
    }

    // Zero means incomplete, negative means malformed. Only enter file mode
    // after a complete, checksummed handshake, never from a printable command.
    internal static int TryHex(ReadOnlySpan<byte> wire, out Frame frame)
    {
        frame = default;
        if (wire.Length < 18) return 0;
        Span<byte> raw = stackalloc byte[7];
        if (!wire.StartsWith(Prefix) || Convert.FromHexString(wire.Slice(4,14),raw,out _,out _) != System.Buffers.OperationStatus.Done ||
            Crc(raw) != 0) return -1;
        frame = new(raw[0], BinaryPrimitives.ReadUInt32LittleEndian(raw[1..]));
        return 18;
    }

    // Returns the number of consumed octets, including the escaped checksum.
    internal static int Decode(ReadOnlySpan<byte> input, bool wide, bool data, Span<byte> result, out int size, out byte end)
    {
        int limit = data ? -1 : 5, count = 0;
        int checksum = wide ? 4 : 2;
        size = 0;
        end = 0;
        for (int i = 0; i < input.Length; i++)
        {
            byte b = input[i];
            if (b is 0x11 or 0x13 or 0x91 or 0x93) continue;
            if (b == Esc)
            {
                if (++i == input.Length) return 0;
                b = input[i];
                if (b is >= End and <= AckEnd && limit < 0)
                {
                    end = b;
                    limit = count + 1;
                }
                else if (b is 0x6c or 0x6d) b = b == 0x6c ? (byte)0x7f : (byte)0xff;
                else if ((b & 0x60) == 0x40) b ^= 0x40;
                else if (b == Esc) throw new OperationCanceledException();
                else throw new InvalidDataException();
            }
            if (count == result.Length) throw new InvalidDataException();
            result[count++] = b;
            if (limit >= 0 && count == limit + checksum)
            {
                if (!Valid(result[..count],wide)) throw new InvalidDataException();
                size = data ? limit - 1 : limit;
                return i + 1;
            }
        }
        return 0;
    }

    internal static int Header(ReadOnlySpan<byte> input, out Frame frame)
    {
        frame = default;
        if (input.Length < 3) return 0;
        if (input.StartsWith(Prefix))
        {
            int length = TryHex(input,out frame);
            if (length < 0) throw new InvalidDataException();
            if (length == 0 || input.Length < length + 2) return 0;
            if (input[length] != 13 || input[length+1] is not (10 or 138)) throw new InvalidDataException();
            length += 2;
            if (input.Length > length && input[length] == 17) length++;
            return length;
        }
        int prefix = input[1] == (byte)'*' ? 2 : 1;
        if (input.Length < prefix + 2) return 0;
        if (input[prefix] != Esc || input[prefix+1] is not (65 or 67)) throw new InvalidDataException();
        bool wide = input[prefix+1] == 67;
        Span<byte> raw = stackalloc byte[9];
        int used = Decode(input[(prefix+2)..],wide,false,raw,out _,out _);
        if (used == 0) return 0;
        frame = new(raw[0],BinaryPrimitives.ReadUInt32LittleEndian(raw[1..]),wide);
        return prefix + 2 + used;
    }
}
