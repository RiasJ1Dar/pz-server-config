using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace PzCfg.Core;

/// <summary>
/// Reads the int-array constants a Java class builds in its initialisers (static or instance), such as
/// <c>static final int[] t = {1, 2, 3}</c> or <c>int[][] t = {{1}, {2, 3}}</c>. The program uses it to take a few
/// lookup tables from the installed game's jar at run time instead of carrying copies of them.
/// </summary>
public static class JavaClass
{
    /// <summary>Field name -> the array assigned to it (int[] or object[] of int[]), from every method of the class.</summary>
    public static Dictionary<string, object> IntArrays(byte[] cls)
    {
        var r = new Reader(cls);
        if (r.U4() != 0xCAFEBABE) throw new InvalidDataException("not a class file");
        r.Pos += 4;
        var count = r.U2();
        var tags = new byte[count];
        var offs = new int[count];
        for (var i = 1; i < count; i++)
        {
            tags[i] = r.U1();
            offs[i] = r.Pos;
            switch (tags[i])
            {
                case 1: { var l = r.U2(); r.Pos += l; break; }
                case 3 or 4 or 9 or 10 or 11 or 12 or 17 or 18: r.Pos += 4; break;
                case 5 or 6: r.Pos += 8; i++; break;
                case 7 or 8 or 16 or 19 or 20: r.Pos += 2; break;
                case 15: r.Pos += 3; break;
                default: throw new InvalidDataException($"constant tag {tags[i]}");
            }
        }
        string Utf(int i) => Encoding.UTF8.GetString(cls, offs[i] + 2, BinaryPrimitives.ReadUInt16BigEndian(cls.AsSpan(offs[i])));
        int U2At(int at) => BinaryPrimitives.ReadUInt16BigEndian(cls.AsSpan(at));
        string FieldName(int i) => Utf(U2At(offs[U2At(offs[i] + 2)]));   // Fieldref -> NameAndType -> name

        r.Pos += 6;
        var interfaces = r.U2();
        r.Pos += interfaces * 2;
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        for (var pass = 0; pass < 2; pass++) // fields, then methods
        {
            var n = r.U2();
            for (var m = 0; m < n; m++)
            {
                r.Pos += 6;
                var attrs = r.U2();
                for (var a = 0; a < attrs; a++)
                {
                    var name = Utf(r.U2());
                    var len = (int)r.U4();
                    var end = r.Pos + len;
                    if (pass == 1 && name == "Code")
                    {
                        r.Pos += 4;
                        var codeLen = (int)r.U4();
                        Run(cls.AsSpan(r.Pos, codeLen), tags, offs, cls, FieldName, result);
                    }
                    r.Pos = end;
                }
            }
        }
        return result;
    }

    private sealed class Unknown { public static readonly Unknown Value = new(); }

    private static void Run(ReadOnlySpan<byte> code, byte[] tags, int[] offs, byte[] cls, Func<int, string> fieldName, Dictionary<string, object> result)
    {
        var stack = new List<object>();
        object Pop() { if (stack.Count == 0) return Unknown.Value; var v = stack[^1]; stack.RemoveAt(stack.Count - 1); return v; }
        var pc = 0;
        while (pc < code.Length)
        {
            var op = code[pc];
            var len = Length(code, pc);
            switch (op)
            {
                case >= 0x02 and <= 0x08: stack.Add(op - 0x03); break;                           // iconst_m1..iconst_5
                case 0x10: stack.Add((int)(sbyte)code[pc + 1]); break;                           // bipush
                case 0x11: stack.Add((int)BinaryPrimitives.ReadInt16BigEndian(code[(pc + 1)..])); break; // sipush
                case 0x12 or 0x13:                                                                // ldc, ldc_w
                {
                    var i = op == 0x12 ? code[pc + 1] : BinaryPrimitives.ReadUInt16BigEndian(code[(pc + 1)..]);
                    stack.Add(tags[i] == 3 ? BinaryPrimitives.ReadInt32BigEndian(cls.AsSpan(offs[i])) : Unknown.Value);
                    break;
                }
                case 0xBC or 0xBD:                                                                // newarray, anewarray
                {
                    var n = Pop();
                    stack.Add(n is int k and >= 0 and < 1 << 20 ? (op == 0xBC ? new int[k] : new object[k]) : Unknown.Value);
                    break;
                }
                case 0x59: stack.Add(stack.Count > 0 ? stack[^1] : Unknown.Value); break;       // dup
                case 0x4F or 0x53:                                                                // iastore, aastore
                {
                    var v = Pop(); var i = Pop(); var arr = Pop();
                    if (i is int k && arr is int[] ia && v is int iv && (uint)k < (uint)ia.Length) ia[k] = iv;
                    else if (i is int k2 && arr is object[] oa && (uint)k2 < (uint)oa.Length) oa[k2] = v;
                    break;
                }
                case 0x2A: stack.Add(Unknown.Value); break;                                       // aload_0
                case 0xB3 or 0xB5:                                                                // putstatic, putfield
                {
                    var v = Pop();
                    if (op == 0xB5) Pop();
                    if (v is int[] or object[]) result[fieldName(BinaryPrimitives.ReadUInt16BigEndian(code[(pc + 1)..]))] = v;
                    break;
                }
                default: stack.Clear(); break;
            }
            pc += len;
        }
    }

    /// <summary>The length of the JVM instruction at pc.</summary>
    private static int Length(ReadOnlySpan<byte> code, int pc)
    {
        var op = code[pc];
        switch (op)
        {
            case 0x10 or 0x12 or (>= 0x15 and <= 0x19) or (>= 0x36 and <= 0x3A) or 0xA9 or 0xBC: return 2;
            case 0x11 or 0x13 or 0x14 or 0x84 or (>= 0x99 and <= 0xA8) or (>= 0xB2 and <= 0xB8) or 0xBB or 0xBD or 0xC0 or 0xC1 or 0xC6 or 0xC7: return 3;
            case 0xC5: return 4;
            case 0xB9 or 0xBA or 0xC8 or 0xC9: return 5;
            case 0xC4: return code[pc + 1] == 0x84 ? 6 : 4;
            case 0xAA:
            {
                var p = (pc + 4) & ~3;
                int lo = BinaryPrimitives.ReadInt32BigEndian(code[(p + 4)..]), hi = BinaryPrimitives.ReadInt32BigEndian(code[(p + 8)..]);
                return p + 12 + (hi - lo + 1) * 4 - pc;
            }
            case 0xAB:
            {
                var p = (pc + 4) & ~3;
                return p + 8 + BinaryPrimitives.ReadInt32BigEndian(code[(p + 4)..]) * 8 - pc;
            }
            default: return 1;
        }
    }

    /// <summary>A class file from a jar, or null when the jar or the class is missing.</summary>
    public static byte[]? FromJar(string jar, string className)
    {
        if (!File.Exists(jar)) return null;
        using var zip = ZipFile.OpenRead(jar);
        var e = zip.GetEntry(className.Replace('.', '/') + ".class");
        if (e is null) return null;
        using var s = e.Open();
        var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private ref struct Reader(byte[] data)
    {
        private readonly byte[] _d = data;
        public int Pos;
        public byte U1() => _d[Pos++];
        public int U2() { var v = BinaryPrimitives.ReadUInt16BigEndian(_d.AsSpan(Pos)); Pos += 2; return v; }
        public uint U4() { var v = BinaryPrimitives.ReadUInt32BigEndian(_d.AsSpan(Pos)); Pos += 4; return v; }
    }
}
