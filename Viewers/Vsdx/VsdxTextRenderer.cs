using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Rendering;
using EddxViewer.Shared;

namespace EddxViewer.Viewers.Vsdx
{
    internal readonly struct FormattedParagraphItem
    {
        public FormattedParagraphItem(
            FormattedText ft,
            int align,
            double indLeft,
            double spBefore,
            double spAfter,
            FormattedText bulletFt = null,
            double bulletX = 0.0)
        {
            Ft = ft;
            Align = align;
            IndLeft = indLeft;
            SpBefore = spBefore;
            SpAfter = spAfter;
            BulletFt = bulletFt;
            BulletX = bulletX;
        }

        public FormattedText Ft { get; }
        public int Align { get; }
        public double IndLeft { get; }
        public double SpBefore { get; }
        public double SpAfter { get; }
        public FormattedText BulletFt { get; }
        public double BulletX { get; }
    }

    internal sealed class PreparedTextLayout
    {
        public Matrix Transform { get; set; }
        public Color? BackgroundColor { get; set; }
        public bool Is1D { get; set; }
        public double BoxWDip { get; set; }
        public double MarginL { get; set; }
        public double MarginR { get; set; }
        public double StartY { get; set; }
        public List<FormattedParagraphItem> Built { get; set; }
    }

    internal static class VsdxTextRenderer
    {
        private const double DefaultFontSizeDip = 10.0 * VsdxWpfRenderer.DipPerInch / 72.0;
        private const double MinFontSizeDip = 0.5;
        private const double MaxFontSizeDip = 1000.0;

        private static readonly TextDecorationCollection FrozenUnderline = CreateFrozenDecorations(underline: true, strikethrough: false);
        private static readonly TextDecorationCollection FrozenStrikethrough = CreateFrozenDecorations(underline: false, strikethrough: true);
        private static readonly TextDecorationCollection FrozenUnderlineAndStrike = CreateFrozenDecorations(underline: true, strikethrough: true);

        private readonly struct TextBlockMetrics
        {
            public TextBlockMetrics(
                Matrix transform,
                double boxWDip,
                double boxHDip,
                double marginL,
                double marginR,
                double marginT,
                double marginB,
                int verticalAlign,
                bool is1D)
            {
                Transform = transform;
                BoxWDip = boxWDip;
                BoxHDip = boxHDip;
                MarginL = marginL;
                MarginR = marginR;
                MarginT = marginT;
                MarginB = marginB;
                VerticalAlign = verticalAlign;
                Is1D = is1D;
            }

            public Matrix Transform { get; }
            public double BoxWDip { get; }
            public double BoxHDip { get; }
            public double MarginL { get; }
            public double MarginR { get; }
            public double MarginT { get; }
            public double MarginB { get; }
            public int VerticalAlign { get; }
            public bool Is1D { get; }
        }

        private sealed class SplitParagraph
        {
            public int ParaIndex { get; set; }
            public List<(int CharIndex, string Text)> Runs { get; } = new List<(int, string)>();
        }

        private static TextDecorationCollection CreateFrozenDecorations(bool underline, bool strikethrough)
        {
            var decs = new TextDecorationCollection();
            if (underline)
            {
                foreach (var d in TextDecorations.Underline)
                    decs.Add(d);
            }
            if (strikethrough)
            {
                foreach (var d in TextDecorations.Strikethrough)
                    decs.Add(d);
            }
            decs.Freeze();
            return decs;
        }

        internal static double SanitizeFontSizeDip(double sizeDip)
        {
            if (!VsdxGeometryBuilder.IsFinite(sizeDip) || sizeDip <= 0.0)
                return DefaultFontSizeDip;
            if (sizeDip < MinFontSizeDip)
                return MinFontSizeDip;
            if (sizeDip > MaxFontSizeDip)
                return MaxFontSizeDip;
            return sizeDip;
        }

        internal static PreparedTextLayout PrepareTextLayout(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            List<VsdxTextPiece> pieces,
            double shapeW,
            double shapeH,
            double geomScaleX,
            double geomScaleY,
            bool shapeFlipX,
            bool shapeFlipY,
            double pixelsPerDip,
            bool includeBackground,
            bool isGroupWithChildren = false)
        {
            if (pieces == null || pieces.Count == 0)
                return null;

            double safeDpi = (!VsdxGeometryBuilder.IsFinite(pixelsPerDip) || pixelsPerDip <= 0.1)
                ? 1.0
                : pixelsPerDip;

            var resolvedPieces = ResolveFieldPieces(shape, masterShape, pieces);
            if (!HasAnyVisibleText(resolvedPieces))
                return null;

            var metrics = ResolveTextBlockMetrics(
                doc,
                page,
                shape,
                masterShape,
                shapeW,
                shapeH,
                geomScaleX,
                geomScaleY,
                shapeFlipX,
                shapeFlipY);

            if (!VsdxGeometryBuilder.IsFiniteMatrix(metrics.Transform))
                return null;

            var activeColorTheme = VsdxStyleResolver.ResolveColorThemeForPage(doc, page);
            Color? txtBkgndColor = includeBackground
                ? ResolveTextBackgroundColor(doc, activeColorTheme, shape, masterShape, metrics.Is1D, isGroupWithChildren)
                : null;

            var paragraphs = SplitIntoParagraphs(resolvedPieces);
            double availW = Math.Max(4.0, metrics.BoxWDip - metrics.MarginL - metrics.MarginR);
            bool enableWrap = !metrics.Is1D && metrics.BoxWDip > 12.0;

            var built = new List<FormattedParagraphItem>(paragraphs.Count);
            double totalH = 0;

            for (int i = 0; i < paragraphs.Count; i++)
            {
                var item = BuildFormattedParagraph(
                    doc,
                    page,
                    shape,
                    masterShape,
                    paragraphs[i],
                    availW,
                    enableWrap,
                    safeDpi);
                totalH += item.SpBefore + item.Ft.Height + item.SpAfter;
                built.Add(item);
            }

            double startY = ComputeVerticalStartOffset(
                metrics.VerticalAlign,
                metrics.BoxHDip,
                metrics.MarginT,
                metrics.MarginB,
                totalH);

            return new PreparedTextLayout
            {
                Transform = metrics.Transform,
                BackgroundColor = txtBkgndColor,
                Is1D = metrics.Is1D,
                BoxWDip = metrics.BoxWDip,
                MarginL = metrics.MarginL,
                MarginR = metrics.MarginR,
                StartY = startY,
                Built = built
            };
        }

        private static List<VsdxTextPiece> ResolveFieldPieces(
            VsdxShape shape,
            VsdxShape masterShape,
            List<VsdxTextPiece> pieces)
        {
            bool hasFieldRef = false;
            for (int i = 0; i < pieces.Count; i++)
            {
                if (pieces[i].FieldIndex >= 0)
                {
                    hasFieldRef = true;
                    break;
                }
            }

            if (!hasFieldRef)
                return pieces;

            var resolved = new List<VsdxTextPiece>(pieces.Count);
            for (int i = 0; i < pieces.Count; i++)
            {
                var p = pieces[i];
                if (p.FieldIndex >= 0)
                {
                    string fv = null;
                    if ((shape == null || !shape.FieldValues.TryGetValue(p.FieldIndex, out fv)) && masterShape != null)
                        masterShape.FieldValues.TryGetValue(p.FieldIndex, out fv);

                    string effectiveText = !string.IsNullOrEmpty(fv)
                        ? VsdxParser.NormalizeLineSeparators(fv)
                        : p.Text;
                    if (!string.IsNullOrEmpty(effectiveText))
                    {
                        resolved.Add(new VsdxTextPiece
                        {
                            CharIndex = p.CharIndex,
                            ParaIndex = p.ParaIndex,
                            Text = effectiveText
                        });
                    }
                }
                else
                {
                    resolved.Add(p);
                }
            }

            return resolved;
        }

        private static bool HasAnyVisibleText(List<VsdxTextPiece> pieces)
        {
            for (int i = 0; i < pieces.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(pieces[i].Text))
                    return true;
            }
            return false;
        }

        private static TextBlockMetrics ResolveTextBlockMetrics(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            double shapeW,
            double shapeH,
            double geomScaleX,
            double geomScaleY,
            bool shapeFlipX,
            bool shapeFlipY)
        {
            double pageScale = page != null ? page.DrawingScaleFactor : 1.0;
            double txtW = VsdxGeometryBuilder.SanitizeDimension(
                VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "TxtWidth", geomScaleX, shapeW),
                shapeW);
            double txtH = VsdxGeometryBuilder.SanitizeDimension(
                VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "TxtHeight", geomScaleY, shapeH),
                shapeH);
            double txtPinX = VsdxGeometryBuilder.SanitizeDimension(
                VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "TxtPinX", geomScaleX, shapeW * 0.5),
                shapeW * 0.5);
            double txtPinY = VsdxGeometryBuilder.SanitizeDimension(
                VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "TxtPinY", geomScaleY, shapeH * 0.5),
                shapeH * 0.5);

            // The width of a quarter-turned callout body follows its height, not
            // the scale along the leader. Preserve locally cached ShapeSheet values.
            bool rotatedBody = masterShape != null &&
                masterShape.Cells.TryGetValue("TxtWidth", out var inheritedWidth) &&
                string.Equals(inheritedWidth.Formula, "Height", StringComparison.OrdinalIgnoreCase);
            if (rotatedBody && !VsdxStyleResolver.HasLocalCellValue(shape, "TxtWidth"))
                txtW = Math.Abs(shapeH);

            double masterTxtW = (masterShape != null && VsdxStyleResolver.HasLocalCellValue(masterShape, "TxtWidth"))
                ? VsdxStyleResolver.GetOwnCellDouble(masterShape, "TxtWidth", 0)
                : 0;
            double masterTxtH = (masterShape != null && VsdxStyleResolver.HasLocalCellValue(masterShape, "TxtHeight"))
                ? VsdxStyleResolver.GetOwnCellDouble(masterShape, "TxtHeight", 0)
                : 0;

            double txtLocScaleX = (Math.Abs(masterTxtW) > 1e-6 && Math.Abs(txtW) > 1e-6) ? (txtW / masterTxtW) : geomScaleX;
            double txtLocScaleY = (Math.Abs(masterTxtH) > 1e-6 && Math.Abs(txtH) > 1e-6) ? (txtH / masterTxtH) : geomScaleY;

            double txtLocPinX = VsdxGeometryBuilder.SanitizeDimension(
                VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "TxtLocPinX", txtLocScaleX, txtW * 0.5),
                txtW * 0.5);
            double txtLocPinY = VsdxGeometryBuilder.SanitizeDimension(
                VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "TxtLocPinY", txtLocScaleY, txtH * 0.5),
                txtH * 0.5);
            double txtAngleRad = VsdxGeometryBuilder.SanitizeDimension(
                VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "TxtAngle", 0));

            double marginL = SanitizeMarginDip(VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "LeftMargin", 0.05) * pageScale);
            double marginR = SanitizeMarginDip(VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "RightMargin", 0.05) * pageScale);
            double marginT = SanitizeMarginDip(VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "TopMargin", 0.05) * pageScale);
            double marginB = SanitizeMarginDip(VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "BottomMargin", 0.05) * pageScale);
            int vAlign = VsdxStyleResolver.GetCellInt(doc, shape, masterShape, "VerticalAlign", 1);

            bool is1D = (shape != null && shape.Cells.ContainsKey("BeginX")) ||
                        (masterShape != null && masterShape.Cells.ContainsKey("BeginX"));

            double boxWDip = Math.Max(4.0, Math.Min(1e6, Math.Abs(txtW) * VsdxWpfRenderer.DipPerInch));
            double boxHDip = Math.Max(4.0, Math.Min(1e6, Math.Abs(txtH) * VsdxWpfRenderer.DipPerInch));

            Matrix transform = BuildTextBlockTransform(
                txtW,
                txtH,
                txtPinX,
                txtPinY,
                txtLocPinX,
                txtLocPinY,
                txtAngleRad,
                boxWDip,
                boxHDip,
                shapeFlipX,
                shapeFlipY);

            // A callout may have BeginX for its leader and still own a bounded text body.
            if (is1D && boxWDip > 12 && boxHDip > 12 &&
                (rotatedBody || shape?.Name?.StartsWith("Balloon", StringComparison.OrdinalIgnoreCase) == true ||
                 masterShape?.Name?.StartsWith("Balloon", StringComparison.OrdinalIgnoreCase) == true))
                is1D = false;

            return new TextBlockMetrics(transform, boxWDip, boxHDip, marginL, marginR, marginT, marginB, vAlign, is1D);
        }

        private static double SanitizeMarginDip(double marginInches)
        {
            if (!VsdxGeometryBuilder.IsSafeCoord(marginInches))
                return 0.05 * VsdxWpfRenderer.DipPerInch;
            return Math.Max(-1e4, Math.Min(1e4, marginInches * VsdxWpfRenderer.DipPerInch));
        }

        private static Matrix BuildTextBlockTransform(
            double txtW,
            double txtH,
            double txtPinX,
            double txtPinY,
            double txtLocPinX,
            double txtLocPinY,
            double txtAngleRad,
            double boxWDip,
            double boxHDip,
            bool shapeFlipX,
            bool shapeFlipY)
        {
            var m = Matrix.Identity;
            double pinOffX = (txtLocPinX - txtW * 0.5) * VsdxWpfRenderer.DipPerInch;
            double pinOffY = (txtH * 0.5 - txtLocPinY) * VsdxWpfRenderer.DipPerInch;
            m.Translate(-(boxWDip * 0.5 + pinOffX), -(boxHDip * 0.5 + pinOffY));
            m.Scale(
                (shapeFlipX ? -1.0 : 1.0) / VsdxWpfRenderer.DipPerInch,
                (shapeFlipY ? 1.0 : -1.0) / VsdxWpfRenderer.DipPerInch);
            if (Math.Abs(txtAngleRad) > 1e-6)
                m.Rotate(txtAngleRad * 180.0 / Math.PI);
            m.Translate(txtPinX, txtPinY);
            return m;
        }

        private static Color? ResolveTextBackgroundColor(
            VsdxDocument doc,
            VsdxTheme activeTheme,
            VsdxShape shape,
            VsdxShape masterShape,
            bool is1D,
            bool isGroupWithChildren)
        {
            string txtBkgndRaw = VsdxStyleResolver.GetCellString(doc, shape, masterShape, "TextBkgnd", "0");
            if (string.IsNullOrWhiteSpace(txtBkgndRaw) || txtBkgndRaw == "0" || txtBkgndRaw == "255")
                return null;

            Color? txtBkgndColor = null;
            if (int.TryParse(txtBkgndRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bgIdx))
            {
                if (bgIdx >= 1 && bgIdx != 255 && doc != null && doc.ColorTable.TryGetValue(bgIdx - 1, out var hex))
                    txtBkgndColor = ColorParser.ParseColor(hex, Colors.White);
            }
            else
            {
                txtBkgndColor = VsdxStyleResolver.ParseVisioColorString(doc, activeTheme, txtBkgndRaw, Colors.White);
            }

            if (!txtBkgndColor.HasValue)
                return null;

            double bgTrans = VsdxStyleResolver.GetNormalizedTransparency(doc, shape, masterShape, "TextBkgndTrans");
            Color resolved = bgTrans > 1e-4
                ? VsdxStyleResolver.ApplyOpacity(txtBkgndColor.Value, 1.0 - bgTrans)
                : txtBkgndColor.Value;

            bool isWhitePageMask = resolved.R >= 250 && resolved.G >= 250 && resolved.B >= 250;
            if (isWhitePageMask)
            {
                bool allowWhiteLineMask = !isGroupWithChildren &&
                                          is1D &&
                                          VsdxStyleResolver.GetCellInt(doc, shape, masterShape, "LinePattern", 1) != 0;
                if (!allowWhiteLineMask)
                    return null;
            }

            return resolved;
        }

        private static FormattedParagraphItem BuildFormattedParagraph(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            SplitParagraph para,
            double availW,
            bool enableWrap,
            double pixelsPerDip)
        {
            double pageScale = page != null ? page.DrawingScaleFactor : 1.0;
            int pIdx = para.ParaIndex;
            int hAlign = VsdxStyleResolver.GetParaInt(doc, shape, masterShape, pIdx, "HorzAlign", 1);
            double indLeft = SanitizeNonNegativeDip(VsdxStyleResolver.GetParaDouble(doc, shape, masterShape, pIdx, "IndLeft", 0) * pageScale);
            double indRight = SanitizeNonNegativeDip(VsdxStyleResolver.GetParaDouble(doc, shape, masterShape, pIdx, "IndRight", 0) * pageScale);
            double indFirst = SanitizeSignedDip(VsdxStyleResolver.GetParaDouble(doc, shape, masterShape, pIdx, "IndFirst", 0) * pageScale);
            double effectiveLeft = indFirst < 0 ? Math.Max(0.0, indLeft + indFirst) : indLeft;
            double spBefore = SanitizeNonNegativeDip(VsdxStyleResolver.GetParaDouble(doc, shape, masterShape, pIdx, "SpBefore", 0) * pageScale);
            double spAfter = SanitizeNonNegativeDip(VsdxStyleResolver.GetParaDouble(doc, shape, masterShape, pIdx, "SpAfter", 0) * pageScale);

            string bulletGlyph = ResolveBulletPrefix(doc, shape, masterShape, pIdx, para.Runs.Count > 0)?.Trim();
            var casedRuns = BuildParagraphRuns(doc, shape, masterShape, para, enableWrap, out string paraText);

            int firstCharIdx = casedRuns.Count > 0 ? casedRuns[0].CharIndex : 0;
            string baseFontSpec = VsdxStyleResolver.GetCharFontFamilySpec(doc, page, shape, masterShape, firstCharIdx);
            double baseSizeDip = ResolveCharSizeDip(doc, page, shape, masterShape, firstCharIdx);
            Color baseColor = VsdxStyleResolver.GetCharColor(doc, page, shape, masterShape, firstCharIdx);
            int baseStyle = VsdxStyleResolver.GetCharStyleFlags(doc, page, shape, masterShape, firstCharIdx);

            var typeface = RenderResourceCache.GetTypeface(
                baseFontSpec,
                VsdxStyleResolver.IsItalicStyle(baseStyle) ? FontStyles.Italic : FontStyles.Normal,
                VsdxStyleResolver.IsBoldStyle(baseStyle) ? FontWeights.Bold : FontWeights.Normal);
            var baseBrush = RenderResourceCache.GetFrozenBrush(baseColor);

            FormattedText bulletFt = null;
            double bulletX = effectiveLeft;
            double bodyLeft = effectiveLeft;
            if (!string.IsNullOrEmpty(bulletGlyph))
            {
                bulletFt = new FormattedText(
                    bulletGlyph,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    baseSizeDip,
                    baseBrush,
                    pixelsPerDip)
                {
                    Trimming = TextTrimming.None
                };

                double textPosAfter = SanitizeNonNegativeDip(VsdxStyleResolver.GetParaDouble(doc, shape, masterShape, pIdx, "TextPosAfterBullet", 0) * pageScale);
                double minHangingGap = Math.Max(3.0, baseSizeDip * 0.35);
                double naturalBodyLeft = bulletX + bulletFt.WidthIncludingTrailingWhitespace + minHangingGap;
                bodyLeft = textPosAfter > 0.5
                    ? Math.Max(naturalBodyLeft, bulletX + textPosAfter)
                    : Math.Max(indLeft, naturalBodyLeft);
            }

            var ft = new FormattedText(
                string.IsNullOrEmpty(paraText) ? " " : paraText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                baseSizeDip,
                baseBrush,
                pixelsPerDip)
            {
                Trimming = TextTrimming.None
            };

            ApplyRunFormattingOverrides(doc, page, shape, masterShape, ft, casedRuns, firstCharIdx, baseStyle);
            ApplyParagraphWrappingAndLineSpacing(doc, page, shape, masterShape, ft, pIdx, hAlign, availW, bodyLeft, indRight, baseSizeDip, enableWrap);

            return new FormattedParagraphItem(ft, hAlign, bodyLeft, spBefore, spAfter, bulletFt, bulletX);
        }

        private static List<(int CharIndex, string Text)> BuildParagraphRuns(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            SplitParagraph para,
            bool enableWrap,
            out string paraText)
        {
            var casedRuns = new List<(int CharIndex, string Text)>(para.Runs.Count);
            char prevChar = '\0';

            for (int i = 0; i < para.Runs.Count; i++)
            {
                var run = para.Runs[i];
                int charCase = VsdxStyleResolver.GetCharInt(doc, shape, masterShape, run.CharIndex, "Case", 0);
                string rt = ApplyVisioCharCase(run.Text, charCase);
                if (enableWrap && !string.IsNullOrEmpty(rt))
                    rt = GeometryHelper.PreserveHangulWords(rt, ref prevChar);
                casedRuns.Add((run.CharIndex, rt));
            }

            if (casedRuns.Count == 0)
            {
                paraText = string.Empty;
            }
            else if (casedRuns.Count == 1)
            {
                paraText = casedRuns[0].Text;
            }
            else
            {
                var sb = new StringBuilder();
                for (int i = 0; i < casedRuns.Count; i++)
                    sb.Append(casedRuns[i].Text);
                paraText = sb.ToString();
            }

            return casedRuns;
        }

        private static string ResolveBulletPrefix(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            int paraIdx,
            bool hasNonEmptyRuns)
        {
            if (!hasNonEmptyRuns)
                return null;

            int bullet = VsdxStyleResolver.GetParaInt(doc, shape, masterShape, paraIdx, "Bullet", 0);
            if (bullet <= 0)
                return null;

            string customBullet = VsdxStyleResolver.GetParaString(doc, shape, masterShape, paraIdx, "BulletStr", null);
            if (!string.IsNullOrWhiteSpace(customBullet) && !string.Equals(customBullet, "0", StringComparison.Ordinal))
                return customBullet + " ";

            switch (bullet)
            {
                case 2: return "○ ";
                case 3: return "▪ ";
                case 4: return "▫ ";
                case 5: return "➢ ";
                default: return "• ";
            }
        }

        private static double ResolveCharSizeDip(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            int charIdx)
        {
            double pageScale = page != null ? page.DrawingScaleFactor : 1.0;
            double scale = VsdxStyleResolver.GetCharDouble(doc, shape, masterShape, charIdx, "FontScale", 1.0);
            if (!VsdxGeometryBuilder.IsFinite(scale) || scale <= 0.05)
                scale = 1.0;

            double rawSizeInches = VsdxStyleResolver.GetCharDouble(doc, shape, masterShape, charIdx, "Size", 10.0 / 72.0);
            return SanitizeFontSizeDip(rawSizeInches * pageScale * VsdxWpfRenderer.DipPerInch * scale);
        }

        private static void ApplyRunFormattingOverrides(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            FormattedText ft,
            List<(int CharIndex, string Text)> casedRuns,
            int firstCharIdx,
            int baseStyle)
        {
            int offset = 0;
            for (int i = 0; i < casedRuns.Count; i++)
            {
                var run = casedRuns[i];
                int len = run.Text != null ? run.Text.Length : 0;
                if (len == 0)
                    continue;

                int rStyle;
                if (run.CharIndex == firstCharIdx)
                {
                    rStyle = baseStyle;
                }
                else
                {
                    string rFontSpec = VsdxStyleResolver.GetCharFontFamilySpec(doc, page, shape, masterShape, run.CharIndex);
                    double rSize = ResolveCharSizeDip(doc, page, shape, masterShape, run.CharIndex);
                    Color rCol = VsdxStyleResolver.GetCharColor(doc, page, shape, masterShape, run.CharIndex);
                    rStyle = VsdxStyleResolver.GetCharStyleFlags(doc, page, shape, masterShape, run.CharIndex);

                    ft.SetFontFamily(RenderResourceCache.GetFontFamily(rFontSpec), offset, len);
                    ft.SetFontSize(rSize, offset, len);
                    ft.SetFontWeight(VsdxStyleResolver.IsBoldStyle(rStyle) ? FontWeights.Bold : FontWeights.Normal, offset, len);
                    ft.SetFontStyle(VsdxStyleResolver.IsItalicStyle(rStyle) ? FontStyles.Italic : FontStyles.Normal, offset, len);
                    ft.SetForegroundBrush(RenderResourceCache.GetFrozenBrush(rCol), offset, len);
                }

                bool rUnderline = (rStyle & 4) != 0;
                bool rStrike = VsdxStyleResolver.GetCharInt(doc, shape, masterShape, run.CharIndex, "Strikethru", 0) != 0;
                if (rUnderline || rStrike)
                {
                    TextDecorationCollection decs = (rUnderline && rStrike)
                        ? FrozenUnderlineAndStrike
                        : (rUnderline ? FrozenUnderline : FrozenStrikethrough);
                    ft.SetTextDecorations(decs, offset, len);
                }

                offset += len;
            }
        }

        private static void ApplyParagraphWrappingAndLineSpacing(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            FormattedText ft,
            int paraIdx,
            int hAlign,
            double availW,
            double indLeft,
            double indRight,
            double baseSizeDip,
            bool enableWrap)
        {
            double pageScale = page != null ? page.DrawingScaleFactor : 1.0;
            if (enableWrap)
            {
                double maxW = availW - indLeft - indRight;
                if (!VsdxGeometryBuilder.IsFinite(maxW) || maxW < 4.0)
                    maxW = 4.0;
                else if (maxW > 1e6)
                    maxW = 1e6;

                ft.MaxTextWidth = maxW;
                if (hAlign == 0) ft.TextAlignment = TextAlignment.Left;
                else if (hAlign == 2) ft.TextAlignment = TextAlignment.Right;
                else ft.TextAlignment = TextAlignment.Center;
            }
            else
            {
                ft.TextAlignment = TextAlignment.Left;
            }

            double spLine = VsdxStyleResolver.GetParaDouble(doc, shape, masterShape, paraIdx, "SpLine", -1.2);
            if (!VsdxGeometryBuilder.IsFinite(spLine))
                return;

            if (spLine > 0.01)
            {
                double lh = spLine * pageScale * VsdxWpfRenderer.DipPerInch;
                if (VsdxGeometryBuilder.IsFinite(lh))
                    ft.LineHeight = Math.Max(1.0, Math.Min(1e5, lh));
            }
            else if (spLine < -0.1 && Math.Abs(spLine + 1.2) > 0.05)
            {
                double lh = Math.Abs(spLine) * baseSizeDip * 1.15;
                if (VsdxGeometryBuilder.IsFinite(lh))
                    ft.LineHeight = Math.Max(1.0, Math.Min(1e5, lh));
            }
        }

        private static double ComputeVerticalStartOffset(
            int vAlign,
            double boxHDip,
            double marginT,
            double marginB,
            double totalH)
        {
            if (vAlign == 0)
                return marginT;
            if (vAlign == 2)
                return Math.Max(marginT, boxHDip - marginB - totalH);
            return (boxHDip - totalH) * 0.5;
        }

        private static double SanitizeNonNegativeDip(double inches)
        {
            if (!VsdxGeometryBuilder.IsSafeCoord(inches) || inches <= 0)
                return 0.0;
            return Math.Min(1e5, inches * VsdxWpfRenderer.DipPerInch);
        }

        private static double SanitizeSignedDip(double inches)
        {
            if (!VsdxGeometryBuilder.IsSafeCoord(inches))
                return 0.0;
            return Math.Max(-1e5, Math.Min(1e5, inches * VsdxWpfRenderer.DipPerInch));
        }

        internal static void DrawPreparedText(
            DrawingContext dc,
            PreparedTextLayout layout,
            bool drawBackground,
            bool drawForeground)
        {
            if (dc == null || layout == null || layout.Built == null || (!drawBackground && !drawForeground))
                return;

            bool hasBg = drawBackground && layout.BackgroundColor.HasValue && layout.BackgroundColor.Value.A > 0;
            if (!drawForeground && !hasBg)
                return;

            if (!VsdxGeometryBuilder.IsFiniteMatrix(layout.Transform))
                return;

            var bgBrush = hasBg ? RenderResourceCache.GetFrozenBrush(layout.BackgroundColor.Value) : null;
            var textTransform = new MatrixTransform(layout.Transform);
            textTransform.Freeze();

            dc.PushTransform(textTransform);
            try
            {
                double curY = layout.StartY;
                for (int i = 0; i < layout.Built.Count; i++)
                {
                    var item = layout.Built[i];
                    curY += item.SpBefore;
                    double drawX = layout.MarginL + item.IndLeft;

                    if (layout.Is1D || layout.BoxWDip <= 12.0)
                    {
                        double nw = item.Ft.WidthIncludingTrailingWhitespace;
                        if (item.Align == 2) drawX = layout.BoxWDip - layout.MarginR - nw;
                        else if (item.Align != 0) drawX = (layout.BoxWDip - nw) * 0.5;
                    }

                    if (bgBrush != null)
                    {
                        DrawTightTextBackground(dc, bgBrush, layout, item, drawX, curY);
                    }

                    if (drawForeground && VsdxGeometryBuilder.IsSafeCoord(drawX) && VsdxGeometryBuilder.IsSafeCoord(curY))
                    {
                        if (item.BulletFt != null)
                        {
                            double bx = layout.MarginL + item.BulletX;
                            if (VsdxGeometryBuilder.IsSafeCoord(bx))
                                dc.DrawText(item.BulletFt, new Point(bx, curY));
                        }
                        dc.DrawText(item.Ft, new Point(drawX, curY));
                    }

                    curY += item.Ft.Height + item.SpAfter;
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private static void DrawTightTextBackground(
            DrawingContext dc,
            SolidColorBrush bgBrush,
            PreparedTextLayout layout,
            FormattedParagraphItem item,
            double drawX,
            double curY)
        {
            if (string.IsNullOrWhiteSpace(item.Ft.Text))
                return;
            double wText = item.Ft.WidthIncludingTrailingWhitespace;
            double bx = drawX;
            if (!layout.Is1D && layout.BoxWDip > 12.0)
            {
                if (item.Ft.TextAlignment == TextAlignment.Center)
                    bx = drawX + (item.Ft.MaxTextWidth - wText) * 0.5;
                else if (item.Ft.TextAlignment == TextAlignment.Right)
                    bx = drawX + (item.Ft.MaxTextWidth - wText);
            }

            double bgY = curY;
            double bgH = item.Ft.Height;
            if (item.Ft.Extent > 0.5 && item.Ft.Extent < item.Ft.Height)
            {
                double inkBottom = curY + item.Ft.Height + item.Ft.OverhangAfter;
                double inkTop = inkBottom - item.Ft.Extent;
                bgY = Math.Max(curY, inkTop - 1.0);
                double clampedBottom = Math.Min(curY + item.Ft.Height, inkBottom + 1.0);
                if (clampedBottom > bgY)
                    bgH = clampedBottom - bgY;
            }

            if (VsdxGeometryBuilder.IsSafeCoord(bx) &&
                VsdxGeometryBuilder.IsSafeCoord(bgY) &&
                VsdxGeometryBuilder.IsSafeCoord(wText) &&
                VsdxGeometryBuilder.IsSafeCoord(bgH) &&
                wText + 2 > 0 &&
                bgH > 0)
            {
                dc.DrawRectangle(bgBrush, null, new Rect(bx - 1, bgY, wText + 2, bgH));
            }
        }

        private static string ApplyVisioCharCase(string text, int charCase)
        {
            if (string.IsNullOrEmpty(text) || charCase == 0) return text;
            if (charCase == 1) return text.ToUpper(CultureInfo.CurrentCulture);
            if (charCase == 2) return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.ToLower(CultureInfo.CurrentCulture));
            return text;
        }

        private static List<SplitParagraph> SplitIntoParagraphs(List<VsdxTextPiece> pieces)
        {
            var result = new List<SplitParagraph>();
            var current = new SplitParagraph { ParaIndex = pieces[0].ParaIndex };
            result.Add(current);

            for (int pIdx = 0; pIdx < pieces.Count; pIdx++)
            {
                var p = pieces[pIdx];
                if (current.Runs.Count == 0)
                    current.ParaIndex = p.ParaIndex;

                string text = p.Text ?? string.Empty;
                int start = 0;
                for (int i = 0; i <= text.Length; i++)
                {
                    if (i == text.Length || text[i] == '\n')
                    {
                        if (start > 0)
                        {
                            current = new SplitParagraph { ParaIndex = p.ParaIndex };
                            result.Add(current);
                        }
                        int len = i - start;
                        if (len > 0)
                        {
                            current.Runs.Add((p.CharIndex, len == text.Length ? text : text.Substring(start, len)));
                        }
                        start = i + 1;
                    }
                }
            }

            while (result.Count > 1 && result[result.Count - 1].Runs.Count == 0)
                result.RemoveAt(result.Count - 1);

            return result;
        }
    }
}
