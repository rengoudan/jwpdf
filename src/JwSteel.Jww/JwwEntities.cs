namespace JwSteel.Jww;

/// <summary>JW_CAD の図形に共通する属性（線色・線種・レイヤなど）。</summary>
public abstract class JwwEntity
{
    /// <summary>曲線属性番号</summary>
    public uint Group { get; set; }
    /// <summary>線種番号</summary>
    public byte PenStyle { get; set; } = 1;
    /// <summary>線色番号</summary>
    public ushort PenColor { get; set; } = 1;
    /// <summary>線幅</summary>
    public ushort PenWidth { get; set; }
    public ushort Layer { get; set; }
    public ushort LayerGroup { get; set; }
    public ushort Flag { get; set; }

    /// <summary>MFC のシリアライズ上のクラス名</summary>
    internal abstract string ClassName { get; }

    internal void ReadBase(JwwBinaryReader r, int version)
    {
        Group = r.UInt32();
        PenStyle = r.Byte();
        PenColor = r.UInt16();
        PenWidth = version >= 351 ? r.UInt16() : (ushort)0;
        Layer = r.UInt16();
        LayerGroup = r.UInt16();
        Flag = r.UInt16();
    }

    internal void WriteBase(JwwBinaryWriter w)
    {
        w.UInt32(Group);
        w.Byte(PenStyle);
        w.UInt16(PenColor);
        w.UInt16(PenWidth);
        w.UInt16(Layer);
        w.UInt16(LayerGroup);
        w.UInt16(Flag);
    }

    internal abstract void ReadBody(JwwBinaryReader r, int version, JwwObjectReader objects);
    internal abstract void WriteBody(JwwBinaryWriter w, JwwObjectWriter objects);

    internal void Read(JwwBinaryReader r, int version, JwwObjectReader objects)
    {
        ReadBase(r, version);
        ReadBody(r, version, objects);
    }

    internal void Write(JwwBinaryWriter w, JwwObjectWriter objects)
    {
        WriteBase(w);
        WriteBody(w, objects);
    }
}

/// <summary>線</summary>
public sealed class JwwLine : JwwEntity
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }

    public JwwLine() { }
    public JwwLine(double x1, double y1, double x2, double y2) { X1 = x1; Y1 = y1; X2 = x2; Y2 = y2; }

    internal override string ClassName => "CDataSen";
    internal override void ReadBody(JwwBinaryReader r, int version, JwwObjectReader objects)
    {
        X1 = r.Double(); Y1 = r.Double(); X2 = r.Double(); Y2 = r.Double();
    }
    internal override void WriteBody(JwwBinaryWriter w, JwwObjectWriter objects)
    {
        w.Double(X1); w.Double(Y1); w.Double(X2); w.Double(Y2);
    }
}

/// <summary>円・円弧・楕円</summary>
public sealed class JwwArc : JwwEntity
{
    public double CenterX { get; set; }
    public double CenterY { get; set; }
    public double Radius { get; set; }
    public double StartAngle { get; set; }
    public double SweepAngle { get; set; } = Math.PI * 2;
    public double TiltAngle { get; set; }
    /// <summary>扁平率（1 = 真円）</summary>
    public double Flatness { get; set; } = 1;
    public bool IsFullCircle { get; set; } = true;

    internal override string ClassName => "CDataEnko";
    internal override void ReadBody(JwwBinaryReader r, int version, JwwObjectReader objects)
    {
        CenterX = r.Double(); CenterY = r.Double(); Radius = r.Double();
        StartAngle = r.Double(); SweepAngle = r.Double(); TiltAngle = r.Double();
        Flatness = r.Double();
        IsFullCircle = r.UInt32() != 0;
    }
    internal override void WriteBody(JwwBinaryWriter w, JwwObjectWriter objects)
    {
        w.Double(CenterX); w.Double(CenterY); w.Double(Radius);
        w.Double(StartAngle); w.Double(SweepAngle); w.Double(TiltAngle);
        w.Double(Flatness);
        w.UInt32(IsFullCircle ? 1u : 0u);
    }
}

/// <summary>点</summary>
public sealed class JwwPoint : JwwEntity
{
    public double X { get; set; }
    public double Y { get; set; }
    public bool IsTemporary { get; set; }
    public uint Code { get; set; }
    public double Rotation { get; set; }
    public double Magnification { get; set; } = 1;

    internal override string ClassName => "CDataTen";
    internal override void ReadBody(JwwBinaryReader r, int version, JwwObjectReader objects)
    {
        X = r.Double(); Y = r.Double();
        IsTemporary = r.UInt32() != 0;
        if (PenStyle == 100)
        {
            Code = r.UInt32(); Rotation = r.Double(); Magnification = r.Double();
        }
    }
    internal override void WriteBody(JwwBinaryWriter w, JwwObjectWriter objects)
    {
        w.Double(X); w.Double(Y);
        w.UInt32(IsTemporary ? 1u : 0u);
        if (PenStyle == 100)
        {
            w.UInt32(Code); w.Double(Rotation); w.Double(Magnification);
        }
    }
}

/// <summary>文字</summary>
public sealed class JwwText : JwwEntity
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public uint Kind { get; set; }
    public double SizeX { get; set; } = 4;
    public double SizeY { get; set; } = 4;
    public double Spacing { get; set; }
    /// <summary>角度（度）</summary>
    public double AngleDeg { get; set; }
    public string FontName { get; set; } = "";
    public string Text { get; set; } = "";

    internal override string ClassName => "CDataMoji";
    internal override void ReadBody(JwwBinaryReader r, int version, JwwObjectReader objects)
    {
        X1 = r.Double(); Y1 = r.Double(); X2 = r.Double(); Y2 = r.Double();
        Kind = r.UInt32();
        SizeX = r.Double(); SizeY = r.Double();
        Spacing = r.Double(); AngleDeg = r.Double();
        FontName = r.String(); Text = r.String();
    }
    internal override void WriteBody(JwwBinaryWriter w, JwwObjectWriter objects)
    {
        w.Double(X1); w.Double(Y1); w.Double(X2); w.Double(Y2);
        w.UInt32(Kind);
        w.Double(SizeX); w.Double(SizeY);
        w.Double(Spacing); w.Double(AngleDeg);
        w.String(FontName); w.String(Text);
    }
}

/// <summary>寸法</summary>
public sealed class JwwDimension : JwwEntity
{
    public JwwLine Line { get; set; } = new();
    public JwwText Text { get; set; } = new();
    public ushort SxfMode { get; set; }
    public JwwLine Extension1 { get; set; } = new();
    public JwwLine Extension2 { get; set; } = new();
    public JwwPoint Point1 { get; set; } = new();
    public JwwPoint Point2 { get; set; } = new();
    public JwwPoint ExtensionPoint1 { get; set; } = new();
    public JwwPoint ExtensionPoint2 { get; set; } = new();

    internal override string ClassName => "CDataSunpou";
    internal override void ReadBody(JwwBinaryReader r, int version, JwwObjectReader objects)
    {
        Line.Read(r, version, objects);
        Text.Read(r, version, objects);
        if (version >= 420)
        {
            SxfMode = r.UInt16();
            Extension1.Read(r, version, objects);
            Extension2.Read(r, version, objects);
            Point1.Read(r, version, objects);
            Point2.Read(r, version, objects);
            ExtensionPoint1.Read(r, version, objects);
            ExtensionPoint2.Read(r, version, objects);
        }
    }
    internal override void WriteBody(JwwBinaryWriter w, JwwObjectWriter objects)
    {
        Line.Write(w, objects);
        Text.Write(w, objects);
        w.UInt16(SxfMode);
        Extension1.Write(w, objects);
        Extension2.Write(w, objects);
        Point1.Write(w, objects);
        Point2.Write(w, objects);
        ExtensionPoint1.Write(w, objects);
        ExtensionPoint2.Write(w, objects);
    }
}

/// <summary>ソリッド（塗りつぶしの三角形・四角形）</summary>
public sealed class JwwSolid : JwwEntity
{
    public double StartX { get; set; }
    public double StartY { get; set; }
    public double EndX { get; set; }
    public double EndY { get; set; }
    public double P2X { get; set; }
    public double P2Y { get; set; }
    public double P3X { get; set; }
    public double P3Y { get; set; }
    /// <summary>任意色（線色番号 10 のときのみ保存される RGB）</summary>
    public uint Rgb { get; set; }

    internal override string ClassName => "CDataSolid";
    internal override void ReadBody(JwwBinaryReader r, int version, JwwObjectReader objects)
    {
        StartX = r.Double(); StartY = r.Double();
        EndX = r.Double(); EndY = r.Double();
        P2X = r.Double(); P2Y = r.Double();
        P3X = r.Double(); P3Y = r.Double();
        if (PenColor == 10) Rgb = r.UInt32();
    }
    internal override void WriteBody(JwwBinaryWriter w, JwwObjectWriter objects)
    {
        w.Double(StartX); w.Double(StartY);
        w.Double(EndX); w.Double(EndY);
        w.Double(P2X); w.Double(P2Y);
        w.Double(P3X); w.Double(P3Y);
        if (PenColor == 10) w.UInt32(Rgb);
    }
}

/// <summary>ブロック図形の参照（配置）</summary>
public sealed class JwwBlockRef : JwwEntity
{
    public double X { get; set; }
    public double Y { get; set; }
    public double ScaleX { get; set; } = 1;
    public double ScaleY { get; set; } = 1;
    public double Rotation { get; set; }
    /// <summary>参照するブロック定義の通し番号</summary>
    public uint Number { get; set; }

    internal override string ClassName => "CDataBlock";
    internal override void ReadBody(JwwBinaryReader r, int version, JwwObjectReader objects)
    {
        X = r.Double(); Y = r.Double();
        ScaleX = r.Double(); ScaleY = r.Double();
        Rotation = r.Double();
        Number = r.UInt32();
    }
    internal override void WriteBody(JwwBinaryWriter w, JwwObjectWriter objects)
    {
        w.Double(X); w.Double(Y);
        w.Double(ScaleX); w.Double(ScaleY);
        w.Double(Rotation);
        w.UInt32(Number);
    }
}

/// <summary>ブロック図形の定義</summary>
public sealed class JwwBlockDef : JwwEntity
{
    public uint Number { get; set; }
    public bool IsReferenced { get; set; }
    /// <summary>作成時刻（time_t、32bit）</summary>
    public uint Time { get; set; }
    public string Name { get; set; } = "";
    public List<JwwEntity> Entities { get; } = new();

    internal override string ClassName => "CDataList";
    internal override void ReadBody(JwwBinaryReader r, int version, JwwObjectReader objects)
    {
        Number = r.UInt32();
        IsReferenced = r.UInt32() != 0;
        Time = r.UInt32();
        Name = r.String();
        objects.ReadList(Entities);
    }
    internal override void WriteBody(JwwBinaryWriter w, JwwObjectWriter objects)
    {
        w.UInt32(Number);
        w.UInt32(IsReferenced ? 1u : 0u);
        w.UInt32(Time);
        w.String(Name);
        objects.WriteList(Entities);
    }
}

/// <summary>同梱画像（圧縮されたまま保持する）</summary>
public sealed record JwwImage(string Name, byte[] Data);
