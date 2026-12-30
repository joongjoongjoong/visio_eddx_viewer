using System;
using System.Collections.Generic;

namespace EddxViewer.Viewers.Vsdx
{
    public sealed class VsdxDocument
    {
        private VsdxTheme _defaultTheme = new VsdxTheme();

        public VsdxDocument()
        {
            ColorTable = new Dictionary<int, string>();
            FaceNames = new Dictionary<int, string>();
            DocumentFaceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Themes = new List<VsdxTheme>();
            StyleSheets = new Dictionary<string, VsdxStyleSheet>(StringComparer.OrdinalIgnoreCase);
        }

        internal VsdxDocument(VsdxDocument metadataSource)
        {
            if (metadataSource == null)
                throw new ArgumentNullException(nameof(metadataSource));

            FilePath = metadataSource.FilePath;
            _defaultTheme = metadataSource._defaultTheme;
            ColorTable = metadataSource.ColorTable;
            FaceNames = metadataSource.FaceNames;
            DocumentFaceNames = metadataSource.DocumentFaceNames;
            Themes = metadataSource.Themes;
            StyleSheets = metadataSource.StyleSheets;
        }

        public string FilePath { get; set; }
        public Dictionary<int, string> ColorTable { get; }
        public Dictionary<int, string> FaceNames { get; }
        public HashSet<string> DocumentFaceNames { get; }
        public List<VsdxTheme> Themes { get; }

        public VsdxTheme DefaultTheme
        {
            get => _defaultTheme;
            set => _defaultTheme = value ?? new VsdxTheme();
        }

        public Dictionary<string, VsdxStyleSheet> StyleSheets { get; }
        public Dictionary<string, VsdxMaster> Masters { get; } = new Dictionary<string, VsdxMaster>(StringComparer.OrdinalIgnoreCase);
        public List<VsdxPage> Pages { get; } = new List<VsdxPage>();
        public Dictionary<string, VsdxPage> PagesById { get; } = new Dictionary<string, VsdxPage>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class VsdxStyleSheet
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string LineStyle { get; set; }
        public string FillStyle { get; set; }
        public string TextStyle { get; set; }
        public Dictionary<string, VsdxCell> Cells { get; } = new Dictionary<string, VsdxCell>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, Dictionary<string, VsdxCell>> CharRows { get; } = new Dictionary<int, Dictionary<string, VsdxCell>>();
        public Dictionary<int, Dictionary<string, VsdxCell>> ParaRows { get; } = new Dictionary<int, Dictionary<string, VsdxCell>>();
        public SortedDictionary<int, VsdxGradientStop> FillGradientStops { get; } = new SortedDictionary<int, VsdxGradientStop>();
    }

    public sealed class VsdxMaster
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<VsdxShape> TopShapes { get; } = new List<VsdxShape>();
        public Dictionary<string, VsdxShape> ShapesById { get; } = new Dictionary<string, VsdxShape>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, byte[]> MediaByRelId { get; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class VsdxPage
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsBackground { get; set; }
        public string BackPageId { get; set; }
        public double WidthInches { get; set; } = 11.0;
        public double HeightInches { get; set; } = 8.5;
        public double DrawingScaleFactor { get; set; } = 1.0;
        public int PageLineJumpCode { get; set; } = 1;
        public int PageLineJumpStyle { get; set; }
        public double LineJumpFactorX { get; set; } = 0.667;
        public double LineJumpFactorY { get; set; } = 0.667;
        public int? ThemeIndex { get; set; }
        public int? ColorSchemeIndex { get; set; }
        public int? EffectSchemeIndex { get; set; }
        public int VariationColorIndex { get; set; }
        public int VariationStyleIndex { get; set; }
        public Dictionary<int, bool> LayerVisibility { get; } = new Dictionary<int, bool>();
        public List<VsdxShape> Shapes { get; } = new List<VsdxShape>();
        public Dictionary<string, byte[]> MediaByRelId { get; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class VsdxCell
    {
        public string Name { get; set; }
        public string Value { get; set; }
        public string Formula { get; set; }
        public string Unit { get; set; }
    }

    public sealed class VsdxShape
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public bool Deleted { get; set; }
        public string MasterId { get; set; }
        public string MasterShapeId { get; set; }
        public string LineStyle { get; set; }
        public string FillStyle { get; set; }
        public string TextStyle { get; set; }
        public Dictionary<string, VsdxCell> Cells { get; } = new Dictionary<string, VsdxCell>(StringComparer.OrdinalIgnoreCase);
        public SortedDictionary<int, VsdxGeometrySection> Geometries { get; } = new SortedDictionary<int, VsdxGeometrySection>();
        public Dictionary<int, Dictionary<string, VsdxCell>> CharRows { get; } = new Dictionary<int, Dictionary<string, VsdxCell>>();
        public Dictionary<int, Dictionary<string, VsdxCell>> ParaRows { get; } = new Dictionary<int, Dictionary<string, VsdxCell>>();
        public SortedDictionary<int, VsdxGradientStop> FillGradientStops { get; } = new SortedDictionary<int, VsdxGradientStop>();
        public Dictionary<int, string> FieldValues { get; } = new Dictionary<int, string>();
        public bool HasTextElement { get; set; }
        public List<VsdxTextPiece> TextPieces { get; } = new List<VsdxTextPiece>();
        public VsdxForeignData ForeignData { get; set; }
        public List<VsdxShape> Children { get; } = new List<VsdxShape>();
    }

    public sealed class VsdxGeometrySection
    {
        public int Index { get; set; }
        public bool? NoFill { get; set; }
        public bool? NoLine { get; set; }
        public bool? NoShow { get; set; }
        public SortedDictionary<int, VsdxGeometryRow> Rows { get; } = new SortedDictionary<int, VsdxGeometryRow>();
    }

    public sealed class VsdxGeometryRow
    {
        public int Index { get; set; }
        public string Type { get; set; }
        public bool Deleted { get; set; }
        public Dictionary<string, VsdxCell> Cells { get; } = new Dictionary<string, VsdxCell>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> InheritedCells { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class VsdxTextPiece
    {
        public int CharIndex { get; set; }
        public int ParaIndex { get; set; }
        public int FieldIndex { get; set; } = -1;
        public string Text { get; set; }
    }

    public sealed class VsdxGradientStop
    {
        public int Index { get; set; }
        public bool Deleted { get; set; }
        public VsdxCell Color { get; set; }
        public VsdxCell Transparency { get; set; }
        public VsdxCell Position { get; set; }
    }

    public sealed class VsdxForeignData
    {
        public string ForeignType { get; set; }
        public string CompressionType { get; set; }
        public string RelId { get; set; }
        public byte[] InlineBytes { get; set; }
    }

    public sealed class VsdxThemeGradientStop
    {
        public double Position { get; set; }
        public VsdxThemeColorSpec Color { get; set; }
    }

    public sealed class VsdxThemeColorSpec
    {
        public string SchemeColor { get; set; }
        public string FixedHex { get; set; }
        public double? Tint { get; set; }
        public double? Shade { get; set; }
        public double? LumMod { get; set; }
        public double? LumOff { get; set; }
        public double? SatMod { get; set; }
        public int? FontStyleFlags { get; set; }
        public List<VsdxThemeGradientStop> GradientStops { get; } = new List<VsdxThemeGradientStop>();
        public double? GradientAngleDeg { get; set; }
    }

    public sealed class VsdxVariationStyle
    {
        public int FillIdx { get; set; } = 1;
        public int LineIdx { get; set; } = 1;
        public int FontIdx { get; set; } = 1;
        public int EffectIdx { get; set; } = 1;
    }

    public sealed class VsdxThemeShadowSpec
    {
        public double DistanceInches { get; set; }
        public double DirectionDeg { get; set; }
        public double BlurRadiusDip { get; set; }
        public double Alpha { get; set; } = 0.35;
        public VsdxThemeColorSpec ColorSpec { get; set; }
    }

    public sealed class VsdxTheme
    {
        public int? ThemeSchemeEnum { get; set; }
        public int? ColorSchemeEnum { get; set; }
        public int? EffectSchemeEnum { get; set; }
        public bool IsNoneEffectScheme { get; set; }
        public Dictionary<string, string> Colors { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, string> VariationColors { get; } = new Dictionary<int, string>();
        public List<Dictionary<int, string>> VariationColorSchemes { get; } = new List<Dictionary<int, string>>();
        public List<VsdxThemeColorSpec> FillStyles { get; } = new List<VsdxThemeColorSpec>();
        public List<VsdxThemeColorSpec> LineStyles { get; } = new List<VsdxThemeColorSpec>();
        public List<VsdxThemeColorSpec> FontStyles { get; } = new List<VsdxThemeColorSpec>();
        internal List<Dictionary<string, int>> ConnectorExtensions { get; } = new List<Dictionary<string, int>>();
        public List<VsdxThemeColorSpec> ConnectorLineStyles { get; } = new List<VsdxThemeColorSpec>();
        public List<VsdxThemeColorSpec> ConnectorFontStyles { get; } = new List<VsdxThemeColorSpec>();
        public List<VsdxThemeShadowSpec> EffectShadows { get; } = new List<VsdxThemeShadowSpec>();
        public List<List<VsdxVariationStyle>> VariationStyles { get; } = new List<List<VsdxVariationStyle>>();
        public string LatinFont { get; set; }
        public string HangulFont { get; set; }
    }
}
