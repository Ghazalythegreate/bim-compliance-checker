namespace BimChecker.Core.Exports;

/// <summary>
/// Unpacks one zlib stream and says where it ended. The .NET streams do not tell how many bytes they used, and an NWC
/// is a row of such streams, so this small decoder (after Mark Adler's "puff") is used instead.
/// </summary>
internal static class Inflate
{
    private static readonly ushort[] LenBase = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
    private static readonly ushort[] LenExtra = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
    private static readonly ushort[] DistBase = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 };
    private static readonly ushort[] DistExtra = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
    private static readonly byte[] Order = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

    private sealed class Huffman { public readonly ushort[] Count = new ushort[16]; public ushort[] Symbol = new ushort[288]; }

    private sealed class State
    {
        public byte[] In = [];
        public int Pos, BitBuf, BitCnt;
        public MemoryStream Out = new();
        public int Limit;

        public int Bits(int need)
        {
            long val = BitBuf;
            while (BitCnt < need)
            {
                if (Pos >= In.Length) throw new InvalidDataException();
                val |= (long)In[Pos++] << BitCnt;
                BitCnt += 8;
            }
            BitBuf = (int)(val >> need);
            BitCnt -= need;
            return (int)(val & ((1L << need) - 1));
        }
    }

    /// <summary>
    /// The unpacked bytes of the zlib stream that starts at <paramref name="at"/>, and where the next byte after it is.
    /// Null when there is no valid stream there (wrong header, broken data, wrong checksum).
    /// </summary>
    public static byte[]? Zlib(byte[] data, int at, out int end, int limit = 256 * 1024 * 1024)
    {
        end = at;
        if (at + 6 > data.Length) return null;
        int cmf = data[at], flg = data[at + 1];
        if ((cmf & 0x0f) != 8 || (cmf >> 4) > 7 || ((cmf << 8) | flg) % 31 != 0 || (flg & 0x20) != 0) return null;
        var s = new State { In = data, Pos = at + 2, Limit = limit };
        try
        {
            int last;
            do
            {
                last = s.Bits(1);
                int type = s.Bits(2);
                if (type == 0) Stored(s);
                else if (type == 1) Codes(s, Fixed.Len, Fixed.Dist);
                else if (type == 2) Dynamic(s);
                else return null;
            } while (last == 0);
        }
        catch (InvalidDataException) { return null; }
        if (s.Pos + 4 > data.Length) return null;
        var bytes = s.Out.ToArray();
        uint want = ((uint)data[s.Pos] << 24) | ((uint)data[s.Pos + 1] << 16) | ((uint)data[s.Pos + 2] << 8) | data[s.Pos + 3];
        if (Adler(bytes) != want) return null;
        end = s.Pos + 4;
        return bytes;
    }

    private static uint Adler(byte[] b)
    {
        uint a = 1, c = 0;
        int i = 0;
        while (i < b.Length)
        {
            int n = Math.Min(5552, b.Length - i);
            for (int k = 0; k < n; k++) { a += b[i++]; c += a; }
            a %= 65521; c %= 65521;
        }
        return (c << 16) | a;
    }

    private static void Stored(State s)
    {
        s.BitBuf = 0; s.BitCnt = 0;
        if (s.Pos + 4 > s.In.Length) throw new InvalidDataException();
        int len = s.In[s.Pos] | (s.In[s.Pos + 1] << 8);
        int not = s.In[s.Pos + 2] | (s.In[s.Pos + 3] << 8);
        s.Pos += 4;
        if (len != (~not & 0xffff) || s.Pos + len > s.In.Length || s.Out.Length + len > s.Limit) throw new InvalidDataException();
        s.Out.Write(s.In, s.Pos, len);
        s.Pos += len;
    }

    private static int Decode(State s, Huffman h)
    {
        int code = 0, first = 0, index = 0;
        for (int len = 1; len <= 15; len++)
        {
            code |= s.Bits(1);
            int count = h.Count[len];
            if (code - count < first) return h.Symbol[index + (code - first)];
            index += count; first += count; first <<= 1; code <<= 1;
        }
        throw new InvalidDataException();
    }

    private static int Construct(Huffman h, ushort[] length, int offset, int n)
    {
        for (int len = 0; len <= 15; len++) h.Count[len] = 0;
        for (int sym = 0; sym < n; sym++) h.Count[length[offset + sym]]++;
        if (h.Count[0] == n) return 0;
        int left = 1;
        for (int len = 1; len <= 15; len++)
        {
            left <<= 1;
            left -= h.Count[len];
            if (left < 0) return left;
        }
        var offs = new ushort[16];
        for (int len = 1; len < 15; len++) offs[len + 1] = (ushort)(offs[len] + h.Count[len]);
        for (int sym = 0; sym < n; sym++)
            if (length[offset + sym] != 0) h.Symbol[offs[length[offset + sym]]++] = (ushort)sym;
        return left;
    }

    private static void Codes(State s, Huffman lencode, Huffman distcode)
    {
        var o = s.Out;
        while (true)
        {
            int symbol = Decode(s, lencode);
            if (symbol < 256)
            {
                if (o.Length >= s.Limit) throw new InvalidDataException();
                o.WriteByte((byte)symbol);
            }
            else if (symbol == 256) return;
            else
            {
                symbol -= 257;
                if (symbol >= 29) throw new InvalidDataException();
                int len = LenBase[symbol] + s.Bits(LenExtra[symbol]);
                symbol = Decode(s, distcode);
                if (symbol >= 30) throw new InvalidDataException();
                int dist = DistBase[symbol] + s.Bits(DistExtra[symbol]);
                if (dist > o.Length || o.Length + len > s.Limit) throw new InvalidDataException();
                var buf = o.GetBuffer();
                long from = o.Length - dist;
                for (int i = 0; i < len; i++)
                {
                    o.WriteByte(buf[from + i]);
                    buf = o.GetBuffer();
                }
            }
        }
    }

    private static class Fixed
    {
        public static readonly Huffman Len = new(), Dist = new() { Symbol = new ushort[30] };
        static Fixed()
        {
            var l = new ushort[288];
            int sym = 0;
            for (; sym < 144; sym++) l[sym] = 8;
            for (; sym < 256; sym++) l[sym] = 9;
            for (; sym < 280; sym++) l[sym] = 7;
            for (; sym < 288; sym++) l[sym] = 8;
            Construct(Len, l, 0, 288);
            for (sym = 0; sym < 30; sym++) l[sym] = 5;
            Construct(Dist, l, 0, 30);
        }
    }

    private static void Dynamic(State s)
    {
        var lengths = new ushort[320];
        var lencode = new Huffman();
        var distcode = new Huffman { Symbol = new ushort[30] };
        int nlen = s.Bits(5) + 257, ndist = s.Bits(5) + 1, ncode = s.Bits(4) + 4;
        if (nlen > 286 || ndist > 30) throw new InvalidDataException();
        int index;
        for (index = 0; index < ncode; index++) lengths[Order[index]] = (ushort)s.Bits(3);
        for (; index < 19; index++) lengths[Order[index]] = 0;
        if (Construct(lencode, lengths, 0, 19) != 0) throw new InvalidDataException();
        index = 0;
        while (index < nlen + ndist)
        {
            int symbol = Decode(s, lencode);
            if (symbol < 16) lengths[index++] = (ushort)symbol;
            else
            {
                int len = 0, repeat;
                if (symbol == 16)
                {
                    if (index == 0) throw new InvalidDataException();
                    len = lengths[index - 1];
                    repeat = 3 + s.Bits(2);
                }
                else if (symbol == 17) repeat = 3 + s.Bits(3);
                else repeat = 11 + s.Bits(7);
                if (index + repeat > nlen + ndist) throw new InvalidDataException();
                while (repeat-- > 0) lengths[index++] = (ushort)len;
            }
        }
        if (lengths[256] == 0) throw new InvalidDataException();
        int err = Construct(lencode, lengths, 0, nlen);
        if (err != 0 && (err < 0 || nlen != lencode.Count[0] + lencode.Count[1])) throw new InvalidDataException();
        err = Construct(distcode, lengths, nlen, ndist);
        if (err != 0 && (err < 0 || ndist != distcode.Count[0] + distcode.Count[1])) throw new InvalidDataException();
        Codes(s, lencode, distcode);
    }
}
