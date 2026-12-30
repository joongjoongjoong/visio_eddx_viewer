using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    internal static class RichTextRenderer
    {
        private sealed class BuiltParagraphItem
        {
            public FormattedText Ft { get; set; }
            public RichSupSubParagraph RichPara { get; set; }
            public double SpaceBefore { get; set; }
            public double SpaceAfter { get; set; }
            public double IndLeft { get; set; }
            public double IndFirstShift { get; set; }
            public List<(int Start, int Length, Color Color)> BgSpans { get; set; }
            public int TotalTextLen { get; set; }
            public double BaseFontSize { get; set; }
            public ParaAlignKind Align { get; set; }
            public bool WrappedByLimit { get; set; }
            public string BulletGlyph { get; set; }
            public Typeface BulletTf { get; set; }
            public Brush BulletBrush { get; set; }
            public double BulletGap { get; set; }
        }

        private sealed class RichSupSubFragment
        {
            public FormattedText Ft { get; set; }
            public CharPosKind Pos { get; set; }
            public double UnscaledFontSize { get; set; }
            public double Width { get; set; }
            public bool IsWhitespace { get; set; }
            public Color? BgColor { get; set; }
        }

        private sealed class RichSupSubLine
        {
            public List<RichSupSubFragment> Fragments { get; } = new List<RichSupSubFragment>();
            public double Width { get; set; }
            public double TrimWidth { get; set; }
            public double LineHeight { get; set; }
            public double Baseline { get; set; }
            public double RefFontSize { get; set; }
            public double OffsetX { get; set; }
        }

        private sealed class RichSupSubParagraph
        {
            public List<RichSupSubLine> Lines { get; } = new List<RichSupSubLine>();
            public double TotalHeight { get; set; }
            public double NaturalWidth { get; set; }
            public double LayoutWidth { get; set; }
            public double FirstLineOffsetX { get; set; }
            public double FirstLineBaseline { get; set; }
        }

        private readonly struct SupSubWordUnit
        {
            public SupSubWordUnit(bool isNewline, bool isSpace, List<RichSupSubFragment> frags, double width)
            {
                IsNewline = isNewline;
                IsSpace = isSpace;
                Frags = frags;
                Width = width;
            }

            public bool IsNewline { get; }
            public bool IsSpace { get; }
            public List<RichSupSubFragment> Frags { get; }
            public double Width { get; }
        }

        // EdrawMax (Qt QTextDocument) ignores <Margins Left/Right> for TextBlock wrapping/alignment
        // and uses a fixed 4px documentMargin per side (8px total) with 96 DPI Display glyph metrics.
        private const double QtDocumentMargin = 4.0;
        private const double DocumentLayoutPixelsPerDip = 1.0;

        private static readonly LruCache<DisplayBreakCacheKey, DisplayBreakCacheValue> DisplayBreakCache =
            new LruCache<DisplayBreakCacheKey, DisplayBreakCacheValue>(2048);

        internal static void ClearCaches()
        {
            DisplayBreakCache.Clear();
        }

        internal static void Render(
            DrawingContext dc,
            EddxText txt,
            double pixelsPerDip,
            bool parentFlipX = false,
            bool parentFlipY = false,
            double shapeWrapWidth = 0.0,
            bool shapeTextAdjustSize = false,
            bool useFixedHorizontalMargin = false)
        {
            if (dc == null || txt == null || txt.Paragraphs.Count == 0 || !HasAnyNonEmptyRun(txt))
                return;

            double safeDpi = TextLayoutHelper.SafePixelsPerDip(pixelsPerDip);
            var t = txt.Transform;
            Matrix m = BuildTextTransformMatrix(t, parentFlipX, parentFlipY);
            dc.PushTransform(WpfBrushPenFactory.CreateFrozenMatrixTransform(m));

            try
            {
                double boxW = Math.Abs(TextLayoutHelper.SafeNum(t?.Width ?? 0.0));
                double boxH = Math.Abs(TextLayoutHelper.SafeNum(t?.Height ?? 0.0));
                double marginL = useFixedHorizontalMargin ? QtDocumentMargin : TextLayoutHelper.SafeNum(txt.MarginLeft, 2.0);
                double marginR = useFixedHorizontalMargin ? QtDocumentMargin : TextLayoutHelper.SafeNum(txt.MarginRight, 2.0);
                double marginT = TextLayoutHelper.SafeNum(txt.MarginTop, 2.0);
                double marginB = TextLayoutHelper.SafeNum(txt.MarginBottom, 2.0);

                double txtWrapW = TextLayoutHelper.SafeNum(txt.WrapWidth);
                double fallbackWrapW = TextLayoutHelper.SafeNum(shapeWrapWidth);
                double effectiveWrapW = txtWrapW > 1.0 ? txtWrapW : (fallbackWrapW > 1.0 ? fallbackWrapW : 0.0);

                bool extendHoriz = (txt.ExtendFlags & TextExtendModeFlags.AutoBoth) != 0;
                bool autoExtend = extendHoriz || !txt.WordWrap;
                bool textAdjustSize = txt.TextAdjustSize || shapeTextAdjustSize;
                double tabStop = TextLayoutHelper.SafeNum(txt.TabStop, 35.0) > 1.0 ? txt.TabStop : 35.0;

                double layoutBoxW = boxW > 2.0 ? boxW : effectiveWrapW;
                bool enableWrap = !autoExtend && layoutBoxW > 2.0;
                double availW = Math.Max(1.0, layoutBoxW - marginL - marginR);

                var builtParas = new List<BuiltParagraphItem>(txt.Paragraphs.Count);
                double totalHeight = 0.0;
                double maxNaturalW = 0.0;
                var listCounters = new Dictionary<int, int>();

                for (int pi = 0; pi < txt.Paragraphs.Count; pi++)
                {
                    var item = LayoutSingleParagraph(
                        txt,
                        txt.Paragraphs[pi],
                        listCounters,
                        availW,
                        marginL,
                        marginR,
                        enableWrap,
                        effectiveWrapW,
                        tabStop,
                        safeDpi,
                        out double paraNaturalW,
                        out double paraTotalH);

                    if (paraNaturalW > maxNaturalW)
                        maxNaturalW = paraNaturalW;
                    totalHeight += paraTotalH;
                    builtParas.Add(item);
                }

                bool pushedScale = TryPushFitScale(
                    dc,
                    textAdjustSize,
                    enableWrap,
                    boxW,
                    boxH,
                    marginT,
                    marginB,
                    availW,
                    totalHeight,
                    maxNaturalW);

                try
                {
                    double curY = ComputeStartY(txt.VAlignKind, boxH, marginT, marginB, totalHeight);
                    for (int i = 0; i < builtParas.Count; i++)
                    {
                        var item = builtParas[i];
                        curY += item.SpaceBefore;
                        curY += DrawBuiltParagraphItem(dc, item, boxW, marginL, marginR, enableWrap, effectiveWrapW, curY, safeDpi);
                        curY += item.SpaceAfter;
                    }
                }
                finally
                {
                    if (pushedScale)
                        dc.Pop();
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private static bool HasAnyNonEmptyRun(EddxText txt)
        {
            for (int i = 0; i < txt.Paragraphs.Count; i++)
            {
                var p = txt.Paragraphs[i];
                if (p == null)
                    continue;
                for (int j = 0; j < p.Runs.Count; j++)
                {
                    if (!string.IsNullOrEmpty(p.Runs[j]?.Text))
                        return true;
                }
            }
            return false;
        }

        private static Matrix BuildTextTransformMatrix(EddxTransform t, bool parentFlipX, bool parentFlipY)
        {
            var m = Matrix.Identity;
            if (t == null)
                return m;

            double locX = TextLayoutHelper.SafeNum(t.LocPinX);
            double locY = TextLayoutHelper.SafeNum(t.LocPinY);
            double angle = TextLayoutHelper.SafeNum(t.Angle);
            double pinX = TextLayoutHelper.SafeNum(t.GPinX);
            double pinY = TextLayoutHelper.SafeNum(t.GPinY);

            m.Translate(-locX, -locY);
            if (Math.Abs(angle) > 1e-6)
                m.Rotate(angle);
            if (parentFlipX || parentFlipY)
                m.Scale(parentFlipX ? -1.0 : 1.0, parentFlipY ? -1.0 : 1.0);
            m.Translate(pinX, pinY);
            return m;
        }

        private static bool TryPushFitScale(
            DrawingContext dc,
            bool textAdjustSize,
            bool enableWrap,
            double boxW,
            double boxH,
            double marginT,
            double marginB,
            double availW,
            double totalHeight,
            double maxNaturalW)
        {
            if (!textAdjustSize || boxW <= 6.0 || boxH <= 6.0)
                return false;

            double availH = Math.Max(2.0, boxH - marginT - marginB);
            double scaleH = totalHeight > availH + 1.0 ? (availH / totalHeight) : 1.0;
            double scaleW = (!enableWrap && maxNaturalW > availW + 1.0) ? (availW / maxNaturalW) : 1.0;
            double fitScale = Math.Min(scaleW, scaleH);
            if (fitScale >= 0.98)
                return false;

            fitScale = TextLayoutHelper.Clamp(fitScale, 0.45, 1.0);
            dc.PushTransform(WpfBrushPenFactory.CreateFrozenScaleTransform(fitScale, fitScale, boxW * 0.5, boxH * 0.5));
            return true;
        }

        private static double ComputeStartY(TextVAlignKind vAlign, double boxH, double marginT, double marginB, double totalHeight)
        {
            switch (vAlign)
            {
                case TextVAlignKind.Top:
                    return marginT;
                case TextVAlignKind.Bottom:
                    return boxH > 0.5 ? Math.Max(marginT, boxH - marginB - totalHeight) : (-marginB - totalHeight);
                default:
                    return (boxH - totalHeight) * 0.5;
            }
        }

        private static BuiltParagraphItem LayoutSingleParagraph(
            EddxText txt,
            EddxTextParagraph para,
            Dictionary<int, int> listCounters,
            double availW,
            double marginL,
            double marginR,
            bool enableWrap,
            double effectiveWrapW,
            double tabStop,
            double pixelsPerDip,
            out double naturalWidth,
            out double totalParagraphHeight)
        {
            var pStyle = ResolveParaStyle(txt, para.ParaStyleIndex);
            int firstCharIdx = para.Runs.Count > 0 ? para.Runs[0].CharStyleIndex : para.DefaultCharStyleIndex;
            var baseCs = GetCharStyle(txt, firstCharIdx);
            var defaultTypeface = CreateTypeface(baseCs);
            double defaultFontSize = ToSafeDipFontSize(baseCs.Size);
            var defaultBrush = RenderResourceCache.GetFrozenBrush(ColorParser.ParseColor(baseCs.Color ?? txt.DefaultColor, Colors.Black));
            ParaAlignKind align = pStyle.AlignKind;

            InspectParagraphRuns(txt, para, out bool paraHasVisibleText, out bool paraHasSubSup);
            ResolveBulletMarker(
                txt,
                para,
                pStyle,
                listCounters,
                paraHasVisibleText,
                defaultFontSize,
                out string bulletGlyph,
                out double bulletGap,
                out double extraListIndent);

            double spaceBefore = TextLayoutHelper.SafeNum(pStyle.SpaceBefore);
            double spaceAfter = TextLayoutHelper.SafeNum(pStyle.SpaceAfter);
            double indLeft = TextLayoutHelper.SafeNum(pStyle.IndLeft);
            double indRight = TextLayoutHelper.SafeNum(pStyle.IndRight);
            double indFirst = TextLayoutHelper.SafeNum(pStyle.IndFirst);

            double effIndLeft = indLeft + extraListIndent;
            double maxTextWidth = Math.Max(1.0, availW - effIndLeft - indRight);

            bool isBold = (baseCs.StyleFlags & CharStyleFlags.Bold) != 0;
            bool isItalic = (baseCs.StyleFlags & CharStyleFlags.Italic) != 0;
            double spaceW = Math.Max(2.0, RenderResourceCache.GetSpaceWidth(baseCs.Family, defaultFontSize, isBold, isItalic, pixelsPerDip));

            ComputeFirstLineIndent(align, indFirst, effIndLeft, spaceW, out string indFirstPrefix, out double indFirstShift);

            if (paraHasSubSup)
            {
                var expRuns = ExpandParagraphRuns(para.Runs, tabStop, spaceW, defaultFontSize, applyHangulJoin: false, maxHangulRun: 0, out _);
                double richLimitW = enableWrap
                    ? maxTextWidth
                    : (effectiveWrapW > 1.0 ? Math.Max(1.0, effectiveWrapW - marginL - marginR - effIndLeft - indRight) : 0.0);

                var richPara = BuildRichSupSubParagraph(
                    txt,
                    pStyle,
                    defaultFontSize,
                    expRuns,
                    indFirstPrefix,
                    align,
                    enableWrap,
                    richLimitW,
                    pixelsPerDip,
                    out bool richWrappedByLimit);

                naturalWidth = richPara.NaturalWidth + extraListIndent;
                totalParagraphHeight = spaceBefore + richPara.TotalHeight + spaceAfter;
                return new BuiltParagraphItem
                {
                    RichPara = richPara,
                    SpaceBefore = spaceBefore,
                    SpaceAfter = spaceAfter,
                    IndLeft = effIndLeft,
                    IndFirstShift = indFirstShift,
                    BaseFontSize = defaultFontSize,
                    Align = align,
                    WrappedByLimit = richWrappedByLimit,
                    BulletGlyph = bulletGlyph,
                    BulletTf = defaultTypeface,
                    BulletBrush = defaultBrush,
                    BulletGap = bulletGap
                };
            }

            return LayoutFormattedParagraph(
                txt,
                para,
                pStyle,
                baseCs,
                firstCharIdx,
                defaultTypeface,
                defaultFontSize,
                defaultBrush,
                align,
                indFirstPrefix,
                indFirstShift,
                effIndLeft,
                indRight,
                extraListIndent,
                spaceBefore,
                spaceAfter,
                marginL,
                marginR,
                enableWrap,
                maxTextWidth,
                effectiveWrapW,
                tabStop,
                spaceW,
                bulletGlyph,
                bulletGap,
                pixelsPerDip,
                out naturalWidth,
                out totalParagraphHeight);
        }

        private static BuiltParagraphItem LayoutFormattedParagraph(
            EddxText txt,
            EddxTextParagraph para,
            EddxParaStyle pStyle,
            EddxCharStyle baseCs,
            int firstCharIdx,
            Typeface defaultTypeface,
            double defaultFontSize,
            Brush defaultBrush,
            ParaAlignKind align,
            string indFirstPrefix,
            double indFirstShift,
            double effIndLeft,
            double indRight,
            double extraListIndent,
            double spaceBefore,
            double spaceAfter,
            double marginL,
            double marginR,
            bool enableWrap,
            double maxTextWidth,
            double effectiveWrapW,
            double tabStop,
            double spaceW,
            string bulletGlyph,
            double bulletGap,
            double pixelsPerDip,
            out double naturalWidth,
            out double totalParagraphHeight)
        {
            (FormattedText Ft, List<(int Start, int Length, Color Color)> BgSpans, int TotalLen) built;
            bool wrappedByLimit = enableWrap;

            if (enableWrap)
            {
                int maxHangulRun = Math.Max(2, Math.Min(24, (int)Math.Floor(maxTextWidth / Math.Max(4.0, defaultFontSize * 0.92))));
                var joinedRuns = ExpandParagraphRuns(para.Runs, tabStop, spaceW, defaultFontSize, applyHangulJoin: true, maxHangulRun: maxHangulRun, out bool anyHangulJoinInserted);
                built = BuildParagraphFormattedText(
                    txt,
                    pStyle,
                    baseCs,
                    firstCharIdx,
                    defaultTypeface,
                    defaultFontSize,
                    defaultBrush,
                    joinedRuns,
                    indFirstPrefix,
                    align,
                    enableWrap: true,
                    maxTextWidth: maxTextWidth,
                    pixelsPerDip: pixelsPerDip);

                // Compute rawRuns LAZILY only when Hangul word-joiner actually modified text and pushed MinWidth past maxTextWidth
                if (anyHangulJoinInserted && built.Ft.MinWidth > maxTextWidth + 2.0)
                {
                    var rawRuns = ExpandParagraphRuns(para.Runs, tabStop, spaceW, defaultFontSize, applyHangulJoin: false, maxHangulRun: 0, out _);
                    built = BuildParagraphFormattedText(
                        txt,
                        pStyle,
                        baseCs,
                        firstCharIdx,
                        defaultTypeface,
                        defaultFontSize,
                        defaultBrush,
                        rawRuns,
                        indFirstPrefix,
                        align,
                        enableWrap: true,
                        maxTextWidth: maxTextWidth,
                        pixelsPerDip: pixelsPerDip);
                }
            }
            else
            {
                var rawRuns = ExpandParagraphRuns(para.Runs, tabStop, spaceW, defaultFontSize, applyHangulJoin: false, maxHangulRun: 0, out _);
                built = BuildParagraphFormattedText(
                    txt,
                    pStyle,
                    baseCs,
                    firstCharIdx,
                    defaultTypeface,
                    defaultFontSize,
                    defaultBrush,
                    rawRuns,
                    indFirstPrefix,
                    align,
                    enableWrap: false,
                    maxTextWidth: maxTextWidth,
                    pixelsPerDip: pixelsPerDip);

                if (effectiveWrapW > 1.0)
                {
                    double limitW = Math.Max(1.0, effectiveWrapW - marginL - marginR - effIndLeft - indRight);
                    if (built.Ft.WidthIncludingTrailingWhitespace > limitW + 1.0)
                    {
                        var initialRawBuilt = built;
                        int wrapHangul = Math.Max(2, Math.Min(24, (int)Math.Floor(limitW / Math.Max(4.0, defaultFontSize * 0.92))));
                        var limitRuns = ExpandParagraphRuns(para.Runs, tabStop, spaceW, defaultFontSize, applyHangulJoin: true, maxHangulRun: wrapHangul, out bool anyHangulJoinInserted);
                        if (anyHangulJoinInserted)
                        {
                            built = BuildParagraphFormattedText(
                                txt,
                                pStyle,
                                baseCs,
                                firstCharIdx,
                                defaultTypeface,
                                defaultFontSize,
                                defaultBrush,
                                limitRuns,
                                indFirstPrefix,
                                align,
                                enableWrap: true,
                                maxTextWidth: limitW,
                                pixelsPerDip: pixelsPerDip);

                            if (built.Ft.MinWidth > limitW + 2.0)
                            {
                                built = BuildParagraphFormattedText(
                                    txt,
                                    pStyle,
                                    baseCs,
                                    firstCharIdx,
                                    defaultTypeface,
                                    defaultFontSize,
                                    defaultBrush,
                                    rawRuns,
                                    indFirstPrefix,
                                    align,
                                    enableWrap: true,
                                    maxTextWidth: limitW,
                                    pixelsPerDip: pixelsPerDip,
                                    reusableNoWrapIdeal: initialRawBuilt);
                            }
                        }
                        else
                        {
                            built = BuildParagraphFormattedText(
                                txt,
                                pStyle,
                                baseCs,
                                firstCharIdx,
                                defaultTypeface,
                                defaultFontSize,
                                defaultBrush,
                                rawRuns,
                                indFirstPrefix,
                                align,
                                enableWrap: true,
                                maxTextWidth: limitW,
                                pixelsPerDip: pixelsPerDip,
                                reusableNoWrapIdeal: initialRawBuilt);
                        }
                        wrappedByLimit = true;
                    }
                }
            }

            naturalWidth = built.Ft.WidthIncludingTrailingWhitespace + extraListIndent;
            totalParagraphHeight = spaceBefore + built.Ft.Height + spaceAfter;
            return new BuiltParagraphItem
            {
                Ft = built.Ft,
                SpaceBefore = spaceBefore,
                SpaceAfter = spaceAfter,
                IndLeft = effIndLeft,
                IndFirstShift = indFirstShift,
                BgSpans = built.BgSpans,
                TotalTextLen = built.TotalLen,
                BaseFontSize = defaultFontSize,
                Align = align,
                WrappedByLimit = wrappedByLimit,
                BulletGlyph = bulletGlyph,
                BulletTf = defaultTypeface,
                BulletBrush = defaultBrush,
                BulletGap = bulletGap
            };
        }

        private static void InspectParagraphRuns(
            EddxText txt,
            EddxTextParagraph para,
            out bool hasVisibleText,
            out bool hasSubSup)
        {
            hasVisibleText = false;
            hasSubSup = false;
            for (int ri = 0; ri < para.Runs.Count; ri++)
            {
                var run = para.Runs[ri];
                if (run == null || string.IsNullOrEmpty(run.Text))
                    continue;
                if (!string.IsNullOrWhiteSpace(run.Text))
                    hasVisibleText = true;
                if (!hasSubSup)
                {
                    var rcs = GetCharStyle(txt, run.CharStyleIndex);
                    if (rcs.PosKind == CharPosKind.Superscript || rcs.PosKind == CharPosKind.Subscript)
                        hasSubSup = true;
                }
            }
        }

        private static void ResolveBulletMarker(
            EddxText txt,
            EddxTextParagraph para,
            EddxParaStyle pStyle,
            Dictionary<int, int> listCounters,
            bool paraHasVisibleText,
            double defaultFontSize,
            out string bulletGlyph,
            out double bulletGap,
            out double extraListIndent)
        {
            bulletGlyph = null;
            bulletGap = 0.0;
            extraListIndent = 0.0;

            if (!paraHasVisibleText || para.ListStyleIndex < 0 || !txt.ListStyles.TryGetValue(para.ListStyleIndex, out var listStyle) || listStyle == null)
                return;

            int num = listCounters.TryGetValue(para.ListStyleIndex, out int prev) ? prev + 1 : 1;
            listCounters[para.ListStyleIndex] = num;

            switch (listStyle.BulletKind)
            {
                case ListBulletKind.Circle:
                    bulletGlyph = "◦";
                    break;
                case ListBulletKind.Square:
                    bulletGlyph = "▪";
                    break;
                case ListBulletKind.Number:
                    bulletGlyph = num.ToString(CultureInfo.InvariantCulture) + ".";
                    break;
                default:
                    bulletGlyph = "•";
                    break;
            }

            bulletGap = Math.Max(10.0, defaultFontSize * (listStyle.BulletKind == ListBulletKind.Number ? 1.45 : 0.88));
            double bulletLeadPad = listStyle.Indent > 0
                ? Math.Max(4.0, defaultFontSize * 0.32) + Math.Max(0, listStyle.Indent - 1) * Math.Max(12.0, defaultFontSize * 1.1)
                : 1.0;
            double targetTextLeft = bulletLeadPad + bulletGap;
            extraListIndent = Math.Max(0.0, targetTextLeft - TextLayoutHelper.SafeNum(pStyle.IndLeft));
        }

        private static void ComputeFirstLineIndent(
            ParaAlignKind align,
            double indFirst,
            double effIndLeft,
            double spaceW,
            out string indFirstPrefix,
            out double indFirstShift)
        {
            indFirstPrefix = string.Empty;
            indFirstShift = 0.0;

            if (align != ParaAlignKind.Left && align != ParaAlignKind.Justify)
                return;

            if (indFirst > 0.5)
            {
                int indSpaces = Math.Max(1, Math.Min(60, (int)Math.Round(indFirst / Math.Max(1.0, spaceW))));
                indFirstPrefix = new string('\u00A0', indSpaces);
            }
            else if (indFirst < -0.5)
            {
                indFirstShift = Math.Max(-effIndLeft, indFirst);
            }
        }

        private static double DrawBuiltParagraphItem(
            DrawingContext dc,
            BuiltParagraphItem item,
            double boxW,
            double marginL,
            double marginR,
            bool enableWrap,
            double effectiveWrapW,
            double curY,
            double pixelsPerDip)
        {
            double drawX = marginL + item.IndLeft + item.IndFirstShift;

            if (item.RichPara != null)
            {
                drawX = ComputeHorizontalBlockX(drawX, item.Align, item.WrappedByLimit, enableWrap, effectiveWrapW, boxW, marginR, item.RichPara.NaturalWidth, item.RichPara.LayoutWidth);
                if (!string.IsNullOrEmpty(item.BulletGlyph))
                {
                    DrawBulletGlyph(
                        dc,
                        item.BulletGlyph,
                        item.BulletTf,
                        item.BaseFontSize,
                        item.BulletBrush,
                        marginL,
                        drawX + item.RichPara.FirstLineOffsetX,
                        item.BulletGap,
                        curY,
                        item.RichPara.FirstLineBaseline,
                        pixelsPerDip);
                }

                DrawRichSupSubParagraph(dc, item.RichPara, drawX, curY);
                return item.RichPara.TotalHeight;
            }

            drawX = ComputeHorizontalBlockX(
                drawX,
                item.Align,
                item.WrappedByLimit,
                enableWrap,
                effectiveWrapW,
                boxW,
                marginR,
                item.Ft.WidthIncludingTrailingWhitespace,
                item.Ft.MaxTextWidth);

            if (item.BgSpans != null && item.BgSpans.Count > 0)
            {
                DrawParagraphHighlights(dc, item, drawX, curY);
            }

            if (!string.IsNullOrEmpty(item.BulletGlyph))
            {
                double textStartX = drawX;
                if (item.WrappedByLimit)
                {
                    double wLine = item.Ft.WidthIncludingTrailingWhitespace;
                    if (item.Ft.TextAlignment == TextAlignment.Center && wLine < item.Ft.MaxTextWidth)
                        textStartX = drawX + (item.Ft.MaxTextWidth - wLine) * 0.5;
                    else if (item.Ft.TextAlignment == TextAlignment.Right && wLine < item.Ft.MaxTextWidth)
                        textStartX = drawX + (item.Ft.MaxTextWidth - wLine);
                }

                DrawBulletGlyph(
                    dc,
                    item.BulletGlyph,
                    item.BulletTf,
                    item.BaseFontSize,
                    item.BulletBrush,
                    marginL,
                    textStartX,
                    item.BulletGap,
                    curY,
                    item.Ft.Baseline,
                    pixelsPerDip);
            }

            dc.DrawText(item.Ft, new Point(drawX, curY));
            return item.Ft.Height;
        }

        private static double ComputeHorizontalBlockX(
            double defaultLeftX,
            ParaAlignKind align,
            bool wrappedByLimit,
            bool enableWrap,
            double effectiveWrapW,
            double boxW,
            double marginR,
            double naturalW,
            double wrappedBlockW)
        {
            if (!wrappedByLimit)
            {
                if (align == ParaAlignKind.Right)
                    return boxW - marginR - naturalW;
                if (align != ParaAlignKind.Left && align != ParaAlignKind.Justify)
                    return (boxW - naturalW) * 0.5;
                return defaultLeftX;
            }

            if (!enableWrap && effectiveWrapW > 1.0)
            {
                if (align == ParaAlignKind.Right)
                    return boxW - marginR - wrappedBlockW;
                if (align != ParaAlignKind.Left && align != ParaAlignKind.Justify)
                    return (boxW - wrappedBlockW) * 0.5;
            }

            return defaultLeftX;
        }

        private static void DrawBulletGlyph(
            DrawingContext dc,
            string glyph,
            Typeface tf,
            double fontSize,
            Brush brush,
            double marginL,
            double lineStartX,
            double bulletGap,
            double curY,
            double lineBaseline,
            double pixelsPerDip)
        {
            var bFt = new FormattedText(
                glyph,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                tf,
                TextLayoutHelper.SafePositiveFontSize(fontSize),
                brush,
                pixelsPerDip);
            double bx = Math.Max(marginL, lineStartX - bulletGap);
            double by = curY + (lineBaseline > 0 ? Math.Max(0.0, lineBaseline - bFt.Baseline) : 0.0);
            dc.DrawText(bFt, new Point(bx, by));
        }

        private static void DrawParagraphHighlights(DrawingContext dc, BuiltParagraphItem item, double drawX, double curY)
        {
            bool isFullSingleLine = item.BgSpans.Count == 1 &&
                                    item.BgSpans[0].Start == 0 &&
                                    item.BgSpans[0].Length == item.TotalTextLen &&
                                    item.Ft.Height <= item.BaseFontSize * 1.85;
            if (isFullSingleLine)
            {
                double w = item.Ft.WidthIncludingTrailingWhitespace;
                if (w > 0.5)
                {
                    double bx = drawX;
                    if (item.WrappedByLimit && item.Ft.TextAlignment == TextAlignment.Center)
                        bx = drawX + (item.Ft.MaxTextWidth - w) * 0.5;
                    else if (item.WrappedByLimit && item.Ft.TextAlignment == TextAlignment.Right)
                        bx = drawX + (item.Ft.MaxTextWidth - w);

                    double bgY = curY;
                    double bgH = item.Ft.Height;
                    if (item.Ft.Extent > 0.5 && item.Ft.Extent < item.Ft.Height)
                    {
                        double inkBottom = curY + item.Ft.Height + item.Ft.OverhangAfter;
                        double inkTop = inkBottom - item.Ft.Extent;
                        bgY = Math.Max(curY - 0.5, inkTop - 1.0);
                        double clampedBottom = Math.Min(curY + item.Ft.Height + 0.5, inkBottom + 1.0);
                        if (clampedBottom > bgY)
                            bgH = clampedBottom - bgY;
                    }
                    dc.DrawRectangle(
                        RenderResourceCache.GetFrozenBrush(item.BgSpans[0].Color),
                        null,
                        new Rect(bx - 1.5, bgY, w + 3.0, Math.Max(0.5, bgH)));
                }
                return;
            }

            var origin = new Point(drawX, curY);
            for (int i = 0; i < item.BgSpans.Count; i++)
            {
                var span = item.BgSpans[i];
                var hlGeom = item.Ft.BuildHighlightGeometry(origin, span.Start, span.Length);
                if (hlGeom != null)
                {
                    if (!hlGeom.IsFrozen && hlGeom.CanFreeze)
                        hlGeom.Freeze();
                    dc.DrawGeometry(RenderResourceCache.GetFrozenBrush(span.Color), null, hlGeom);
                }
            }
        }

        private static RichSupSubParagraph BuildRichSupSubParagraph(
            EddxText txt,
            EddxParaStyle pStyle,
            double defaultFontSize,
            List<(int CharStyleIndex, string Text)> runs,
            string indFirstPrefix,
            ParaAlignKind align,
            bool enableWrap,
            double maxTextWidth,
            double pixelsPerDip,
            out bool wrappedByLimit)
        {
            var wordUnits = TokenizeSupSubWordUnits(txt, runs, indFirstPrefix, pixelsPerDip, out double singleLineW);

            wrappedByLimit = enableWrap || (maxTextWidth > 1.0 && singleLineW > maxTextWidth + 1.0);
            double wrapLimit = wrappedByLimit && maxTextWidth > 1.0 ? maxTextWidth : double.PositiveInfinity;

            var result = new RichSupSubParagraph
            {
                LayoutWidth = wrappedByLimit && maxTextWidth > 1.0 ? maxTextWidth : singleLineW
            };

            var curLine = new RichSupSubLine();
            for (int i = 0; i < wordUnits.Count; i++)
            {
                var u = wordUnits[i];
                if (u.IsNewline)
                {
                    FinalizeSupSubLine(curLine, result, pStyle, defaultFontSize);
                    curLine = new RichSupSubLine();
                    continue;
                }
                if (u.IsSpace && curLine.Fragments.Count == 0 && wrappedByLimit && result.Lines.Count > 0)
                {
                    continue;
                }
                if (!u.IsSpace && curLine.Fragments.Count > 0 && curLine.Width + u.Width > wrapLimit + 0.5)
                {
                    FinalizeSupSubLine(curLine, result, pStyle, defaultFontSize);
                    curLine = new RichSupSubLine();
                }

                for (int f = 0; f < u.Frags.Count; f++)
                {
                    curLine.Fragments.Add(u.Frags[f]);
                    curLine.Width += u.Frags[f].Width;
                }
            }

            if (curLine.Fragments.Count > 0 || result.Lines.Count == 0)
                FinalizeSupSubLine(curLine, result, pStyle, defaultFontSize);

            double alignBlockW = wrappedByLimit && maxTextWidth > 1.0 ? maxTextWidth : result.NaturalWidth;
            result.LayoutWidth = alignBlockW;
            for (int i = 0; i < result.Lines.Count; i++)
            {
                var line = result.Lines[i];
                if (align == ParaAlignKind.Right)
                    line.OffsetX = Math.Max(0.0, alignBlockW - line.TrimWidth);
                else if (align != ParaAlignKind.Left && align != ParaAlignKind.Justify)
                    line.OffsetX = Math.Max(0.0, (alignBlockW - line.TrimWidth) * 0.5);
                else
                    line.OffsetX = 0.0;
            }

            if (result.Lines.Count > 0)
            {
                result.FirstLineOffsetX = result.Lines[0].OffsetX;
                result.FirstLineBaseline = result.Lines[0].Baseline;
            }
            return result;
        }

        private static List<SupSubWordUnit> TokenizeSupSubWordUnits(
            EddxText txt,
            List<(int CharStyleIndex, string Text)> runs,
            string indFirstPrefix,
            double pixelsPerDip,
            out double singleLineWidth)
        {
            var wordUnits = new List<SupSubWordUnit>();
            List<RichSupSubFragment> curWord = null;
            double curWordW = 0.0;

            void FlushWord()
            {
                if (curWord != null && curWord.Count > 0)
                {
                    wordUnits.Add(new SupSubWordUnit(isNewline: false, isSpace: false, curWord, curWordW));
                    curWord = null;
                    curWordW = 0.0;
                }
            }

            if (!string.IsNullOrEmpty(indFirstPrefix))
            {
                var baseCs = GetCharStyle(txt, runs.Count > 0 ? runs[0].CharStyleIndex : 0);
                var f = CreateSupSubFragment(txt, indFirstPrefix, baseCs, isSpace: true, pixelsPerDip);
                wordUnits.Add(new SupSubWordUnit(isNewline: false, isSpace: true, new List<RichSupSubFragment> { f }, f.Width));
            }

            for (int r = 0; r < runs.Count; r++)
            {
                string rt = runs[r].Text ?? string.Empty;
                if (rt.Length == 0)
                    continue;
                var cs = GetCharStyle(txt, runs[r].CharStyleIndex);

                int idx = 0;
                while (idx < rt.Length)
                {
                    char c = rt[idx];
                    if (c == '\r')
                    {
                        idx++;
                        continue;
                    }
                    if (c == '\n')
                    {
                        FlushWord();
                        wordUnits.Add(new SupSubWordUnit(isNewline: true, isSpace: false, null, 0.0));
                        idx++;
                        continue;
                    }
                    if (c == ' ')
                    {
                        FlushWord();
                        int sStart = idx;
                        while (idx < rt.Length && rt[idx] == ' ')
                            idx++;
                        var f = CreateSupSubFragment(txt, rt.Substring(sStart, idx - sStart), cs, isSpace: true, pixelsPerDip);
                        wordUnits.Add(new SupSubWordUnit(isNewline: false, isSpace: true, new List<RichSupSubFragment> { f }, f.Width));
                        continue;
                    }

                    int wStart = idx;
                    while (idx < rt.Length && rt[idx] != ' ' && rt[idx] != '\n' && rt[idx] != '\r')
                        idx++;
                    var wf = CreateSupSubFragment(txt, rt.Substring(wStart, idx - wStart), cs, isSpace: false, pixelsPerDip);
                    if (curWord == null)
                        curWord = new List<RichSupSubFragment>();
                    curWord.Add(wf);
                    curWordW += wf.Width;
                }
            }
            FlushWord();

            singleLineWidth = 0.0;
            double curSegmentW = 0.0;
            for (int i = 0; i < wordUnits.Count; i++)
            {
                if (wordUnits[i].IsNewline)
                {
                    if (curSegmentW > singleLineWidth)
                        singleLineWidth = curSegmentW;
                    curSegmentW = 0.0;
                }
                else
                {
                    curSegmentW += wordUnits[i].Width;
                }
            }
            if (curSegmentW > singleLineWidth)
                singleLineWidth = curSegmentW;

            return wordUnits;
        }

        private static RichSupSubFragment CreateSupSubFragment(
            EddxText txt,
            string text,
            EddxCharStyle cs,
            bool isSpace,
            double pixelsPerDip)
        {
            double rawFs = ToSafeDipFontSize(cs.Size);
            bool isSupOrSub = cs.PosKind == CharPosKind.Superscript || cs.PosKind == CharPosKind.Subscript;
            double drawFs = isSupOrSub ? TextLayoutHelper.SafePositiveFontSize(rawFs * 0.65) : rawFs;

            var tf = CreateTypeface(cs);
            var brush = RenderResourceCache.GetFrozenBrush(ColorParser.ParseColor(cs.Color ?? txt.DefaultColor, Colors.Black));
            var ft = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                tf,
                drawFs,
                brush,
                numberSubstitution: null,
                textFormattingMode: TextFormattingMode.Ideal,
                pixelsPerDip: pixelsPerDip)
            {
                Trimming = TextTrimming.None
            };

            var decs = TextLayoutHelper.GetTextDecorations(cs.StyleFlags);
            if (decs != null)
                ft.SetTextDecorations(decs);

            Color? bgCol = null;
            if (!string.IsNullOrEmpty(cs.BkColor))
            {
                var parsedBg = ColorParser.ParseColor(cs.BkColor, Colors.Transparent);
                if (parsedBg.A > 0)
                    bgCol = parsedBg;
            }

            return new RichSupSubFragment
            {
                Ft = ft,
                Pos = cs.PosKind,
                UnscaledFontSize = rawFs,
                Width = ft.WidthIncludingTrailingWhitespace,
                IsWhitespace = isSpace,
                BgColor = bgCol
            };
        }

        private static void FinalizeSupSubLine(
            RichSupSubLine curLine,
            RichSupSubParagraph result,
            EddxParaStyle pStyle,
            double defaultFontSize)
        {
            double trimW = curLine.Width;
            for (int k = curLine.Fragments.Count - 1; k >= 0; k--)
            {
                if (curLine.Fragments[k].IsWhitespace)
                    trimW -= curLine.Fragments[k].Width;
                else
                    break;
            }
            curLine.TrimWidth = Math.Max(0.0, trimW);

            double refFs = defaultFontSize;
            double maxNormBaseline = 0.0;
            double maxNormHeight = 0.0;
            double maxAnyBaseline = 0.0;
            double maxAnyHeight = 0.0;
            bool hasSuper = false;
            bool hasSub = false;

            for (int i = 0; i < curLine.Fragments.Count; i++)
            {
                var f = curLine.Fragments[i];
                if (f.UnscaledFontSize > refFs)
                    refFs = f.UnscaledFontSize;
                if (f.Ft.Baseline > maxAnyBaseline)
                    maxAnyBaseline = f.Ft.Baseline;
                if (f.Ft.Height > maxAnyHeight)
                    maxAnyHeight = f.Ft.Height;

                if (f.Pos == CharPosKind.Normal)
                {
                    if (f.Ft.Baseline > maxNormBaseline)
                        maxNormBaseline = f.Ft.Baseline;
                    if (f.Ft.Height > maxNormHeight)
                        maxNormHeight = f.Ft.Height;
                }
                else if (f.Pos == CharPosKind.Superscript)
                {
                    hasSuper = true;
                }
                else if (f.Pos == CharPosKind.Subscript)
                {
                    hasSub = true;
                }
            }

            double baseH = maxNormHeight > 0.5 ? maxNormHeight : (maxAnyHeight > 0.5 ? maxAnyHeight : defaultFontSize * 1.2);
            double baseBl = maxNormBaseline > 0.5 ? maxNormBaseline : (maxAnyBaseline > 0.5 ? maxAnyBaseline : defaultFontSize * 0.92);
            double topExtra = hasSuper ? refFs * 0.14 : 0.0;
            double botExtra = hasSub ? refFs * 0.18 : 0.0;

            double lineH = baseH + topExtra + botExtra;
            double spLine = TextLayoutHelper.SafeNum(pStyle.SpLine, 100.0);
            if (spLine < -0.5)
                lineH = Math.Max(lineH, Math.Abs(spLine) * TextLayoutHelper.PointsToDipFactor);
            else if (spLine > 10 && Math.Abs(spLine - 100) > 1)
                lineH = Math.Max(lineH, defaultFontSize * (spLine / 100.0) * 1.2);

            curLine.RefFontSize = refFs;
            curLine.Baseline = baseBl + topExtra;
            curLine.LineHeight = lineH;
            result.Lines.Add(curLine);
            if (curLine.TrimWidth > result.NaturalWidth)
                result.NaturalWidth = curLine.TrimWidth;
            result.TotalHeight += lineH;
        }

        private static void DrawRichSupSubParagraph(DrawingContext dc, RichSupSubParagraph rich, double originX, double originY)
        {
            double y = originY;
            for (int i = 0; i < rich.Lines.Count; i++)
            {
                var line = rich.Lines[i];
                double x = originX + line.OffsetX;
                for (int j = 0; j < line.Fragments.Count; j++)
                {
                    var f = line.Fragments[j];
                    double yShift = 0.0;
                    if (f.Pos == CharPosKind.Superscript)
                        yShift = -0.36 * line.RefFontSize;
                    else if (f.Pos == CharPosKind.Subscript)
                        yShift = 0.20 * line.RefFontSize;

                    double fy = y + (line.Baseline - f.Ft.Baseline) + yShift;
                    if (f.BgColor.HasValue && f.Width > 0.5)
                    {
                        dc.DrawRectangle(
                            RenderResourceCache.GetFrozenBrush(f.BgColor.Value),
                            null,
                            new Rect(x, fy, f.Width, Math.Max(0.5, f.Ft.Height)));
                    }
                    dc.DrawText(f.Ft, new Point(x, fy));
                    x += f.Width;
                }
                y += line.LineHeight;
            }
        }

        private static List<(int CharStyleIndex, string Text)> ExpandParagraphRuns(
            List<EddxTextRun> runs,
            double tabStop,
            double spaceW,
            double defaultFontSize,
            bool applyHangulJoin,
            int maxHangulRun,
            out bool anyHangulJoinInserted)
        {
            anyHangulJoinInserted = false;
            var result = new List<(int CharStyleIndex, string Text)>(runs.Count);
            char prevChar = '\0';
            double colX = 0.0;

            for (int r = 0; r < runs.Count; r++)
            {
                var run = runs[r];
                if (run == null)
                    continue;

                string rt = run.Text ?? string.Empty;
                if (rt.IndexOf('\t') >= 0)
                {
                    var sb = new StringBuilder(rt.Length + 16);
                    for (int i = 0; i < rt.Length; i++)
                    {
                        char c = rt[i];
                        if (c == '\t')
                        {
                            double nextTab = (Math.Floor(colX / tabStop) + 1.0) * tabStop;
                            double delta = Math.Max(spaceW, nextTab - colX);
                            int spaces = Math.Max(1, Math.Min(32, (int)Math.Round(delta / spaceW)));
                            if (spaces > 1)
                                sb.Append('\u00A0', spaces - 1);
                            sb.Append(' ');
                            colX = nextTab;
                        }
                        else if (c == '\n' || c == '\r')
                        {
                            sb.Append(c);
                            colX = 0.0;
                        }
                        else
                        {
                            sb.Append(c);
                            colX += (c >= 0x1100) ? (defaultFontSize * 0.92) : (defaultFontSize * 0.52);
                        }
                    }
                    rt = sb.ToString();
                }
                else
                {
                    for (int i = 0; i < rt.Length; i++)
                    {
                        char c = rt[i];
                        if (c == '\n' || c == '\r')
                            colX = 0.0;
                        else
                            colX += (c >= 0x1100) ? (defaultFontSize * 0.92) : (defaultFontSize * 0.52);
                    }
                }

                if (applyHangulJoin && rt.Length > 0)
                {
                    string joined = TextLayoutHelper.PreserveHangulWords(rt, ref prevChar, maxHangulRun);
                    if (!string.Equals(joined, rt, StringComparison.Ordinal))
                        anyHangulJoinInserted = true;
                    rt = joined;
                }
                else if (rt.Length > 0)
                {
                    prevChar = rt[rt.Length - 1];
                }

                result.Add((run.CharStyleIndex, rt));
            }

            return result;
        }

        private static (FormattedText Ft, List<(int Start, int Length, Color Color)> BgSpans, int TotalLen) BuildParagraphFormattedText(
            EddxText txt,
            EddxParaStyle pStyle,
            EddxCharStyle baseCs,
            int firstCharIdx,
            Typeface defaultTypeface,
            double defaultFontSize,
            Brush defaultBrush,
            List<(int CharStyleIndex, string Text)> runs,
            string indFirstPrefix,
            ParaAlignKind align,
            bool enableWrap,
            double maxTextWidth,
            double pixelsPerDip,
            (FormattedText Ft, List<(int Start, int Length, Color Color)> BgSpans, int TotalLen)? reusableNoWrapIdeal = null)
        {
            string bodyStr = JoinRunTexts(runs);
            string fullStr = string.IsNullOrEmpty(indFirstPrefix) ? bodyStr : (indFirstPrefix + bodyStr);
            double effectiveMaxW = Math.Max(1.0, TextLayoutHelper.SafeNum(maxTextWidth, 1.0));
            TextAlignment mappedAlign = MapTextAlignment(align);

            bool checkDisplayBreaks = enableWrap &&
                                      !string.IsNullOrEmpty(bodyStr) &&
                                      bodyStr.IndexOf('\n') < 0 &&
                                      bodyStr.Length > 1;

            if (!checkDisplayBreaks)
            {
                return AcquireIdealFormattedText(
                    reusableNoWrapIdeal,
                    fullStr,
                    defaultTypeface,
                    defaultFontSize,
                    defaultBrush,
                    txt,
                    pStyle,
                    baseCs,
                    firstCharIdx,
                    runs,
                    indFirstPrefix.Length,
                    align,
                    enableWrap,
                    effectiveMaxW,
                    mappedAlign,
                    pixelsPerDip);
            }

            var breakKey = BuildDisplayBreakCacheKey(
                fullStr,
                indFirstPrefix.Length,
                txt,
                pStyle,
                baseCs,
                firstCharIdx,
                runs,
                defaultFontSize,
                align,
                effectiveMaxW,
                pixelsPerDip);

            if (DisplayBreakCache.TryGetValue(breakKey, out DisplayBreakCacheValue cachedDecision))
            {
                if (cachedDecision.Outcome == DisplayBreakOutcome.KeepOriginal)
                {
                    return AcquireIdealFormattedText(
                        reusableNoWrapIdeal,
                        fullStr,
                        defaultTypeface,
                        defaultFontSize,
                        defaultBrush,
                        txt,
                        pStyle,
                        baseCs,
                        firstCharIdx,
                        runs,
                        indFirstPrefix.Length,
                        align,
                        enableWrap: true,
                        effectiveMaxW,
                        mappedAlign,
                        pixelsPerDip);
                }

                var cachedBrokenRuns = InsertDisplayLineBreaks(runs, indFirstPrefix.Length, cachedDecision.DispLines);
                if (cachedBrokenRuns != null)
                {
                    string cachedBrokenBody = JoinRunTexts(cachedBrokenRuns);
                    string cachedBrokenFull = string.IsNullOrEmpty(indFirstPrefix)
                        ? cachedBrokenBody
                        : (indFirstPrefix + cachedBrokenBody);

                    if (cachedDecision.Outcome == DisplayBreakOutcome.BreakAndWrap)
                    {
                        var wrappedFt = CreateStyledFormattedText(
                            cachedBrokenFull,
                            defaultTypeface,
                            defaultFontSize,
                            defaultBrush,
                            txt,
                            pStyle,
                            baseCs,
                            firstCharIdx,
                            cachedBrokenRuns,
                            indFirstPrefix.Length,
                            align,
                            enableWrap: true,
                            maxTextWidth: maxTextWidth,
                            formattingMode: TextFormattingMode.Ideal,
                            pixelsPerDip: pixelsPerDip,
                            out var wrappedBgSpans,
                            out int wrappedOffset);
                        return (wrappedFt, wrappedBgSpans, wrappedOffset);
                    }

                    var noWrapCachedFt = CreateStyledFormattedText(
                        cachedBrokenFull,
                        defaultTypeface,
                        defaultFontSize,
                        defaultBrush,
                        txt,
                        pStyle,
                        baseCs,
                        firstCharIdx,
                        cachedBrokenRuns,
                        indFirstPrefix.Length,
                        align,
                        enableWrap: false,
                        maxTextWidth: maxTextWidth,
                        formattingMode: TextFormattingMode.Ideal,
                        pixelsPerDip: pixelsPerDip,
                        out var noWrapCachedBgSpans,
                        out int noWrapCachedOffset);
                    noWrapCachedFt.MaxTextWidth = Math.Max(effectiveMaxW, noWrapCachedFt.WidthIncludingTrailingWhitespace + 0.5);
                    noWrapCachedFt.TextAlignment = mappedAlign;
                    return (noWrapCachedFt, noWrapCachedBgSpans, noWrapCachedOffset);
                }
            }

            var initial = AcquireIdealFormattedText(
                reusableNoWrapIdeal,
                fullStr,
                defaultTypeface,
                defaultFontSize,
                defaultBrush,
                txt,
                pStyle,
                baseCs,
                firstCharIdx,
                runs,
                indFirstPrefix.Length,
                align,
                enableWrap: true,
                effectiveMaxW,
                mappedAlign,
                pixelsPerDip);

            var ft = initial.Ft;
            var bgSpans = initial.BgSpans;
            int offset = initial.TotalLen;

            // Keep Ideal + real DPI glyphs for razor-sharp vector quality, but adopt
            // 96 DPI Display line breaks whenever Display wraps differently (matches EdrawMax/Qt).
            var dispFt = CreateStyledFormattedText(
                fullStr,
                defaultTypeface,
                defaultFontSize,
                defaultBrush,
                txt,
                pStyle,
                baseCs,
                firstCharIdx,
                runs,
                indFirstPrefix.Length,
                align,
                enableWrap: true,
                maxTextWidth: maxTextWidth,
                formattingMode: TextFormattingMode.Display,
                pixelsPerDip: DocumentLayoutPixelsPerDip,
                out _,
                out _);

            var dispLines = ExtractFormattedTextLines(dispFt);
            // InsertDisplayLineBreaks requires dispLines.Count > 1; skip Ideal line extraction when Display did not wrap.
            if (dispLines.Count <= 1)
            {
                DisplayBreakCache.Set(breakKey, new DisplayBreakCacheValue(DisplayBreakOutcome.KeepOriginal, null));
                return (ft, bgSpans, offset);
            }

            var idealLines = ExtractFormattedTextLines(ft);
            if (AreLineBreakListsEqual(dispLines, idealLines))
            {
                DisplayBreakCache.Set(breakKey, new DisplayBreakCacheValue(DisplayBreakOutcome.KeepOriginal, null));
                return (ft, bgSpans, offset);
            }

            var brokenRuns = InsertDisplayLineBreaks(runs, indFirstPrefix.Length, dispLines);
            if (brokenRuns == null)
            {
                DisplayBreakCache.Set(breakKey, new DisplayBreakCacheValue(DisplayBreakOutcome.KeepOriginal, null));
                return (ft, bgSpans, offset);
            }

            string brokenBody = JoinRunTexts(brokenRuns);
            string brokenFull = string.IsNullOrEmpty(indFirstPrefix) ? brokenBody : (indFirstPrefix + brokenBody);
            var adjustedFt = CreateStyledFormattedText(
                brokenFull,
                defaultTypeface,
                defaultFontSize,
                defaultBrush,
                txt,
                pStyle,
                baseCs,
                firstCharIdx,
                brokenRuns,
                indFirstPrefix.Length,
                align,
                enableWrap: true,
                maxTextWidth: maxTextWidth,
                formattingMode: TextFormattingMode.Ideal,
                pixelsPerDip: pixelsPerDip,
                out var brokenBgSpans,
                out int brokenOffset);

            var adjustedLines = ExtractFormattedTextLines(adjustedFt);
            if (adjustedLines.Count == dispLines.Count)
            {
                DisplayBreakCache.Set(breakKey, new DisplayBreakCacheValue(DisplayBreakOutcome.BreakAndWrap, dispLines.ToArray()));
                return (adjustedFt, brokenBgSpans, brokenOffset);
            }

            // A single Display-fitted line slightly exceeded maxTextWidth in Ideal:
            // disable re-wrapping on adjustedFt in-place so explicit Display breaks are preserved verbatim.
            adjustedFt.TextAlignment = TextAlignment.Left;
            adjustedFt.MaxTextWidth = 0.0;
            double naturalBrokenW = adjustedFt.WidthIncludingTrailingWhitespace;
            adjustedFt.MaxTextWidth = Math.Max(effectiveMaxW, naturalBrokenW + 0.5);
            adjustedFt.TextAlignment = mappedAlign;

            DisplayBreakCache.Set(breakKey, new DisplayBreakCacheValue(DisplayBreakOutcome.BreakNoWrap, dispLines.ToArray()));
            return (adjustedFt, brokenBgSpans, brokenOffset);
        }

        private static (FormattedText Ft, List<(int Start, int Length, Color Color)> BgSpans, int TotalLen) AcquireIdealFormattedText(
            (FormattedText Ft, List<(int Start, int Length, Color Color)> BgSpans, int TotalLen)? reusableNoWrapIdeal,
            string fullStr,
            Typeface defaultTypeface,
            double defaultFontSize,
            Brush defaultBrush,
            EddxText txt,
            EddxParaStyle pStyle,
            EddxCharStyle baseCs,
            int firstCharIdx,
            List<(int CharStyleIndex, string Text)> runs,
            int initialOffset,
            ParaAlignKind align,
            bool enableWrap,
            double effectiveMaxW,
            TextAlignment mappedAlign,
            double pixelsPerDip)
        {
            if (reusableNoWrapIdeal.HasValue && reusableNoWrapIdeal.Value.Ft != null)
            {
                var reused = reusableNoWrapIdeal.Value;
                if (enableWrap)
                {
                    reused.Ft.MaxTextWidth = effectiveMaxW;
                    reused.Ft.TextAlignment = mappedAlign;
                }
                return reused;
            }

            var ft = CreateStyledFormattedText(
                fullStr,
                defaultTypeface,
                defaultFontSize,
                defaultBrush,
                txt,
                pStyle,
                baseCs,
                firstCharIdx,
                runs,
                initialOffset,
                align,
                enableWrap,
                effectiveMaxW,
                TextFormattingMode.Ideal,
                pixelsPerDip,
                out List<(int Start, int Length, Color Color)> bgSpans,
                out int offset);
            return (ft, bgSpans, offset);
        }

        private static TextAlignment MapTextAlignment(ParaAlignKind align)
        {
            switch (align)
            {
                case ParaAlignKind.Left:
                    return TextAlignment.Left;
                case ParaAlignKind.Right:
                    return TextAlignment.Right;
                case ParaAlignKind.Justify:
                    return TextAlignment.Justify;
                default:
                    return TextAlignment.Center;
            }
        }

        private static double ComputeEffectiveLineHeight(EddxParaStyle pStyle, double defaultFontSize)
        {
            double spLine = TextLayoutHelper.SafeNum(pStyle.SpLine, 100.0);
            if (spLine < -0.5)
            {
                return Math.Max(1.0, Math.Min(2000.0, Math.Abs(spLine) * TextLayoutHelper.PointsToDipFactor));
            }

            if (spLine > 10 && Math.Abs(spLine - 100) > 1)
            {
                return Math.Max(1.0, Math.Min(2000.0, defaultFontSize * (spLine / 100.0) * 1.2));
            }

            return 0.0;
        }

        private static DisplayBreakCacheKey BuildDisplayBreakCacheKey(
            string fullStr,
            int prefixLen,
            EddxText txt,
            EddxParaStyle pStyle,
            EddxCharStyle baseCs,
            int firstCharIdx,
            List<(int CharStyleIndex, string Text)> runs,
            double defaultFontSize,
            ParaAlignKind align,
            double effectiveMaxW,
            double pixelsPerDip)
        {
            string baseFamily = string.IsNullOrWhiteSpace(baseCs.Family) ? string.Empty : baseCs.Family.Trim();
            double safeBaseSize = TextLayoutHelper.SafePositiveFontSize(defaultFontSize);
            byte baseStyleMask = (byte)(
                ((baseCs.StyleFlags & CharStyleFlags.Bold) != 0 ? 1 : 0) |
                ((baseCs.StyleFlags & CharStyleFlags.Italic) != 0 ? 2 : 0));
            double effectiveLineHeight = ComputeEffectiveLineHeight(pStyle, defaultFontSize);

            List<RunStyleSpanKey> spanList = null;
            int offset = prefixLen;
            for (int i = 0; i < runs.Count; i++)
            {
                int len = runs[i].Text?.Length ?? 0;
                if (len == 0)
                    continue;

                bool sameAsBase = runs[i].CharStyleIndex == firstCharIdx;
                var cs = sameAsBase ? baseCs : GetCharStyle(txt, runs[i].CharStyleIndex);
                byte decMask = (byte)(
                    ((cs.StyleFlags & CharStyleFlags.Underline) != 0 ? 4 : 0) |
                    ((cs.StyleFlags & CharStyleFlags.Strikethrough) != 0 ? 8 : 0));

                if (!sameAsBase || decMask != 0)
                {
                    if (spanList == null)
                        spanList = new List<RunStyleSpanKey>();

                    string fam = sameAsBase
                        ? baseFamily
                        : (string.IsNullOrWhiteSpace(cs.Family) ? string.Empty : cs.Family.Trim());
                    double sz = sameAsBase ? safeBaseSize : ToSafeDipFontSize(cs.Size);
                    byte mask = (byte)(
                        (((cs.StyleFlags & CharStyleFlags.Bold) != 0) ? 1 : 0) |
                        (((cs.StyleFlags & CharStyleFlags.Italic) != 0) ? 2 : 0) |
                        decMask);

                    spanList.Add(new RunStyleSpanKey(offset, len, fam, sz, mask));
                }

                offset += len;
            }

            return new DisplayBreakCacheKey(
                CultureInfo.CurrentUICulture.Name,
                fullStr,
                prefixLen,
                align,
                effectiveMaxW,
                effectiveLineHeight,
                pixelsPerDip,
                baseFamily,
                safeBaseSize,
                baseStyleMask,
                spanList != null ? spanList.ToArray() : null);
        }

        private static string JoinRunTexts(List<(int CharStyleIndex, string Text)> runs)
        {
            if (runs.Count == 0)
                return string.Empty;
            if (runs.Count == 1)
                return runs[0].Text ?? string.Empty;

            int cap = 0;
            for (int i = 0; i < runs.Count; i++)
                cap += runs[i].Text?.Length ?? 0;
            var sb = new StringBuilder(cap);
            for (int i = 0; i < runs.Count; i++)
                sb.Append(runs[i].Text);
            return sb.ToString();
        }

        private static FormattedText CreateStyledFormattedText(
            string fullStr,
            Typeface defaultTypeface,
            double defaultFontSize,
            Brush defaultBrush,
            EddxText txt,
            EddxParaStyle pStyle,
            EddxCharStyle baseCs,
            int firstCharIdx,
            List<(int CharStyleIndex, string Text)> runs,
            int initialOffset,
            ParaAlignKind align,
            bool enableWrap,
            double maxTextWidth,
            TextFormattingMode formattingMode,
            double pixelsPerDip,
            out List<(int Start, int Length, Color Color)> bgSpans,
            out int offset)
        {
            var ft = new FormattedText(
                string.IsNullOrEmpty(fullStr) ? " " : fullStr,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                defaultTypeface,
                TextLayoutHelper.SafePositiveFontSize(defaultFontSize),
                defaultBrush,
                numberSubstitution: null,
                textFormattingMode: formattingMode,
                pixelsPerDip: pixelsPerDip)
            {
                Trimming = TextTrimming.None
            };

            offset = initialOffset;
            bgSpans = null;
            for (int i = 0; i < runs.Count; i++)
            {
                var run = runs[i];
                int len = run.Text?.Length ?? 0;
                if (len == 0)
                    continue;

                bool sameAsBase = run.CharStyleIndex == firstCharIdx;
                var cs = sameAsBase ? baseCs : GetCharStyle(txt, run.CharStyleIndex);

                if (!string.IsNullOrEmpty(cs.BkColor))
                {
                    var bkCol = ColorParser.ParseColor(cs.BkColor, Colors.Transparent);
                    if (bkCol.A > 0)
                    {
                        if (bgSpans == null)
                            bgSpans = new List<(int Start, int Length, Color Color)>();
                        if (bgSpans.Count > 0)
                        {
                            var prev = bgSpans[bgSpans.Count - 1];
                            if (prev.Start + prev.Length == offset && prev.Color == bkCol)
                                bgSpans[bgSpans.Count - 1] = (prev.Start, prev.Length + len, prev.Color);
                            else
                                bgSpans.Add((offset, len, bkCol));
                        }
                        else
                        {
                            bgSpans.Add((offset, len, bkCol));
                        }
                    }
                }

                if (!sameAsBase)
                {
                    ft.SetFontFamily(RenderResourceCache.GetFontFamily(cs.Family), offset, len);
                    ft.SetFontSize(ToSafeDipFontSize(cs.Size), offset, len);
                    ft.SetFontWeight((cs.StyleFlags & CharStyleFlags.Bold) != 0 ? FontWeights.Bold : FontWeights.Normal, offset, len);
                    ft.SetFontStyle((cs.StyleFlags & CharStyleFlags.Italic) != 0 ? FontStyles.Italic : FontStyles.Normal, offset, len);
                    ft.SetForegroundBrush(
                        RenderResourceCache.GetFrozenBrush(ColorParser.ParseColor(cs.Color ?? txt.DefaultColor, Colors.Black)),
                        offset,
                        len);
                }

                var decs = TextLayoutHelper.GetTextDecorations(cs.StyleFlags);
                if (decs != null)
                    ft.SetTextDecorations(decs, offset, len);

                offset += len;
            }

            if (enableWrap)
            {
                ft.MaxTextWidth = Math.Max(1.0, TextLayoutHelper.SafeNum(maxTextWidth, 1.0));
                ft.TextAlignment = MapTextAlignment(align);
            }
            else
            {
                ft.TextAlignment = TextAlignment.Left;
            }

            double effectiveLineHeight = ComputeEffectiveLineHeight(pStyle, defaultFontSize);
            if (effectiveLineHeight > 0.0)
            {
                ft.LineHeight = effectiveLineHeight;
            }

            return ft;
        }

        private static List<string> ExtractFormattedTextLines(FormattedText ft)
        {
            var lines = new List<string>();
            if (ft == null)
                return lines;

            var dg = new DrawingGroup();
            using (var tempDc = dg.Open())
                tempDc.DrawText(ft, new Point(0, 0));

            double curY = double.NaN;
            StringBuilder curLine = null;
            CollectLineTextRecursive(dg, ref curY, ref curLine, lines);
            if (curLine != null)
                lines.Add(curLine.ToString());
            return lines;
        }

        private static void CollectLineTextRecursive(
            Drawing drawing,
            ref double curY,
            ref StringBuilder curLine,
            List<string> lines)
        {
            if (drawing is GlyphRunDrawing grd && grd.GlyphRun != null && grd.GlyphRun.Characters != null)
            {
                double y = grd.GlyphRun.BaselineOrigin.Y;
                if (curLine == null || double.IsNaN(curY) || Math.Abs(y - curY) > 1.5)
                {
                    if (curLine != null)
                        lines.Add(curLine.ToString());
                    curLine = new StringBuilder();
                    curY = y;
                }

                var chars = grd.GlyphRun.Characters;
                for (int i = 0; i < chars.Count; i++)
                {
                    char c = chars[i];
                    if (c != '\u2060' && c != '\r' && c != '\n')
                        curLine.Append(c);
                }
            }
            else if (drawing is DrawingGroup dg)
            {
                for (int i = 0; i < dg.Children.Count; i++)
                    CollectLineTextRecursive(dg.Children[i], ref curY, ref curLine, lines);
            }
        }

        private static bool AreLineBreakListsEqual(List<string> a, List<string> b)
        {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private static List<(int CharStyleIndex, string Text)> InsertDisplayLineBreaks(
            List<(int CharStyleIndex, string Text)> runs,
            int prefixLen,
            IReadOnlyList<string> dispLines)
        {
            if (runs == null || runs.Count == 0 || dispLines == null || dispLines.Count <= 1)
                return null;

            // Compute cumulative visible-char break positions (excluding prefix and '\u2060').
            var breakTargets = new List<int>(dispLines.Count - 1);
            int totalVisible = 0;
            for (int i = 0; i < dispLines.Count - 1; i++)
            {
                totalVisible += dispLines[i].Length;
                if (totalVisible > prefixLen)
                    breakTargets.Add(totalVisible - prefixLen);
            }
            if (breakTargets.Count == 0)
                return null;

            var result = new List<(int CharStyleIndex, string Text)>(runs.Count + breakTargets.Count);
            int targetIdx = 0;
            int seenVisible = 0;
            var buf = new StringBuilder();

            for (int r = 0; r < runs.Count; r++)
            {
                string rt = runs[r].Text ?? string.Empty;
                int styleIdx = runs[r].CharStyleIndex;
                buf.Clear();

                for (int i = 0; i < rt.Length; i++)
                {
                    char c = rt[i];
                    if (c == '\u2060')
                    {
                        if (targetIdx >= breakTargets.Count || seenVisible != breakTargets[targetIdx])
                            buf.Append(c);
                        continue;
                    }

                    if (targetIdx < breakTargets.Count && seenVisible == breakTargets[targetIdx])
                    {
                        if (buf.Length > 0)
                        {
                            result.Add((styleIdx, buf.ToString()));
                            buf.Clear();
                        }
                        result.Add((styleIdx, "\n"));
                        targetIdx++;
                    }

                    buf.Append(c);
                    seenVisible++;
                }

                if (buf.Length > 0)
                    result.Add((styleIdx, buf.ToString()));
            }

            return targetIdx == breakTargets.Count ? result : null;
        }

        private static double ToSafeDipFontSize(double ptSize)
        {
            if (double.IsNaN(ptSize) || double.IsInfinity(ptSize) || ptSize <= 0.0)
                return TextLayoutHelper.SafePositiveFontSize(10.0 * TextLayoutHelper.PointsToDipFactor);
            return TextLayoutHelper.SafePositiveFontSize(ptSize * TextLayoutHelper.PointsToDipFactor);
        }

        private static EddxParaStyle ResolveParaStyle(EddxText txt, int idx)
        {
            if (txt.ParaStyles.TryGetValue(idx, out var ps) && ps != null)
                return ps;
            foreach (var kv in txt.ParaStyles)
            {
                if (kv.Value != null)
                    return kv.Value;
            }
            return new EddxParaStyle();
        }

        private static EddxCharStyle GetCharStyle(EddxText txt, int idx)
        {
            if (txt.CharStyles.TryGetValue(idx, out var cs) && cs != null)
                return cs;
            if (txt.CharStyles.TryGetValue(0, out var cs0) && cs0 != null)
                return cs0;
            foreach (var kv in txt.CharStyles)
            {
                if (kv.Value != null)
                    return kv.Value;
            }
            return new EddxCharStyle { Color = txt.DefaultColor ?? "#ff000000" };
        }

        private static Typeface CreateTypeface(EddxCharStyle cs)
        {
            var weight = (cs.StyleFlags & CharStyleFlags.Bold) != 0 ? FontWeights.Bold : FontWeights.Normal;
            var style = (cs.StyleFlags & CharStyleFlags.Italic) != 0 ? FontStyles.Italic : FontStyles.Normal;
            return RenderResourceCache.GetTypeface(cs.Family, style, weight);
        }

        private enum DisplayBreakOutcome : byte
        {
            KeepOriginal = 0,
            BreakAndWrap = 1,
            BreakNoWrap = 2
        }

        private readonly struct DisplayBreakCacheValue
        {
            public DisplayBreakCacheValue(DisplayBreakOutcome outcome, string[] dispLines)
            {
                Outcome = outcome;
                DispLines = dispLines;
            }

            public DisplayBreakOutcome Outcome { get; }
            public string[] DispLines { get; }
        }

        private readonly struct RunStyleSpanKey : IEquatable<RunStyleSpanKey>
        {
            public RunStyleSpanKey(int offset, int length, string family, double fontSize, byte styleMask)
            {
                Offset = offset;
                Length = length;
                Family = family ?? string.Empty;
                FontSize = fontSize == 0.0 ? 0.0 : fontSize;
                StyleMask = styleMask;
            }

            public int Offset { get; }
            public int Length { get; }
            public string Family { get; }
            public double FontSize { get; }
            public byte StyleMask { get; }

            public bool Equals(RunStyleSpanKey other)
            {
                return Offset == other.Offset &&
                       Length == other.Length &&
                       StyleMask == other.StyleMask &&
                       FontSize.Equals(other.FontSize) &&
                       string.Equals(Family, other.Family, StringComparison.OrdinalIgnoreCase);
            }

            public override bool Equals(object obj) => obj is RunStyleSpanKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Offset;
                    h = (h * 397) ^ Length;
                    h = (h * 397) ^ StyleMask;
                    h = (h * 397) ^ FontSize.GetHashCode();
                    h = (h * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(Family);
                    return h;
                }
            }
        }

        private readonly struct DisplayBreakCacheKey : IEquatable<DisplayBreakCacheKey>
        {
            private readonly int _hashCode;

            public DisplayBreakCacheKey(
                string cultureName,
                string fullText,
                int prefixLen,
                ParaAlignKind align,
                double maxTextWidth,
                double lineHeight,
                double pixelsPerDip,
                string baseFamily,
                double baseFontSize,
                byte baseStyleMask,
                RunStyleSpanKey[] spanStyles)
            {
                CultureName = cultureName ?? string.Empty;
                FullText = fullText ?? string.Empty;
                PrefixLen = prefixLen;
                Align = align;
                MaxTextWidth = maxTextWidth == 0.0 ? 0.0 : maxTextWidth;
                LineHeight = lineHeight == 0.0 ? 0.0 : lineHeight;
                PixelsPerDip = pixelsPerDip == 0.0 ? 0.0 : pixelsPerDip;
                BaseFamily = baseFamily ?? string.Empty;
                BaseFontSize = baseFontSize == 0.0 ? 0.0 : baseFontSize;
                BaseStyleMask = baseStyleMask;
                SpanStyles = spanStyles;

                unchecked
                {
                    int h = StringComparer.Ordinal.GetHashCode(CultureName);
                    h = (h * 397) ^ StringComparer.Ordinal.GetHashCode(FullText);
                    h = (h * 397) ^ PrefixLen;
                    h = (h * 397) ^ (int)Align;
                    h = (h * 397) ^ MaxTextWidth.GetHashCode();
                    h = (h * 397) ^ LineHeight.GetHashCode();
                    h = (h * 397) ^ PixelsPerDip.GetHashCode();
                    h = (h * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(BaseFamily);
                    h = (h * 397) ^ BaseFontSize.GetHashCode();
                    h = (h * 397) ^ BaseStyleMask;
                    if (spanStyles != null)
                    {
                        h = (h * 397) ^ spanStyles.Length;
                        for (int i = 0; i < spanStyles.Length; i++)
                        {
                            h = (h * 397) ^ spanStyles[i].GetHashCode();
                        }
                    }
                    _hashCode = h;
                }
            }

            public string CultureName { get; }
            public string FullText { get; }
            public int PrefixLen { get; }
            public ParaAlignKind Align { get; }
            public double MaxTextWidth { get; }
            public double LineHeight { get; }
            public double PixelsPerDip { get; }
            public string BaseFamily { get; }
            public double BaseFontSize { get; }
            public byte BaseStyleMask { get; }
            public RunStyleSpanKey[] SpanStyles { get; }

            public bool Equals(DisplayBreakCacheKey other)
            {
                if (_hashCode != other._hashCode ||
                    PrefixLen != other.PrefixLen ||
                    Align != other.Align ||
                    BaseStyleMask != other.BaseStyleMask ||
                    !MaxTextWidth.Equals(other.MaxTextWidth) ||
                    !LineHeight.Equals(other.LineHeight) ||
                    !PixelsPerDip.Equals(other.PixelsPerDip) ||
                    !BaseFontSize.Equals(other.BaseFontSize) ||
                    !string.Equals(CultureName, other.CultureName, StringComparison.Ordinal) ||
                    !string.Equals(FullText, other.FullText, StringComparison.Ordinal) ||
                    !string.Equals(BaseFamily, other.BaseFamily, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                int aLen = SpanStyles?.Length ?? 0;
                int bLen = other.SpanStyles?.Length ?? 0;
                if (aLen != bLen)
                    return false;

                for (int i = 0; i < aLen; i++)
                {
                    if (!SpanStyles[i].Equals(other.SpanStyles[i]))
                        return false;
                }

                return true;
            }

            public override bool Equals(object obj) => obj is DisplayBreakCacheKey other && Equals(other);

            public override int GetHashCode() => _hashCode;
        }
    }
}
