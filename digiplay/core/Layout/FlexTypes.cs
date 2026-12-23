using System;

namespace Digiplay;

// Yoga/CSS Flexbox birim ve deger tipleri — 0 heap alloc (tamami inline struct).
public enum FlexUnit : byte
{
    Undefined = 0,
    Point = 1,
    Percent = 2,
    Auto = 3,
}

public enum FlexDirection : byte
{
    Column = 0,
    ColumnReverse = 1,
    Row = 2,
    RowReverse = 3,
}

public enum FlexWrap : byte
{
    NoWrap = 0,
    Wrap = 1,
    WrapReverse = 2,
}

public enum FlexJustify : byte
{
    FlexStart = 0,
    Center = 1,
    FlexEnd = 2,
    SpaceBetween = 3,
    SpaceAround = 4,
    SpaceEvenly = 5,
}

public enum FlexAlign : byte
{
    Auto = 0,
    FlexStart = 1,
    Center = 2,
    FlexEnd = 3,
    Stretch = 4,
    Baseline = 5,
    SpaceBetween = 6,
    SpaceAround = 7,
}

public enum FlexPosition : byte
{
    Relative = 0,
    Absolute = 1,
}

public enum FlexBoxSizing : byte
{
    ContentBox = 0,
    BorderBox = 1,
}

public enum FlexTextDirection : byte
{
    Inherit = 0,
    LTR = 1,
    RTL = 2,
}

internal enum FlexEdge : byte
{
    Left = 0,
    Top = 1,
    Right = 2,
    Bottom = 3,
}

internal enum FlexDim : byte
{
    Width = 0,
    Height = 1,
}

internal enum FlexMeasureMode : sbyte
{
    Invalid = -1,
    Undefined = 0,
    Exactly = 1,
    AtMost = 2,
}

// 8-byte CSS uzunluk degeri (px / % / auto / undefined).
public readonly struct FlexValue : IEquatable<FlexValue>
{
    public readonly float Value;
    public readonly FlexUnit Unit;

    public FlexValue(float value, FlexUnit unit)
    {
        Value = value;
        Unit = unit;
    }

    public static readonly FlexValue Undefined = new(float.NaN, FlexUnit.Undefined);
    public static readonly FlexValue Auto = new(float.NaN, FlexUnit.Auto);
    public static readonly FlexValue Zero = new(0f, FlexUnit.Point);

    public static FlexValue Px(float v) => new(v, FlexUnit.Point);
    public static FlexValue Percent(float v) => new(v, FlexUnit.Percent);

    public bool IsUndefined => Unit == FlexUnit.Undefined;
    public bool IsAuto => Unit == FlexUnit.Auto;
    public bool IsDefined => Unit == FlexUnit.Point || Unit == FlexUnit.Percent;

    public bool Equals(FlexValue other)
    {
        if (Unit != other.Unit) return false;
        if (Unit == FlexUnit.Undefined || Unit == FlexUnit.Auto) return true;
        return MathF.Abs(Value - other.Value) < 0.0001f;
    }

    public override bool Equals(object obj) => obj is FlexValue v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Value, Unit);
    public static bool operator ==(FlexValue a, FlexValue b) => a.Equals(b);
    public static bool operator !=(FlexValue a, FlexValue b) => !a.Equals(b);
}

// 4 kenar degeri (dizi yok, 32-byte inline struct).
public struct FlexEdges
{
    public FlexValue Left;
    public FlexValue Top;
    public FlexValue Right;
    public FlexValue Bottom;

    internal FlexValue Get(FlexEdge edge) => edge switch
    {
        FlexEdge.Left => Left,
        FlexEdge.Top => Top,
        FlexEdge.Right => Right,
        _ => Bottom,
    };

    internal void Set(FlexEdge edge, FlexValue v)
    {
        switch (edge)
        {
            case FlexEdge.Left: Left = v; break;
            case FlexEdge.Top: Top = v; break;
            case FlexEdge.Right: Right = v; break;
            default: Bottom = v; break;
        }
    }

    public void SetAll(FlexValue v) => Left = Top = Right = Bottom = v;
}

// LayoutBox'a gomulu CSS Flexbox stil struct'i (0 heap alloc, saf W3C CSS Flexbox varsayilanlari).
public struct FlexStyle
{
    public FlexDirection Direction;
    public FlexWrap Wrap;
    public FlexJustify JustifyContent;
    public FlexAlign AlignItems;
    public FlexAlign AlignContent;
    public FlexAlign AlignSelf;
    public FlexPosition PositionType;
    public FlexBoxSizing BoxSizing;
    public FlexTextDirection TextDirection;

    public float Grow;
    public float Shrink;
    public FlexValue Basis;

    public FlexValue Width;
    public FlexValue Height;
    public FlexValue MinWidth;
    public FlexValue MinHeight;
    public FlexValue MaxWidth;
    public FlexValue MaxHeight;

    public FlexEdges Margin;
    public FlexEdges Padding;
    public FlexEdges Position; // inset: left, top, right, bottom

    public float RowGap;
    public float ColumnGap;
    public float AspectRatio;
    public int Order;
    public FlexValue TranslateX;
    public FlexValue TranslateY;

    // Saf W3C CSS Flexbox varsayilanlari.
    public static FlexStyle Default => new()
    {
        Direction = FlexDirection.Row,
        Wrap = FlexWrap.NoWrap,
        JustifyContent = FlexJustify.FlexStart,
        AlignItems = FlexAlign.Stretch,
        AlignContent = FlexAlign.Stretch,
        AlignSelf = FlexAlign.Auto,
        PositionType = FlexPosition.Relative,
        BoxSizing = FlexBoxSizing.ContentBox,
        TextDirection = FlexTextDirection.Inherit,
        Grow = 0f,
        Shrink = 1f,
        Basis = FlexValue.Auto,
        Width = FlexValue.Auto,
        Height = FlexValue.Auto,
        MinWidth = FlexValue.Undefined,
        MinHeight = FlexValue.Undefined,
        MaxWidth = FlexValue.Undefined,
        MaxHeight = FlexValue.Undefined,
        RowGap = 0f,
        ColumnGap = 0f,
        AspectRatio = float.NaN,
        Order = 0,
    };

    internal FlexValue GetDim(FlexDim d) => d == FlexDim.Width ? Width : Height;
    internal FlexValue GetMinDim(FlexDim d) => d == FlexDim.Width ? MinWidth : MinHeight;
    internal FlexValue GetMaxDim(FlexDim d) => d == FlexDim.Width ? MaxWidth : MaxHeight;
}

internal struct FlexCachedMeasurement
{
    public float AvailableWidth;
    public float AvailableHeight;
    public FlexMeasureMode WidthMeasureMode;
    public FlexMeasureMode HeightMeasureMode;
    public float ComputedWidth;
    public float ComputedHeight;

    public static FlexCachedMeasurement Empty => new()
    {
        AvailableWidth = 0f,
        AvailableHeight = 0f,
        WidthMeasureMode = FlexMeasureMode.Invalid,
        HeightMeasureMode = FlexMeasureMode.Invalid,
        ComputedWidth = -1f,
        ComputedHeight = -1f,
    };
}

// LayoutBox'a gomulu Yoga cozum durumu (dizi yok, class yok — 0 heap alloc).
internal struct FlexLayoutState
{
    public float PosLeft, PosTop, PosRight, PosBottom;
    public float DimWidth, DimHeight;
    public float MeasuredWidth, MeasuredHeight;

    public float ComputedFlexBasis;
    public int ComputedFlexBasisGeneration;
    public int GenerationCount;
    public FlexTextDirection Direction;
    public FlexTextDirection LastParentDirection;
    public bool HadOverflow;
    public int LineIndex;

    public FlexValue ResolvedWidth;
    public FlexValue ResolvedHeight;

    // Intrusive bagli liste: satir icindeki relative/absolute cocuklari 0 alloc ile gezer.
    public LayoutBox NextChild;

    // 1 layout cache + 4 inline olcum cache slotu (heap dizisi yok).
    public FlexCachedMeasurement CachedLayout;
    public FlexCachedMeasurement Cache0, Cache1, Cache2, Cache3;
    public byte NextCacheIndex;

    public static FlexLayoutState CreateDefault() => new()
    {
        DimWidth = float.NaN,
        DimHeight = float.NaN,
        MeasuredWidth = float.NaN,
        MeasuredHeight = float.NaN,
        ComputedFlexBasis = float.NaN,
        LastParentDirection = (FlexTextDirection)255,
        CachedLayout = FlexCachedMeasurement.Empty,
        Cache0 = FlexCachedMeasurement.Empty,
        Cache1 = FlexCachedMeasurement.Empty,
        Cache2 = FlexCachedMeasurement.Empty,
        Cache3 = FlexCachedMeasurement.Empty,
    };

    public float GetPos(FlexEdge e) => e switch
    {
        FlexEdge.Left => PosLeft,
        FlexEdge.Top => PosTop,
        FlexEdge.Right => PosRight,
        _ => PosBottom,
    };

    public void SetPos(FlexEdge e, float v)
    {
        switch (e)
        {
            case FlexEdge.Left: PosLeft = v; break;
            case FlexEdge.Top: PosTop = v; break;
            case FlexEdge.Right: PosRight = v; break;
            default: PosBottom = v; break;
        }
    }

    public void AddPos(FlexEdge e, float delta)
    {
        switch (e)
        {
            case FlexEdge.Left: PosLeft += delta; break;
            case FlexEdge.Top: PosTop += delta; break;
            case FlexEdge.Right: PosRight += delta; break;
            default: PosBottom += delta; break;
        }
    }

    public float GetDim(FlexDim d) => d == FlexDim.Width ? DimWidth : DimHeight;
    public void SetDim(FlexDim d, float v) { if (d == FlexDim.Width) DimWidth = v; else DimHeight = v; }

    public float GetMeasured(FlexDim d) => d == FlexDim.Width ? MeasuredWidth : MeasuredHeight;
    public void SetMeasured(FlexDim d, float v) { if (d == FlexDim.Width) MeasuredWidth = v; else MeasuredHeight = v; }

    public FlexValue GetResolved(FlexDim d) => d == FlexDim.Width ? ResolvedWidth : ResolvedHeight;
    public void SetResolved(FlexDim d, FlexValue v) { if (d == FlexDim.Width) ResolvedWidth = v; else ResolvedHeight = v; }

    public FlexCachedMeasurement GetCacheSlot(int i) => i switch
    {
        0 => Cache0,
        1 => Cache1,
        2 => Cache2,
        _ => Cache3,
    };

    public void SetCacheSlot(int i, in FlexCachedMeasurement v)
    {
        switch (i)
        {
            case 0: Cache0 = v; break;
            case 1: Cache1 = v; break;
            case 2: Cache2 = v; break;
            default: Cache3 = v; break;
        }
    }
}
