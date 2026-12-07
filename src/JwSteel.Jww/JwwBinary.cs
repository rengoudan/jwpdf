using System.Text;

namespace JwSteel.Jww;

/// <summary>MFC の CArchive と同じ形式でプリミティブを読む。</summary>
internal sealed class JwwBinaryReader
{
    private readonly byte[] _data;
    public int Position { get; set; }

    public JwwBinaryReader(byte[] data, int position = 0)
    {
        _data = data;
        Position = position;
    }

    public bool AtEnd => Position >= _data.Length;
    public int Remaining => _data.Length - Position;

    private void Need(int n)
    {
        if (Position + n > _data.Length)
            throw new JwwFormatException($"ファイルが途中で終わっています（位置 {Position}、必要 {n} バイト）");
    }

    public byte Byte() { Need(1); return _data[Position++]; }
    public ushort UInt16() { Need(2); var v = BitConverter.ToUInt16(_data, Position); Position += 2; return v; }
    public uint UInt32() { Need(4); var v = BitConverter.ToUInt32(_data, Position); Position += 4; return v; }
    public double Double() { Need(8); var v = BitConverter.ToDouble(_data, Position); Position += 8; return v; }
    public byte[] Bytes(int n) { Need(n); var b = new byte[n]; Buffer.BlockCopy(_data, Position, b, 0, n); Position += n; return b; }
    public ReadOnlySpan<byte> Slice(int start, int length) => _data.AsSpan(start, length);

    /// <summary>CString（長さ接頭辞つき。0xFF 0xFFFE で始まる場合は UTF-16）。</summary>
    public string String()
    {
        bool unicode = false;
        uint len = Byte();
        if (len == 0xFF)
        {
            len = UInt16();
            if (len == 0xFFFE)
            {
                unicode = true;
                len = Byte();
                if (len == 0xFF)
                {
                    len = UInt16();
                    if (len == 0xFFFF) len = UInt32();
                }
            }
            else if (len == 0xFFFF)
            {
                len = UInt32();
            }
        }
        if (len == 0) return "";
        if (unicode)
        {
            var w = Bytes(checked((int)len * 2));
            return Encoding.Unicode.GetString(w);
        }
        var b = Bytes(checked((int)len));
        return JwwEncoding.ShiftJis.GetString(b);
    }
}

/// <summary>MFC の CArchive と同じ形式でプリミティブを書く。</summary>
internal sealed class JwwBinaryWriter
{
    private readonly MemoryStream _ms = new();
    private readonly BinaryWriter _w;

    public JwwBinaryWriter() => _w = new BinaryWriter(_ms);

    public void Byte(byte v) => _w.Write(v);
    public void UInt16(ushort v) => _w.Write(v);
    public void UInt32(uint v) => _w.Write(v);
    public void Double(double v) => _w.Write(v);
    public void Bytes(ReadOnlySpan<byte> b) => _w.Write(b);

    public void String(string? s)
    {
        var b = JwwEncoding.ShiftJis.GetBytes(s ?? "");
        if (b.Length < 0xFF) Byte((byte)b.Length);
        else if (b.Length < 0xFFFE) { Byte(0xFF); UInt16((ushort)b.Length); }
        else { Byte(0xFF); UInt16(0xFFFF); UInt32((uint)b.Length); }
        Bytes(b);
    }

    public byte[] ToArray() { _w.Flush(); return _ms.ToArray(); }
}

internal static class JwwEncoding
{
    public static readonly Encoding ShiftJis = Create();

    private static Encoding Create()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    }
}

public sealed class JwwFormatException : Exception
{
    public JwwFormatException(string message) : base(message) { }
}

/// <summary>CObList / CArchive::ReadObject 相当（クラスタグと通し番号の管理）。</summary>
internal sealed class JwwObjectReader
{
    private readonly JwwBinaryReader _r;
    private readonly int _version;
    // MFC の読み込みマップ：0 番は null、以降クラスとオブジェクトが出現順に並ぶ
    private readonly List<object?> _map = new() { null };

    public JwwObjectReader(JwwBinaryReader r, int version)
    {
        _r = r;
        _version = version;
    }

    public void ReadList<T>(List<T> target) where T : JwwEntity
    {
        uint count = _r.UInt16();
        if (count == 0xFFFF) count = _r.UInt32();
        for (uint i = 0; i < count; i++)
        {
            var e = ReadObject();
            if (e is T t) target.Add(t);
        }
    }

    private JwwEntity? ReadObject()
    {
        ushort tag = _r.UInt16();
        uint obTag;
        string className;
        if (tag == 0xFFFF)
        {
            _r.UInt16(); // schema
            int nameLen = _r.UInt16();
            className = Encoding.ASCII.GetString(_r.Bytes(nameLen));
            _map.Add(className);
        }
        else
        {
            obTag = tag == 0x7FFF ? _r.UInt32() : (uint)(((tag & 0x8000) << 16) | (tag & 0x7FFF));
            if ((obTag & 0x80000000) == 0)
            {
                if (obTag == 0) return null;
                if (obTag >= _map.Count) throw new JwwFormatException($"不正なオブジェクト参照 {obTag}");
                return _map[(int)obTag] as JwwEntity;
            }
            uint classIndex = obTag & 0x7FFFFFFF;
            if (classIndex >= _map.Count || _map[(int)classIndex] is not string name)
                throw new JwwFormatException($"不正なクラス参照 {classIndex}（位置 {_r.Position}）");
            className = name;
        }

        JwwEntity entity = className switch
        {
            "CDataSen" => new JwwLine(),
            "CDataEnko" => new JwwArc(),
            "CDataTen" => new JwwPoint(),
            "CDataMoji" => new JwwText(),
            "CDataSunpou" => new JwwDimension(),
            "CDataSolid" => new JwwSolid(),
            "CDataBlock" => new JwwBlockRef(),
            "CDataList" => new JwwBlockDef(),
            _ => throw new JwwFormatException($"未対応の図形クラス {className}")
        };
        _map.Add(entity); // 本体を読む前に登録する（入れ子のオブジェクトより番号が先）
        entity.Read(_r, _version, this);
        return entity;
    }
}

/// <summary>CObList / CArchive::WriteObject 相当。</summary>
internal sealed class JwwObjectWriter
{
    private const ushort Schema = 700;
    private readonly JwwBinaryWriter _w;
    private readonly Dictionary<string, uint> _classes = new();
    private uint _mapCount = 1;

    public JwwObjectWriter(JwwBinaryWriter w) => _w = w;

    public void WriteList<T>(IReadOnlyCollection<T> list) where T : JwwEntity
    {
        if (list.Count < 0xFFFF) _w.UInt16((ushort)list.Count);
        else { _w.UInt16(0xFFFF); _w.UInt32((uint)list.Count); }
        foreach (var e in list) WriteObject(e);
    }

    private void WriteObject(JwwEntity e)
    {
        if (_classes.TryGetValue(e.ClassName, out var index))
        {
            if (index < 0x7FFF) _w.UInt16((ushort)(0x8000 | index));
            else { _w.UInt16(0x7FFF); _w.UInt32(0x80000000 | index); }
        }
        else
        {
            _w.UInt16(0xFFFF);
            _w.UInt16(Schema);
            var name = Encoding.ASCII.GetBytes(e.ClassName);
            _w.UInt16((ushort)name.Length);
            _w.Bytes(name);
            _classes[e.ClassName] = _mapCount++;
        }
        _mapCount++; // オブジェクト自身の番号
        e.Write(_w, this);
    }
}
