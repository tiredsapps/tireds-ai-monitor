using System.Text;
using System.Text.RegularExpressions;

namespace AIMonitor.Services.Shootout;

/// <summary>The few facts the Shootout needs from a GGUF file's header (read-only; only the header is read, the
/// tokenizer arrays are skipped, the weights never touched).</summary>
public sealed class GgufInfo
{
    public string Arch = "", Name = "", Type = "";
    public int? FileType, ContextLength, Layers, HeadsKv, Heads, KeyLength, ValueLength, Embedding, SplitCount, SplitNo;
    public long TensorCount;
    public bool IsAdapterOrProjector => Type is "mmproj" or "adapter" || Arch is "clip" || Arch.StartsWith("mtp", StringComparison.OrdinalIgnoreCase);

    /// <summary>Bytes of conversation memory (K and V) per token, at 1 byte a value (q8/int8, what the Shootout uses);
    /// null when the header doesn't say. An over-estimate for models with sliding-window or linear-attention layers.</summary>
    public long? KvBytesPerToken
    {
        get
        {
            if (Layers is not int l || l <= 0) return null;
            int kvh = HeadsKv ?? Heads ?? 0;
            int hd = KeyLength ?? (Embedding is int e && Heads is int h && h > 0 ? e / h : 0);
            int vd = ValueLength ?? hd;
            if (kvh <= 0 || hd <= 0) return null;
            return (long)l * kvh * (hd + vd);
        }
    }

    static readonly Dictionary<int, string> FileTypes = new()
    {
        [0] = "F32", [1] = "F16", [2] = "Q4_0", [3] = "Q4_1", [7] = "Q8_0", [8] = "Q5_0", [9] = "Q5_1", [10] = "Q2_K", [11] = "Q3_K_S",
        [12] = "Q3_K_M", [13] = "Q3_K_L", [14] = "Q4_K_S", [15] = "Q4_K_M", [16] = "Q5_K_S", [17] = "Q5_K_M", [18] = "Q6_K",
        [19] = "IQ2_XXS", [20] = "IQ2_XS", [21] = "Q2_K_S", [22] = "IQ3_XS", [23] = "IQ3_XXS", [24] = "IQ1_S", [25] = "IQ4_NL",
        [26] = "IQ3_S", [27] = "IQ3_M", [28] = "IQ2_S", [29] = "IQ2_M", [30] = "IQ4_XS", [31] = "IQ1_M", [32] = "BF16",
        [36] = "TQ1_0", [37] = "TQ2_0", [38] = "MXFP4",
    };

    static readonly Regex QuantRx = new(@"(?<![A-Za-z0-9])((?:UD-)?(?:IQ[1-4]_(?:XXS|XS|S|M|NL)|Q[2-8]_K(?:_(?:XL|L|M|S))?|Q[4-8]_[01]|TQ[12]_0|MXFP4|NVFP4|BF16|F16|F32))(?![A-Za-z0-9])", RegexOptions.IgnoreCase);

    /// <summary>The quant: from the file name when it says (keeps "UD-Q4_K_XL"), else from the header.</summary>
    public static string Quant(string fileName, int? fileType)
    {
        var m = QuantRx.Matches(fileName);
        if (m.Count > 0) return m[^1].Groups[1].Value.ToUpperInvariant();
        return fileType is int t && FileTypes.TryGetValue(t, out var q) ? q : "";
    }

    public static GgufInfo? Read(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var r = new BinaryReader(fs, Encoding.UTF8);
            if (r.ReadUInt32() != 0x46554747) return null;          // "GGUF"
            var version = r.ReadUInt32(); if (version < 2) return null;
            var g = new GgufInfo { TensorCount = (long)r.ReadUInt64() };
            var kvCount = (long)r.ReadUInt64();
            var vals = new Dictionary<string, object?>();
            for (long i = 0; i < kvCount; i++)
            {
                var key = Str(r);
                var type = r.ReadUInt32();
                vals[key] = Value(r, type);
            }
            string S(string k) => vals.TryGetValue(k, out var v) && v is string s ? s : "";
            int? I(string k) => vals.TryGetValue(k, out var v) ? v switch { uint u => (int)Math.Min(u, int.MaxValue), int n => n, ulong ul => (int)Math.Min(ul, (ulong)int.MaxValue), long l => (int)Math.Min(l, int.MaxValue), ushort us => us, short sh => sh, _ => null } : null;
            g.Arch = S("general.architecture"); g.Name = S("general.name"); g.Type = S("general.type");
            g.FileType = I("general.file_type");
            var a = g.Arch;
            g.ContextLength = I(a + ".context_length"); g.Layers = I(a + ".block_count");
            g.HeadsKv = I(a + ".attention.head_count_kv"); g.Heads = I(a + ".attention.head_count");
            g.KeyLength = I(a + ".attention.key_length"); g.ValueLength = I(a + ".attention.value_length");
            g.Embedding = I(a + ".embedding_length");
            g.SplitCount = I("split.count"); g.SplitNo = I("split.no");
            return g;
        }
        catch { return null; }
    }

    static string Str(BinaryReader r)
    {
        var n = (long)r.ReadUInt64();
        if (n < 0 || n > 1 << 24) throw new InvalidDataException("bad string length");
        return Encoding.UTF8.GetString(r.ReadBytes((int)n));
    }

    static object? Value(BinaryReader r, uint type)
    {
        switch (type)
        {
            case 0: return r.ReadByte();
            case 1: return r.ReadSByte();
            case 2: return r.ReadUInt16();
            case 3: return r.ReadInt16();
            case 4: return r.ReadUInt32();
            case 5: return r.ReadInt32();
            case 6: return r.ReadSingle();
            case 7: return r.ReadByte() != 0;
            case 8: return Str(r);
            case 9:
                {   // arrays (the tokenizer's) are skipped, not kept
                    var et = r.ReadUInt32(); var n = (long)r.ReadUInt64();
                    int fixedSize = et switch { 0 or 1 or 7 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 10 or 11 or 12 => 8, _ => 0 };
                    if (fixedSize > 0) r.BaseStream.Seek(n * fixedSize, SeekOrigin.Current);
                    else for (long i = 0; i < n; i++) Value(r, et);
                    return null;
                }
            case 10: return r.ReadUInt64();
            case 11: return r.ReadInt64();
            case 12: return r.ReadDouble();
            default: throw new InvalidDataException("unknown GGUF value type " + type);
        }
    }
}
