using System.Buffers.Binary;
using System.Text;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>The single question of a DNS query.</summary>
internal readonly record struct DnsQuestion(string Name, ushort Type, ushort Class, int EndOffset);

/// <summary>
/// Minimal, allocation-light DNS wire format helpers (RFC 1035). Everything here is defensive:
/// any packet can be malformed, so every read is bounds-checked and parsing failures return false
/// instead of throwing.
/// </summary>
internal static class DnsMessage
{
    public const ushort TypeA = 1;
    public const ushort TypeCname = 5;
    public const ushort TypeSoa = 6;
    public const ushort TypePtr = 12;
    public const ushort TypeMx = 15;
    public const ushort TypeTxt = 16;
    public const ushort TypeAaaa = 28;
    public const ushort TypeSrv = 33;
    public const ushort TypeOpt = 41;
    public const ushort TypeSvcb = 64;
    public const ushort TypeHttps = 65;

    public const int RcodeNoError = 0;
    public const int RcodeFormErr = 1;
    public const int RcodeServFail = 2;
    public const int RcodeNxDomain = 3;
    public const int RcodeNotImp = 4;
    public const int RcodeRefused = 5;

    public const int HeaderSize = 12;
    public const int MaxNameLength = 255;

    public static ushort ReadId(ReadOnlySpan<byte> p) => p.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(p) : (ushort)0;
    public static void WriteId(Span<byte> p, ushort id) => BinaryPrimitives.WriteUInt16BigEndian(p, id);
    public static bool IsResponse(ReadOnlySpan<byte> p) => p.Length >= 3 && (p[2] & 0x80) != 0;
    public static int Opcode(ReadOnlySpan<byte> p) => p.Length >= 3 ? (p[2] >> 3) & 0x0F : 0;
    public static int Rcode(ReadOnlySpan<byte> p) => p.Length >= 4 ? p[3] & 0x0F : 0;
    public static bool IsTruncated(ReadOnlySpan<byte> p) => p.Length >= 3 && (p[2] & 0x02) != 0;
    private static ushort U16(ReadOnlySpan<byte> p, int at) => BinaryPrimitives.ReadUInt16BigEndian(p.Slice(at, 2));

    public static string TypeName(ushort type) => type switch
    {
        TypeA => "A",
        TypeAaaa => "AAAA",
        TypeCname => "CNAME",
        TypeSoa => "SOA",
        TypePtr => "PTR",
        TypeMx => "MX",
        TypeTxt => "TXT",
        TypeSrv => "SRV",
        TypeSvcb => "SVCB",
        TypeHttps => "HTTPS",
        2 => "NS",
        255 => "ANY",
        _ => "TYPE" + type
    };

    /// <summary>
    /// Parses a standard query. Returns false (with an rcode to answer, or -1 to drop) for anything else.
    /// The name is lower-cased, without the trailing dot; unusual bytes are escaped as \DDD.
    /// </summary>
    public static bool TryParseQuery(ReadOnlySpan<byte> p, out DnsQuestion question, out int udpSize, out int failRcode)
    {
        question = default;
        udpSize = 512;
        failRcode = -1;
        if (p.Length < HeaderSize || p.Length > 65535) return false;
        if (IsResponse(p)) return false;                 // never answer responses: no reflection loops
        failRcode = RcodeFormErr;
        if (Opcode(p) != 0) { failRcode = RcodeNotImp; return false; }

        int qd = U16(p, 4), an = U16(p, 6), ns = U16(p, 8), ar = U16(p, 10);
        if (qd != 1) return false;

        int pos = HeaderSize;
        if (!TryReadQuestionName(p, ref pos, out string name)) return false;
        if (pos + 4 > p.Length) return false;
        ushort type = U16(p, pos);
        ushort cls = U16(p, pos + 2);
        pos += 4;
        question = new DnsQuestion(name, type, cls, pos);

        // EDNS(0): the OPT record in the additional section carries the client's UDP buffer size.
        // Problems past the question are tolerated: the question is what matters.
        int records = an + ns + ar;
        for (int i = 0; i < records && i < 64; i++)
        {
            if (!SkipName(p, ref pos)) break;
            if (pos + 10 > p.Length) break;
            ushort rtype = U16(p, pos);
            ushort rclass = U16(p, pos + 2);
            int rdlen = U16(p, pos + 8);
            pos += 10;
            if (pos + rdlen > p.Length) break;
            if (rtype == TypeOpt && i >= an + ns) udpSize = Math.Clamp((int)rclass, 512, 4096);
            pos += rdlen;
        }
        failRcode = -1;
        return true;
    }

    /// <summary>Reads an uncompressed name (queries never need compression in the first question).</summary>
    private static bool TryReadQuestionName(ReadOnlySpan<byte> p, ref int pos, out string name)
    {
        name = "";
        var sb = new StringBuilder(64);
        int total = 0;
        while (true)
        {
            if (pos >= p.Length) return false;
            int len = p[pos];
            if (len == 0) { pos++; break; }
            if ((len & 0xC0) != 0) return false;          // pointers / reserved label types: malformed here
            if (pos + 1 + len > p.Length) return false;
            total += len + 1;
            if (total > MaxNameLength) return false;
            if (sb.Length > 0) sb.Append('.');
            for (int i = 1; i <= len; i++)
            {
                byte b = p[pos + i];
                if (b >= 'A' && b <= 'Z') sb.Append((char)(b + 32));
                else if (b > 0x20 && b < 0x7F && b != '.' && b != '\\') sb.Append((char)b);
                else sb.Append('\\').Append(b.ToString("D3"));
            }
            pos += 1 + len;
        }
        name = sb.ToString();
        return true;
    }

    /// <summary>Skips a possibly compressed name.</summary>
    public static bool SkipName(ReadOnlySpan<byte> p, ref int pos)
    {
        int guard = 0;
        while (pos < p.Length && guard++ < 128)
        {
            int len = p[pos];
            if (len == 0) { pos++; return true; }
            if ((len & 0xC0) == 0xC0) { pos += 2; return pos <= p.Length; }
            if ((len & 0xC0) != 0) return false;
            pos += 1 + len;
        }
        return false;
    }

    /// <summary>Header-only (plus question when available) error response.</summary>
    public static byte[] BuildError(ReadOnlySpan<byte> query, int rcode, DnsQuestion? question)
    {
        int qlen = question is { } q ? q.EndOffset - HeaderSize : 0;
        var r = new byte[HeaderSize + qlen];
        WriteHeader(r, query, rcode, question != null ? 1 : 0, 0);
        if (qlen > 0) query.Slice(HeaderSize, qlen).CopyTo(r.AsSpan(HeaderSize));
        return r;
    }

    /// <summary>
    /// Answer for a blocked name: 0.0.0.0 for A, :: for AAAA, an empty answer (NODATA) for other types,
    /// or NXDOMAIN for everything when <paramref name="nxDomain"/> is set.
    /// </summary>
    public static byte[] BuildBlocked(ReadOnlySpan<byte> query, DnsQuestion q, bool nxDomain, uint ttl)
    {
        int qlen = q.EndOffset - HeaderSize;
        int rdlen = q.Type == TypeA ? 4 : q.Type == TypeAaaa ? 16 : 0;
        bool answer = !nxDomain && rdlen > 0 && q.Class == 1;
        var r = new byte[HeaderSize + qlen + (answer ? 12 + rdlen : 0)];
        WriteHeader(r, query, nxDomain ? RcodeNxDomain : RcodeNoError, 1, answer ? 1 : 0);
        query.Slice(HeaderSize, qlen).CopyTo(r.AsSpan(HeaderSize));
        if (answer)
        {
            var a = r.AsSpan(HeaderSize + qlen);
            a[0] = 0xC0; a[1] = 0x0C;                                   // pointer to the question name
            BinaryPrimitives.WriteUInt16BigEndian(a.Slice(2), q.Type);
            BinaryPrimitives.WriteUInt16BigEndian(a.Slice(4), 1);       // IN
            BinaryPrimitives.WriteUInt32BigEndian(a.Slice(6), ttl);
            BinaryPrimitives.WriteUInt16BigEndian(a.Slice(10), (ushort)rdlen);
            // RDATA stays zero: 0.0.0.0 or ::
        }
        return r;
    }

    private static void WriteHeader(Span<byte> r, ReadOnlySpan<byte> query, int rcode, int qd, int an)
    {
        r[0] = query.Length > 0 ? query[0] : (byte)0;
        r[1] = query.Length > 1 ? query[1] : (byte)0;
        byte qflags = query.Length > 2 ? query[2] : (byte)0;
        r[2] = (byte)(0x80 | (qflags & 0x78) | (qflags & 0x01));       // QR, opcode, RD
        r[3] = (byte)(0x80 | (rcode & 0x0F));                          // RA, rcode
        BinaryPrimitives.WriteUInt16BigEndian(r.Slice(4), (ushort)qd);
        BinaryPrimitives.WriteUInt16BigEndian(r.Slice(6), (ushort)an);
    }

    /// <summary>A response too large for UDP: header + question with the TC bit, so the client retries over TCP.</summary>
    public static byte[] Truncate(byte[] response, DnsQuestion q, ReadOnlySpan<byte> query)
    {
        var r = BuildError(query, Rcode(response), q);
        r[2] |= 0x02;
        r[3] = response[3];
        return r;
    }

    /// <summary>
    /// Validates an upstream response and finds the TTL field offsets of every record (except OPT),
    /// so cached copies can count their TTLs down. Returns false for malformed responses.
    /// </summary>
    public static bool TryScanResponse(ReadOnlySpan<byte> p, out List<int> ttlOffsets, out uint minTtl)
    {
        ttlOffsets = new List<int>();
        minTtl = uint.MaxValue;
        if (p.Length < HeaderSize || !IsResponse(p)) return false;
        int qd = U16(p, 4), an = U16(p, 6), ns = U16(p, 8), ar = U16(p, 10);
        if (qd > 4) return false;
        int pos = HeaderSize;
        for (int i = 0; i < qd; i++)
        {
            if (!SkipName(p, ref pos)) return false;
            pos += 4;
            if (pos > p.Length) return false;
        }
        int total = an + ns + ar;
        if (total > 1000) return false;
        for (int i = 0; i < total; i++)
        {
            if (!SkipName(p, ref pos)) return false;
            if (pos + 10 > p.Length) return false;
            ushort type = U16(p, pos);
            uint ttl = BinaryPrimitives.ReadUInt32BigEndian(p.Slice(pos + 4, 4));
            int rdlen = U16(p, pos + 8);
            if (type != TypeOpt)
            {
                ttlOffsets.Add(pos + 4);
                if (type == TypeSoa && i >= an && i < an + ns)
                {
                    // Negative answers: RFC 2308, the TTL is min(SOA TTL, SOA MINIMUM).
                    if (rdlen >= 4 && pos + 10 + rdlen <= p.Length)
                    {
                        uint soaMin = BinaryPrimitives.ReadUInt32BigEndian(p.Slice(pos + 10 + rdlen - 4, 4));
                        ttl = Math.Min(ttl, soaMin);
                    }
                }
                minTtl = Math.Min(minTtl, ttl);
            }
            pos += 10 + rdlen;
            if (pos > p.Length) return false;
        }
        return true;
    }

    /// <summary>True when the response answers the same question (name and type).</summary>
    public static bool QuestionMatches(ReadOnlySpan<byte> response, DnsQuestion q)
    {
        if (response.Length < HeaderSize || U16(response, 4) != 1) return false;
        int pos = HeaderSize;
        if (!TryReadQuestionName(response, ref pos, out string name)) return false;
        if (pos + 4 > response.Length) return false;
        return name == q.Name && U16(response, pos) == q.Type;
    }

    /// <summary>Builds a simple recursive query (used for health probes and tests).</summary>
    public static byte[] BuildQuery(string name, ushort type, ushort id = 0, bool edns = false)
    {
        var labels = name.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        int nameLen = labels.Sum(l => Encoding.ASCII.GetByteCount(l) + 1) + 1;
        var q = new byte[HeaderSize + nameLen + 4 + (edns ? 11 : 0)];
        BinaryPrimitives.WriteUInt16BigEndian(q, id);
        q[2] = 0x01;                                                   // RD
        q[5] = 1;                                                      // QDCOUNT
        if (edns) q[11] = 1;                                           // ARCOUNT
        int pos = HeaderSize;
        foreach (var label in labels)
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            q[pos++] = (byte)bytes.Length;
            bytes.CopyTo(q, pos);
            pos += bytes.Length;
        }
        q[pos++] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(q.AsSpan(pos), type);
        BinaryPrimitives.WriteUInt16BigEndian(q.AsSpan(pos + 2), 1);
        pos += 4;
        if (edns)
        {
            q[pos] = 0;                                                // root name
            BinaryPrimitives.WriteUInt16BigEndian(q.AsSpan(pos + 1), TypeOpt);
            BinaryPrimitives.WriteUInt16BigEndian(q.AsSpan(pos + 3), 1232);
        }
        return q;
    }

    /// <summary>Reads A/AAAA answers (for tests and the "Test a domain" box).</summary>
    public static List<string> ReadAddresses(ReadOnlySpan<byte> p)
    {
        var list = new List<string>();
        if (p.Length < HeaderSize) return list;
        int qd = U16(p, 4), an = U16(p, 6);
        int pos = HeaderSize;
        for (int i = 0; i < qd; i++) { if (!SkipName(p, ref pos)) return list; pos += 4; }
        for (int i = 0; i < an; i++)
        {
            if (!SkipName(p, ref pos) || pos + 10 > p.Length) return list;
            ushort type = U16(p, pos);
            int rdlen = U16(p, pos + 8);
            pos += 10;
            if (pos + rdlen > p.Length) return list;
            if ((type == TypeA && rdlen == 4) || (type == TypeAaaa && rdlen == 16))
                list.Add(new System.Net.IPAddress(p.Slice(pos, rdlen)).ToString());
            pos += rdlen;
        }
        return list;
    }
}
