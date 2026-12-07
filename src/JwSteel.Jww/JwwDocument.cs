using System.Text;

namespace JwSteel.Jww;

/// <summary>
/// jww ファイルのヘッダー。設定項目が非常に多いので、必要な値（縮尺・レイヤ名など）だけを取り出し、
/// 残りは読み込んだバイト列のまま保持して書き出しに使う（テンプレートのヘッダーをそのまま引き継ぐ）。
/// </summary>
public sealed class JwwHeader
{
    public int Version { get; internal set; } = 700;
    public string Memo { get; internal set; } = "";
    /// <summary>図面サイズ（0～4：A0～A4 ほか）</summary>
    public uint PaperSize { get; internal set; }
    /// <summary>レイヤグループごとの縮尺の分母（16 個）</summary>
    public double[] Scales { get; } = Enumerable.Repeat(1.0, 16).ToArray();
    public string[,] LayerNames { get; } = new string[16, 16];
    public string[] LayerGroupNames { get; } = new string[16];

    /// <summary>"JwwData." の直後からヘッダー末尾までの生バイト</summary>
    internal byte[] Raw { get; set; } = Array.Empty<byte>();
    internal int[] ScaleOffsets { get; } = new int[16];

    /// <summary>ヘッダーを読み、読み終えた位置まで進める。</summary>
    internal static JwwHeader Read(JwwBinaryReader r)
    {
        int start = r.Position;
        var h = new JwwHeader();
        int v = (int)r.UInt32();
        h.Version = v;
        h.Memo = r.String();
        h.PaperSize = r.UInt32();
        r.UInt32(); // 書込レイヤグループ
        for (int g = 0; g < 16; g++)
        {
            r.UInt32(); r.UInt32();
            h.ScaleOffsets[g] = r.Position - start;
            h.Scales[g] = r.Double();
            r.UInt32();
            for (int l = 0; l < 16; l++) { r.UInt32(); r.UInt32(); }
        }
        Skip32(r, 14);                 // ダミー
        Skip32(r, 5);                  // 寸法関係の設定
        Skip32(r, 1);                  // ダミー
        Skip32(r, 1);                  // 線描画の最大幅
        Skip64(r, 3);                  // プリンタ出力範囲の原点・倍率
        Skip32(r, 2);                  // プリンタ設定・目盛モード
        Skip64(r, 5);                  // 目盛
        for (int g = 0; g < 16; g++)
            for (int l = 0; l < 16; l++)
                h.LayerNames[g, l] = r.String();
        for (int g = 0; g < 16; g++) h.LayerGroupNames[g] = r.String();
        Skip64(r, 2); Skip32(r, 1); Skip64(r, 1); // 日影
        if (v >= 300) Skip64(r, 2);    // 天空図
        Skip32(r, 1);                  // 2.5D の計算単位
        Skip64(r, 3);                  // 保存時の画面倍率・原点
        Skip64(r, 3);                  // 範囲記憶
        if (v >= 300)
        {
            for (int n = 0; n < 8; n++) { Skip64(r, 3); Skip32(r, 1); }
            Skip64(r, 3); Skip32(r, 1); Skip64(r, 2);
            Skip64(r, 1); Skip32(r, 1); // 文字の背景
        }
        else
        {
            for (int n = 0; n < 4; n++) Skip64(r, 3);
        }
        Skip64(r, 10);                 // 複線間隔
        Skip64(r, 1);                  // 両側複線の留線出
        for (int n = 0; n < 10; n++) Skip32(r, 2);                 // 画面表示色・線幅
        for (int n = 0; n < 10; n++) { Skip32(r, 2); Skip64(r, 1); } // プリンタ出力色・線幅・点半径
        for (int n = 0; n < 8; n++) Skip32(r, 4);                  // 線種 2～9
        for (int n = 0; n < 5; n++) Skip32(r, 5);                  // ランダム線
        for (int n = 0; n < 4; n++) Skip32(r, 4);                  // 倍長線種
        Skip32(r, 11);                 // 描画・印刷の各種フラグ
        Skip32(r, 1);                  // 作図時間
        Skip32(r, 1);                  // 2.5D 視点フラグ
        Skip32(r, 3);                  // 視点水平角
        Skip64(r, 5);                  // 視点高さ・離れ・垂直角
        Skip64(r, 4);                  // 線長・矩形寸法・円半径の最終値
        Skip32(r, 2);                  // ソリッド任意色
        if (v >= 420)
        {
            for (int n = 0; n <= 256; n++) Skip32(r, 2);
            for (int n = 0; n <= 256; n++) { r.String(); Skip32(r, 2); Skip64(r, 1); }
            for (int n = 0; n <= 32; n++) Skip32(r, 4);
            for (int n = 0; n <= 32; n++) { r.String(); Skip32(r, 1); Skip64(r, 10); }
        }
        for (int i = 0; i < 10; i++) { Skip64(r, 3); Skip32(r, 1); } // 文字種 1～10
        Skip64(r, 3); Skip32(r, 2);    // 書込み文字
        Skip64(r, 2);                  // 文字位置整理
        Skip32(r, 1);                  // 文字基準点ずれ使用フラグ
        Skip64(r, 6);                  // 文字基準点のずれ
        h.Raw = r.Slice(start, r.Position - start).ToArray();
        return h;
    }

    private static void Skip32(JwwBinaryReader r, int n) { for (int i = 0; i < n; i++) r.UInt32(); }
    private static void Skip64(JwwBinaryReader r, int n) { for (int i = 0; i < n; i++) r.Double(); }

    /// <summary>書き出し用のバイト列（縮尺は現在の Scales を反映、バージョンは 700 固定）。</summary>
    internal byte[] ToBytes()
    {
        if (Raw.Length == 0) throw new InvalidOperationException("ヘッダーが初期化されていません。テンプレートの jww を読み込んでください。");
        if (Version < 420) throw new JwwFormatException("テンプレートの jww は Ver.4.20 以降の形式で保存してください。");
        var b = (byte[])Raw.Clone();
        BitConverter.TryWriteBytes(b.AsSpan(0, 4), 700u);
        for (int g = 0; g < 16; g++)
            BitConverter.TryWriteBytes(b.AsSpan(ScaleOffsets[g], 8), Scales[g]);
        return b;
    }

    public JwwHeader Clone()
    {
        var h = new JwwHeader { Version = Version, Memo = Memo, PaperSize = PaperSize, Raw = (byte[])Raw.Clone() };
        Array.Copy(Scales, h.Scales, 16);
        Array.Copy(ScaleOffsets, h.ScaleOffsets, 16);
        Array.Copy(LayerNames, h.LayerNames, LayerNames.Length);
        Array.Copy(LayerGroupNames, h.LayerGroupNames, 16);
        return h;
    }
}

/// <summary>jww 図面（ヘッダー・図形・ブロック定義・同梱画像）。</summary>
public sealed class JwwDocument
{
    private static readonly byte[] Signature = Encoding.ASCII.GetBytes("JwwData.");

    public JwwHeader Header { get; private set; } = new();
    public List<JwwEntity> Entities { get; } = new();
    public List<JwwBlockDef> BlockDefs { get; } = new();
    public List<JwwImage> Images { get; } = new();

    /// <summary>第 1 レイヤグループの縮尺の分母</summary>
    public double Scale => Header.Scales[0];

    public static JwwDocument Load(string path) => Load(File.ReadAllBytes(path));

    public static JwwDocument Load(byte[] data)
    {
        if (data.Length < 8 || !data.AsSpan(0, 8).SequenceEqual(Signature))
            throw new JwwFormatException("jww ファイルではありません（先頭が JwwData. ではない）");
        var r = new JwwBinaryReader(data, 8);
        var doc = new JwwDocument { Header = JwwHeader.Read(r) };
        int version = doc.Header.Version;
        var objects = new JwwObjectReader(r, version);
        objects.ReadList(doc.Entities);
        objects.ReadList(doc.BlockDefs);
        if (version >= 700 && r.Remaining >= 4)
        {
            uint count = r.UInt32();
            for (uint i = 0; i < count && !r.AtEnd; i++)
            {
                string name = r.String();
                int size = (int)r.UInt32();
                doc.Images.Add(new JwwImage(name, r.Bytes(size)));
            }
        }
        return doc;
    }

    /// <summary>テンプレートの jww からヘッダーだけを引き継いだ空の図面を作る。</summary>
    public static JwwDocument FromTemplate(string templatePath)
    {
        var data = File.ReadAllBytes(templatePath);
        if (data.Length < 8 || !data.AsSpan(0, 8).SequenceEqual(Signature))
            throw new JwwFormatException("テンプレートが jww ファイルではありません");
        var r = new JwwBinaryReader(data, 8);
        return new JwwDocument { Header = JwwHeader.Read(r) };
    }

    public void Save(string path) => File.WriteAllBytes(path, ToBytes());

    public byte[] ToBytes()
    {
        var w = new JwwBinaryWriter();
        w.Bytes(Signature);
        w.Bytes(Header.ToBytes());
        var objects = new JwwObjectWriter(w);
        objects.WriteList(Entities);
        objects.WriteList(BlockDefs);
        w.UInt32((uint)Images.Count);
        foreach (var img in Images)
        {
            w.String(img.Name);
            w.UInt32((uint)img.Data.Length);
            w.Bytes(img.Data);
        }
        return w.ToArray();
    }
}
