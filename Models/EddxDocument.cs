using System;
using System.Collections.Generic;
using System.Text;

namespace EddxViewer.Models
{
    public sealed class EddxDocument
    {
        public string FilePath { get; set; }
        public string Version { get; set; }
        public int ActivePageIndex { get; set; }
        public EddxTheme Theme { get; set; }
        public EddxWatermark Watermark { get; set; }
        public Dictionary<string, EddxTheme> ThemesById { get; } = new Dictionary<string, EddxTheme>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, byte[]> DocumentMediaByPath { get; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public List<EddxPage> Pages { get; } = new List<EddxPage>();
    }

    public sealed class EddxTheme
    {
        public string Id { get; set; }
        public string BackgroundColor { get; set; }
        public Dictionary<int, string> ColorScheme { get; } = new Dictionary<int, string>();
        public List<EddxShapeFormat> ShapeFormats { get; } = new List<EddxShapeFormat>();
        public EddxLine ConnectorLine { get; set; }
        public string DefaultFontFamily { get; set; } = "Arial";
        public double DefaultFontSize { get; set; } = 10.0;
        public string DefaultTextColor { get; set; } = "#ff000000";
    }

    public sealed class EddxWatermark
    {
        private string _type = "None";
        private WatermarkKind _kind;

        public string Type
        {
            get => _type;
            set
            {
                _type = value;
                _kind = ParseWatermarkKind(value);
            }
        }

        public WatermarkKind Kind
        {
            get => _kind;
            set
            {
                _kind = value;
                _type = FormatWatermarkKind(value);
            }
        }

        public string Text { get; set; }
        public string FontFamily { get; set; } = "Arial";
        public double FontSize { get; set; } = 36.0;
        public string Color { get; set; } = "#26000000";
        public double Angle { get; set; } = -45.0;
        public double Transparency { get; set; } = 50.0;
        public bool Tile { get; set; }
        public string ImageResId { get; set; }

        internal static WatermarkKind ParseWatermarkKind(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return WatermarkKind.None;

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "1", StringComparison.Ordinal) ||
                string.Equals(trimmed, "Text", StringComparison.OrdinalIgnoreCase))
            {
                return WatermarkKind.Text;
            }

            if (string.Equals(trimmed, "2", StringComparison.Ordinal) ||
                string.Equals(trimmed, "Picture", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Image", StringComparison.OrdinalIgnoreCase))
            {
                return WatermarkKind.Picture;
            }

            return WatermarkKind.None;
        }

        internal static string FormatWatermarkKind(WatermarkKind kind)
        {
            switch (kind)
            {
                case WatermarkKind.Text:
                    return "Text";
                case WatermarkKind.Picture:
                    return "Picture";
                default:
                    return "None";
            }
        }
    }

    public sealed class EddxShapeFormat
    {
        public EddxFill Fill { get; set; }
        public EddxLine Line { get; set; }
        public EddxShadow Shadow { get; set; }
    }

    public sealed class EddxPage
    {
        public int Index { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        public double Width { get; set; } = 793.701;
        public double Height { get; set; } = 1122.52;
        public double GlobalScale { get; set; } = 1.0;
        public int HpDispMode { get; set; } = 1;
        public int JumpMode { get; set; }
        public int JumpStyle { get; set; }
        public double JumpSize { get; set; } = 6.0;
        public bool BgFromTheme { get; set; }
        public string PageThemeId { get; set; }
        public EddxTheme Theme { get; set; }
        public EddxFill BackgroundFill { get; set; }
        public EddxWatermark Watermark { get; set; }
        public Dictionary<int, EddxLayer> Layers { get; } = new Dictionary<int, EddxLayer>();
        public List<EddxShape> Shapes { get; } = new List<EddxShape>();
        public Dictionary<string, byte[]> MediaByRelId { get; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> RelIdToMediaKey { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, byte[]> DocumentMediaByPath { get; set; }
    }

    public sealed class EddxLayer
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public bool Invisible { get; set; }
        public bool IsBackground { get; set; }
    }

    public sealed class EddxTransform
    {
        public double Width { get; set; }
        public double Height { get; set; }
        public double Angle { get; set; }
        public double GPinX { get; set; }
        public double GPinY { get; set; }
        public bool HasLocalPin { get; set; }
        public double PinX { get; set; }
        public double PinY { get; set; }
        public double LocPinX { get; set; }
        public double LocPinY { get; set; }
        public bool FlipX { get; set; }
        public bool FlipY { get; set; }
    }

    public sealed class EddxShape
    {
        internal string VerticalSvg { get; set; }
        internal string VerticalHtml { get; set; }
        public string Id { get; set; }
        public string Type { get; set; }
        public string Name { get; set; }
        public int LayerId { get; set; }
        public List<int> LayerIds { get; } = new List<int>();
        public bool Hidden { get; set; }
        public bool HideText { get; set; }
        public int ObjectType { get; set; }

        public ShapeObjectKind ObjectKind
        {
            get => (ShapeObjectKind)ObjectType;
            set => ObjectType = (int)value;
        }

        public bool? ShowItemSize { get; set; }
        public int GroupSelectMode { get; set; }

        public GroupSelectModeKind SelectModeKind
        {
            get => (GroupSelectMode >= 0 && GroupSelectMode <= 2)
                ? (GroupSelectModeKind)GroupSelectMode
                : GroupSelectModeKind.Normal;
            set => GroupSelectMode = (int)value;
        }

        public int ShapeStyleId { get; set; }
        public bool WordWrap { get; set; } = true;
        public bool TextAdjustSize { get; set; }
        public double WrapWidth { get; set; }
        public bool IgnoreJump { get; set; }
        public EddxTransform Transform { get; set; } = new EddxTransform();
        public bool HasConPoints { get; set; }
        public double BeginX { get; set; }
        public double BeginY { get; set; }
        public double EndX { get; set; }
        public double EndY { get; set; }
        public EddxFill Fill { get; set; }
        public EddxLine Line { get; set; }
        public EddxShadow Shadow { get; set; }
        public List<EddxGeometry> Geometries { get; } = new List<EddxGeometry>();
        public List<EddxText> Texts { get; } = new List<EddxText>();
        public string ImageResId { get; set; }
        public double ImageTransparency { get; set; }
        public double ImageBrightness { get; set; }
        public double ImageContrast { get; set; }
        public string MarkName { get; set; }
        public string MarkGroupName { get; set; }
        public EddxGanttData Gantt { get; set; }
        public EddxChartData Chart { get; set; }
        public List<EddxTableCell> TableCells { get; } = new List<EddxTableCell>();
        public List<EddxShape> Children { get; } = new List<EddxShape>();
    }

    public sealed class EddxGanttData
    {
        public double DateStart { get; set; }
        public double DateEnd { get; set; }
        public int MajorUnit { get; set; } = -1;
        public int MinorUnit { get; set; } = -1;
        public double HeaderHeight { get; set; } = 40.0;
        public double RowHeight { get; set; } = 28.0;
        public double ChartLeftX { get; set; }
        public string HeaderBgColor { get; set; }
        public string LeftFillColor { get; set; }
        public string RightFillColor { get; set; }
        public string GridLineColor { get; set; }
        public string TaskBarColor { get; set; }
        public string MilestoneColor { get; set; }
        public string TextColor { get; set; }
        public string FontFamily { get; set; } = "Arial";
        public double FontSize { get; set; } = 9.0;
        public List<EddxGanttColumn> Columns { get; } = new List<EddxGanttColumn>();
        public List<EddxGanttTask> Tasks { get; } = new List<EddxGanttTask>();
        public List<EddxGanttLink> Links { get; } = new List<EddxGanttLink>();
    }

    public sealed class EddxGanttColumn
    {
        public string Name { get; set; }
        public string Title { get; set; }
        public double Width { get; set; }
        public bool Visible { get; set; } = true;
        public int Type { get; set; }

        public GanttColumnKind ColumnKind
        {
            get => (Type >= 0 && Type <= 7) ? (GanttColumnKind)Type : GanttColumnKind.Unknown;
            set => Type = (int)value;
        }
    }

    public sealed class EddxGanttTask
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int Level { get; set; }
        public double PosY { get; set; }
        public double Height { get; set; }
        public bool Hidden { get; set; }
        public bool Collapsed { get; set; }
        public bool SuperTask { get; set; }
        public double BarX { get; set; }
        public double BarY { get; set; }
        public double BarWidth { get; set; }
        public double BarHeight { get; set; }
        public double PercentX { get; set; }
        public double Percent { get; set; }
        public double Start { get; set; }
        public double Finish { get; set; }
        public double Duration { get; set; }
        public int Priority { get; set; }
        public bool Milestone { get; set; }
        public string BarFillColor { get; set; }
        public string RowFillColor { get; set; }
        public Dictionary<string, string> CellValues { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class EddxGanttLink
    {
        public int FromId { get; set; }
        public int ToId { get; set; }
        public int Type { get; set; }

        public GanttLinkKind LinkKind
        {
            get => (Type >= 0 && Type <= 3) ? (GanttLinkKind)Type : GanttLinkKind.FinishToStart;
            set => Type = (int)value;
        }
    }

    public sealed class EddxFill
    {
        private string _type = "None";
        private FillKind _kind;
        private string _gradientType;
        private GradientKind _gradKind;

        public string Type
        {
            get => _type;
            set
            {
                _type = value;
                _kind = ParseFillKind(value);
            }
        }

        public FillKind Kind
        {
            get => _kind;
            set
            {
                _kind = value;
                _type = FormatFillKind(value);
            }
        }

        public string Color { get; set; }

        public string GradientType
        {
            get => _gradientType;
            set
            {
                _gradientType = value;
                _gradKind = ParseGradientKind(value);
            }
        }

        public GradientKind GradKind
        {
            get => _gradKind;
            set
            {
                _gradKind = value;
                _gradientType = FormatGradientKind(value);
            }
        }

        public double Direction { get; set; }
        public double FocusX { get; set; } = 0.5;
        public double FocusY { get; set; } = 0.5;
        public List<EddxGradientStop> Stops { get; } = new List<EddxGradientStop>();
        public string ForeColor { get; set; }
        public string BackColor { get; set; }
        public int HatchStyle { get; set; }
        public string TextureResId { get; set; }
        public string TexturePath { get; set; }
        public int TextureId { get; set; }
        public double Transparency { get; set; }

        public EddxFill Clone()
        {
            var copy = new EddxFill
            {
                _type = _type,
                _kind = _kind,
                Color = Color,
                _gradientType = _gradientType,
                _gradKind = _gradKind,
                Direction = Direction,
                FocusX = FocusX,
                FocusY = FocusY,
                ForeColor = ForeColor,
                BackColor = BackColor,
                HatchStyle = HatchStyle,
                TextureResId = TextureResId,
                TexturePath = TexturePath,
                TextureId = TextureId,
                Transparency = Transparency
            };

            for (int i = 0; i < Stops.Count; i++)
            {
                var stop = Stops[i];
                if (stop != null)
                {
                    copy.Stops.Add(stop.Clone());
                }
            }

            return copy;
        }

        internal static FillKind ParseFillKind(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return FillKind.None;

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "Solid", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "1", StringComparison.Ordinal))
            {
                return FillKind.Solid;
            }

            if (string.Equals(trimmed, "Gradient", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "SingleGradient", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "MultiGradient", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "2", StringComparison.Ordinal))
            {
                return FillKind.Gradient;
            }

            if (string.Equals(trimmed, "Hatch", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Pattern", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "3", StringComparison.Ordinal))
            {
                return FillKind.Hatch;
            }

            if (string.Equals(trimmed, "Texture", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "4", StringComparison.Ordinal))
            {
                return FillKind.Texture;
            }

            if (string.Equals(trimmed, "Picture", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Image", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "5", StringComparison.Ordinal))
            {
                return FillKind.Picture;
            }

            return FillKind.None;
        }

        internal static string FormatFillKind(FillKind kind)
        {
            switch (kind)
            {
                case FillKind.Solid:
                    return "Solid";
                case FillKind.Gradient:
                    return "Gradient";
                case FillKind.Hatch:
                    return "Hatch";
                case FillKind.Texture:
                    return "Texture";
                case FillKind.Picture:
                    return "Picture";
                default:
                    return "None";
            }
        }

        internal static GradientKind ParseGradientKind(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return GradientKind.Linear;

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "Radial", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Circle", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "1", StringComparison.Ordinal))
            {
                return GradientKind.Radial;
            }

            if (string.Equals(trimmed, "Rectangle", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Rect", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Rectangular", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "2", StringComparison.Ordinal))
            {
                return GradientKind.Rectangular;
            }

            if (string.Equals(trimmed, "Path", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "3", StringComparison.Ordinal))
            {
                return GradientKind.Path;
            }

            return GradientKind.Linear;
        }

        internal static string FormatGradientKind(GradientKind kind)
        {
            switch (kind)
            {
                case GradientKind.Radial:
                    return "Radial";
                case GradientKind.Rectangular:
                    return "Rectangle";
                case GradientKind.Path:
                    return "Path";
                default:
                    return "Linear";
            }
        }
    }

    public sealed class EddxGradientStop
    {
        public double Offset { get; set; }
        public string Color { get; set; }

        public EddxGradientStop Clone()
        {
            return new EddxGradientStop
            {
                Offset = Offset,
                Color = Color
            };
        }
    }

    public sealed class EddxLine
    {
        private string _lineCap = "Flat";
        private LineCapKind _capKind;

        public double Weight { get; set; } = 1.0;

        public string LineCap
        {
            get => _lineCap;
            set
            {
                _lineCap = value;
                _capKind = ParseLineCapKind(value);
            }
        }

        public LineCapKind CapKind
        {
            get => _capKind;
            set
            {
                _capKind = value;
                _lineCap = FormatLineCapKind(value);
            }
        }

        public double Rounding { get; set; }
        public int PatternId { get; set; } = 1;
        public int CompoundType { get; set; }

        public LineCompoundKind CompoundKind
        {
            get => (CompoundType >= 0 && CompoundType <= 4) ? (LineCompoundKind)CompoundType : LineCompoundKind.Single;
            set => CompoundType = (int)value;
        }

        public int BeginArrowId { get; set; }
        public int BeginArrowSize { get; set; } = 4;
        public int EndArrowId { get; set; }
        public int EndArrowSize { get; set; } = 4;
        public EddxFill Fill { get; set; }

        public EddxLine Clone()
        {
            return new EddxLine
            {
                Weight = Weight,
                _lineCap = _lineCap,
                _capKind = _capKind,
                Rounding = Rounding,
                PatternId = PatternId,
                CompoundType = CompoundType,
                BeginArrowId = BeginArrowId,
                BeginArrowSize = BeginArrowSize,
                EndArrowId = EndArrowId,
                EndArrowSize = EndArrowSize,
                Fill = Fill?.Clone()
            };
        }

        internal static LineCapKind ParseLineCapKind(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return LineCapKind.Flat;

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "1", StringComparison.Ordinal) ||
                string.Equals(trimmed, "Round", StringComparison.OrdinalIgnoreCase))
            {
                return LineCapKind.Round;
            }

            if (string.Equals(trimmed, "2", StringComparison.Ordinal) ||
                string.Equals(trimmed, "Square", StringComparison.OrdinalIgnoreCase))
            {
                return LineCapKind.Square;
            }

            return LineCapKind.Flat;
        }

        internal static string FormatLineCapKind(LineCapKind kind)
        {
            switch (kind)
            {
                case LineCapKind.Round:
                    return "Round";
                case LineCapKind.Square:
                    return "Square";
                default:
                    return "Flat";
            }
        }
    }

    public sealed class EddxShadow
    {
        public int Mode { get; set; }
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
        public double Blur { get; set; }
        public double Scale { get; set; } = 100.0;
        public double Angle { get; set; }
        public string Color { get; set; }

        public EddxShadow Clone()
        {
            return new EddxShadow
            {
                Mode = Mode,
                OffsetX = OffsetX,
                OffsetY = OffsetY,
                Blur = Blur,
                Scale = Scale,
                Angle = Angle,
                Color = Color
            };
        }
    }

    public sealed class EddxGeometry
    {
        public bool NoFill { get; set; }
        public bool NoLine { get; set; }
        public bool Closed { get; set; }
        public bool NoShow { get; set; }
        public List<EddxPathCommand> Commands { get; } = new List<EddxPathCommand>();
    }

    public enum PathCommandKind
    {
        MoveTo,
        LineTo,
        CurveTo,
        EllipseArcTo2,
        EllipseArcTo,
        Ellipse,
        ArcTo,
        InfiniteLine
    }

    public sealed class EddxPathCommand
    {
        public PathCommandKind Kind { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double A { get; set; }
        public double B { get; set; }
        public double C { get; set; }
        public double D { get; set; }
        public double E { get; set; }
        public double F { get; set; }
    }

    public sealed class EddxText
    {
        private string _vAlign = "Center";
        private TextVAlignKind _vAlignKind = TextVAlignKind.Center;

        public int ExtendMode { get; set; }

        public TextExtendModeFlags ExtendFlags
        {
            get => (TextExtendModeFlags)ExtendMode;
            set => ExtendMode = (int)value;
        }

        public bool IsAutoItemSizeText { get; set; }
        public bool WordWrap { get; set; } = true;
        public bool TextAdjustSize { get; set; }
        public double WrapWidth { get; set; }
        public double TabStop { get; set; } = 35.0;
        public EddxTransform Transform { get; set; } = new EddxTransform();

        public string VAlign
        {
            get => _vAlign;
            set
            {
                _vAlign = value;
                _vAlignKind = ParseTextVAlignKind(value);
            }
        }

        public TextVAlignKind VAlignKind
        {
            get => _vAlignKind;
            set
            {
                _vAlignKind = value;
                _vAlign = FormatTextVAlignKind(value);
            }
        }

        public string DefaultColor { get; set; }
        public double MarginLeft { get; set; } = 2;
        public double MarginRight { get; set; } = 2;
        public double MarginTop { get; set; } = 2;
        public double MarginBottom { get; set; } = 2;
        public Dictionary<int, EddxCharStyle> CharStyles { get; } = new Dictionary<int, EddxCharStyle>();
        public Dictionary<int, EddxParaStyle> ParaStyles { get; } = new Dictionary<int, EddxParaStyle>();
        public Dictionary<int, EddxListStyle> ListStyles { get; } = new Dictionary<int, EddxListStyle>();
        public List<EddxTextParagraph> Paragraphs { get; } = new List<EddxTextParagraph>();

        internal static TextVAlignKind ParseTextVAlignKind(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return TextVAlignKind.Center;

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "Top", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "0", StringComparison.Ordinal))
            {
                return TextVAlignKind.Top;
            }

            if (string.Equals(trimmed, "Bottom", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "2", StringComparison.Ordinal))
            {
                return TextVAlignKind.Bottom;
            }

            return TextVAlignKind.Center;
        }

        internal static string FormatTextVAlignKind(TextVAlignKind kind)
        {
            switch (kind)
            {
                case TextVAlignKind.Top:
                    return "Top";
                case TextVAlignKind.Bottom:
                    return "Bottom";
                default:
                    return "Center";
            }
        }
    }

    public sealed class EddxListStyle
    {
        public int Index { get; set; }
        public int Bullet { get; set; } = 1;

        public ListBulletKind BulletKind
        {
            get => (Bullet >= 0 && Bullet <= 4) ? (ListBulletKind)Bullet : ListBulletKind.Disc;
            set => Bullet = (int)value;
        }

        public int Indent { get; set; } = 1;
    }

    public sealed class EddxCharStyle
    {
        public int Index { get; set; }
        public string Family { get; set; } = "Arial";
        public double Size { get; set; } = 10;
        public string Color { get; set; }
        public int Style { get; set; }

        public CharStyleFlags StyleFlags
        {
            get => (CharStyleFlags)Style;
            set => Style = (int)value;
        }

        public int Pos { get; set; }

        public CharPosKind PosKind
        {
            get => (Pos >= 0 && Pos <= 2) ? (CharPosKind)Pos : CharPosKind.Normal;
            set => Pos = (int)value;
        }

        public string BkColor { get; set; }
    }

    public sealed class EddxParaStyle
    {
        // EdrawMax XML uses Qt::AlignmentFlag horizontal bits: 1=Left, 2=Right, 4=HCenter, 8=Justify.
        private int _align = 4;
        private ParaAlignKind _alignKind = ParaAlignKind.Center;

        public int Index { get; set; }

        public int Align
        {
            get => _align;
            set
            {
                _align = value;
                _alignKind = QtAlignToParaAlignKind(value);
            }
        }

        public ParaAlignKind AlignKind
        {
            get => _alignKind;
            set
            {
                _alignKind = value;
                _align = ParaAlignKindToQtAlign(value);
            }
        }

        public double SpLine { get; set; } = 100;
        public double IndLeft { get; set; }
        public double IndRight { get; set; }
        public double IndFirst { get; set; }
        public double SpaceBefore { get; set; }
        public double SpaceAfter { get; set; }

        internal static ParaAlignKind QtAlignToParaAlignKind(int qtAlign)
        {
            int horizBits = qtAlign & 15;
            switch (horizBits)
            {
                case 1:
                    return ParaAlignKind.Left;
                case 2:
                    return ParaAlignKind.Right;
                case 8:
                    return ParaAlignKind.Justify;
                default:
                    return ParaAlignKind.Center;
            }
        }

        internal static int ParaAlignKindToQtAlign(ParaAlignKind kind)
        {
            switch (kind)
            {
                case ParaAlignKind.Left:
                    return 1;
                case ParaAlignKind.Right:
                    return 2;
                case ParaAlignKind.Justify:
                    return 8;
                default:
                    return 4;
            }
        }
    }

    public sealed class EddxTextParagraph
    {
        public int ParaStyleIndex { get; set; }
        public int DefaultCharStyleIndex { get; set; }
        public int ListStyleIndex { get; set; } = -1;
        public List<EddxTextRun> Runs { get; } = new List<EddxTextRun>();
    }

    public sealed class EddxTextRun
    {
        private string _text;

        public int CharStyleIndex { get; set; }

        public string Text
        {
            get => _text;
            set => _text = value == null ? null : NormalizeText(value);
        }

        public static EddxTextRun Create(int charStyleIndex, string text)
        {
            return new EddxTextRun
            {
                CharStyleIndex = charStyleIndex,
                _text = NormalizeText(text)
            };
        }

        public static string NormalizeText(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            bool needsNormalization = false;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch == '\r' || ch == '\u2028' || ch == '\u2029')
                {
                    needsNormalization = true;
                    break;
                }
            }

            if (!needsNormalization)
                return value;

            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch == '\r')
                {
                    sb.Append('\n');
                    if (i + 1 < value.Length && value[i + 1] == '\n')
                    {
                        i++;
                    }
                }
                else if (ch == '\u2028' || ch == '\u2029')
                {
                    sb.Append('\n');
                }
                else
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString();
        }
    }

    public sealed class EddxTableCell
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public int Borders { get; set; } = (int)TableBorderFlags.All;

        public TableBorderFlags BorderFlags
        {
            get => (TableBorderFlags)Borders;
            set => Borders = (int)value;
        }

        public int Traits { get; set; }
        public EddxFill Fill { get; set; }
        public EddxLine Line { get; set; }
        public EddxLine LeftLine { get; set; }
        public EddxLine TopLine { get; set; }
        public EddxLine RightLine { get; set; }
        public EddxLine BottomLine { get; set; }
        public EddxText Text { get; set; }
    }

    public sealed class EddxChartData
    {
        private string _mainType = "column";
        private ChartMainKind _mainKind = ChartMainKind.Column;

        public string MainType
        {
            get => _mainType;
            set
            {
                _mainType = value;
                _mainKind = ParseChartMainKind(value);
            }
        }

        public ChartMainKind MainKind
        {
            get => _mainKind;
            set
            {
                _mainKind = value;
                _mainType = FormatChartMainKind(value);
            }
        }

        public int SubIndex { get; set; }
        public List<string> Categories { get; } = new List<string>();
        public List<EddxChartSeries> Series { get; } = new List<EddxChartSeries>();
        public bool ShowLegend { get; set; } = true;
        public string LegendTop { get; set; } = "bottom";
        public string LegendLeft { get; set; } = "center";
        public string LegendRight { get; set; }
        public string LegendOrient { get; set; } = "horizontal";
        public string LegendIcon { get; set; }
        public double LegendFontSize { get; set; }
        public string LegendFontFamily { get; set; }
        public bool ShowXAxis { get; set; } = true;
        public bool ShowYAxis { get; set; } = true;
        public bool ShowXAxisLine { get; set; } = true;
        public bool ShowYAxisLine { get; set; } = true;
        public bool ShowXAxisTick { get; set; }
        public bool ShowYAxisTick { get; set; }
        public bool ShowYGridLines { get; set; } = true;
        public bool ShowXGridLines { get; set; }
        public double AxisFontSize { get; set; }
        public string AxisFontFamily { get; set; }
        public string XAxisType { get; set; }
        public string YAxisType { get; set; }
        public string XAxisName { get; set; }
        public string YAxisName { get; set; }
        public bool HasYMin { get; set; }
        public double YMin { get; set; }
        public bool HasYMax { get; set; }
        public double YMax { get; set; }
        public double YInterval { get; set; }
        public bool HasRadarCenter { get; set; }
        public double RadarCenterX { get; set; }
        public double RadarCenterY { get; set; }
        public double RadarRadius { get; set; }
        public int RadarSplitNumber { get; set; } = 5;
        public string RadarShape { get; set; } = "polygon";
        public double RadarMax { get; set; }
        public List<string> RadarIndicators { get; } = new List<string>();
        public List<double> RadarIndicatorMax { get; } = new List<double>();
        public int DataPrecision { get; set; } = 1;
        public bool IsPercent { get; set; }
        public string PrefixUnit { get; set; }
        public string Unit { get; set; }

        internal static ChartMainKind ParseChartMainKind(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return ChartMainKind.Unknown;

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "column", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Column;
            if (string.Equals(trimmed, "bar", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Bar;
            if (string.Equals(trimmed, "line", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Line;
            if (string.Equals(trimmed, "area", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Area;
            if (string.Equals(trimmed, "pie", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Pie;
            if (string.Equals(trimmed, "doughnut", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "donut", StringComparison.OrdinalIgnoreCase))
            {
                return ChartMainKind.Doughnut;
            }
            if (string.Equals(trimmed, "radar", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Radar;
            if (string.Equals(trimmed, "scatter", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Scatter;
            if (string.Equals(trimmed, "funnel", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Funnel;
            if (string.Equals(trimmed, "gauge", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Gauge;

            return ChartMainKind.Unknown;
        }

        internal static string FormatChartMainKind(ChartMainKind kind)
        {
            switch (kind)
            {
                case ChartMainKind.Column:
                    return "column";
                case ChartMainKind.Bar:
                    return "bar";
                case ChartMainKind.Line:
                    return "line";
                case ChartMainKind.Area:
                    return "area";
                case ChartMainKind.Pie:
                    return "pie";
                case ChartMainKind.Doughnut:
                    return "doughnut";
                case ChartMainKind.Radar:
                    return "radar";
                case ChartMainKind.Scatter:
                    return "scatter";
                case ChartMainKind.Funnel:
                    return "funnel";
                case ChartMainKind.Gauge:
                    return "gauge";
                default:
                    return string.Empty;
            }
        }
    }

    public sealed class EddxChartSeries
    {
        private string _type;
        private ChartMainKind _seriesKind;

        public string Name { get; set; }

        public string Type
        {
            get => _type;
            set
            {
                _type = value;
                _seriesKind = EddxChartData.ParseChartMainKind(value);
            }
        }

        public ChartMainKind SeriesKind
        {
            get => _seriesKind;
            set
            {
                _seriesKind = value;
                _type = EddxChartData.FormatChartMainKind(value);
            }
        }

        public string Stack { get; set; }
        public bool Smooth { get; set; }
        public string Step { get; set; }
        public string Color { get; set; }
        public string BorderColor { get; set; }
        public double LineWidth { get; set; } = 2.0;
        public bool HasAreaFill { get; set; }
        public double AreaOpacity { get; set; }
        public bool ShowSymbol { get; set; } = true;
        public string Symbol { get; set; } = "emptyCircle";
        public double SymbolSize { get; set; } = 5.0;
        public bool ShowLabel { get; set; }
        public string LabelPosition { get; set; }
        public double LabelFontSize { get; set; }
        public string LabelFontFamily { get; set; }
        public double BarCategoryGapPercent { get; set; } = 30.0;
        public double BarGapPercent { get; set; } = 20.0;
        public bool HasCenter { get; set; }
        public double CenterX { get; set; }
        public double CenterY { get; set; }
        public bool RadiusIsPercent { get; set; }
        public double InnerRadius { get; set; }
        public double OuterRadius { get; set; }
        public double StartAngle { get; set; } = 90.0;
        public string RoseType { get; set; }
        public List<double> Values { get; } = new List<double>();
        public List<EddxChartSlice> Slices { get; } = new List<EddxChartSlice>();
    }

    public sealed class EddxChartSlice
    {
        public string Name { get; set; }
        public double Value { get; set; }
        public string Color { get; set; }
        public string BorderColor { get; set; }
        public bool Selected { get; set; }
    }
}
