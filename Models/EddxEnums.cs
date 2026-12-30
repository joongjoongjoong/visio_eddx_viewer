using System;

namespace EddxViewer.Models
{
    public enum WatermarkKind
    {
        None = 0,
        Text = 1,
        Picture = 2
    }

    public enum FillKind
    {
        None = 0,
        Solid = 1,
        Gradient = 2,
        Hatch = 3,
        Texture = 4,
        Picture = 5
    }

    public enum GradientKind
    {
        Linear = 0,
        Radial = 1,
        Rectangular = 2,
        Path = 3
    }

    public enum LineCapKind
    {
        Flat = 0,
        Round = 1,
        Square = 2
    }

    public enum TextVAlignKind
    {
        Top = 0,
        Center = 1,
        Bottom = 2
    }

    public enum ChartMainKind
    {
        Unknown = 0,
        Column = 1,
        Bar = 2,
        Line = 3,
        Area = 4,
        Pie = 5,
        Doughnut = 6,
        Radar = 7,
        Scatter = 8,
        Funnel = 9,
        Gauge = 10
    }

#pragma warning disable CA1711 // Identifiers should not have incorrect suffix
    [Flags]
    public enum CharStyleFlags
    {
        None = 0,
        Bold = 1,
        Italic = 2,
        Underline = 4,
        Strikethrough = 8
    }
#pragma warning restore CA1711

    public enum CharPosKind
    {
        Normal = 0,
        Superscript = 1,
        Subscript = 2
    }

    public enum ParaAlignKind
    {
        Left = 1,
        Center = 2,
        Right = 4,
        Justify = 8
    }

#pragma warning disable CA1711 // Identifiers should not have incorrect suffix
    [Flags]
    public enum TableBorderFlags
    {
        None = 0,
        Left = 1,
        Top = 2,
        Right = 4,
        Bottom = 8,
        All = 15
    }

    [Flags]
    public enum TextExtendModeFlags
    {
        None = 0,
        AutoWidth = 1,
        AutoHeight = 2,
        AutoBoth = 3,
        AutoDimHorizontal = 64,
        AutoDimVertical = 128,
        Vertical = 1024
    }
#pragma warning restore CA1711

    public enum ShapeObjectKind
    {
        Default = 0,
        Dimension = 38,
        Table = 70
    }

    public enum GroupSelectModeKind
    {
        Normal = 0,
        GroupFirst = 1,
        SubShapeOnly = 2
    }

#pragma warning disable CA1720 // Identifier contains type name (Single/Double stroke compound names)
    public enum LineCompoundKind
    {
        Single = 0,
        Double = 1,
        ThickThin = 2,
        ThinThick = 3,
        Triple = 4
    }
#pragma warning restore CA1720

    public enum GanttLinkKind
    {
        FinishToStart = 0,
        StartToStart = 1,
        FinishToFinish = 2,
        StartToFinish = 3
    }

    public enum GanttColumnKind
    {
        Unknown = 0,
        Id = 1,
        Name = 2,
        Start = 3,
        Finish = 4,
        Duration = 5,
        Percent = 6,
        Predecessors = 7
    }

    public enum ListBulletKind
    {
        None = 0,
        Disc = 1,
        Circle = 2,
        Square = 3,
        Number = 4
    }
}
