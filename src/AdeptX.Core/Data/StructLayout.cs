// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
using System;
using System.Collections.Generic;
using AdeptX.Util;

namespace AdeptX.Data
{
    /// <summary>
    /// Computes C struct field offsets the way IBM VisualAge C++ for OS/2 lays them out
    /// (natural alignment, 4-byte max for 32-bit scalars) or fully packed (#pragma pack(1)).
    /// Original AdeptXBBS was built with VAC++ ("AdeptXBBS (VAC++)" in SMTP2Adept.exe).
    /// </summary>
    public sealed class StructLayout
    {
        readonly Dictionary<string, (int off, int size)> fields = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        readonly bool packed;
        int pos, maxAlign = 1;
        public int Size { get; private set; }

        public StructLayout(bool packed) { this.packed = packed; }

        public StructLayout F(string name, int size, int align)
        {
            if (!packed && align > 1) { pos = (pos + align - 1) / align * align; maxAlign = Math.Max(maxAlign, align); }
            fields[name] = (pos, size);
            pos += size;
            Size = packed ? pos : (pos + maxAlign - 1) / maxAlign * maxAlign;
            return this;
        }
        public StructLayout Chars(string n, int len) => F(n, len, 1);
        public StructLayout U8(string n) => F(n, 1, 1);
        public StructLayout U16(string n) => F(n, 2, 2);
        public StructLayout U32(string n) => F(n, 4, 4);

        public int Off(string n) => fields[n].off;
        public int Len(string n) => fields[n].size;
        public bool Has(string n) => fields.ContainsKey(n);
    }

    /// <summary>Accessor wrapping a record buffer with its layout.</summary>
    public class Rec
    {
        public readonly StructLayout L;
        public readonly byte[] B;
        public Rec(StructLayout l, byte[] b = null) { L = l; B = b ?? new byte[l.Size]; }
        public string S(string f) => Bin.ReadZ(B, L.Off(f), L.Len(f));
        public void S(string f, string v) => Bin.WriteZ(B, L.Off(f), L.Len(f), v);
        public uint U(string f)
        {
            int o = L.Off(f);
            switch (L.Len(f)) { case 1: return B[o]; case 2: return Bin.U16(B, o); default: return Bin.U32(B, o); }
        }
        public int I(string f)
        {
            int o = L.Off(f);
            switch (L.Len(f)) { case 1: return (sbyte)B[o]; case 2: return Bin.S16(B, o); default: return Bin.S32(B, o); }
        }
        public void U(string f, long v)
        {
            int o = L.Off(f);
            switch (L.Len(f)) { case 1: B[o] = (byte)v; break; case 2: Bin.W16(B, o, (int)v); break; default: Bin.W32(B, o, v); break; }
        }
    }
}
