using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    internal static class EdChartRenderer
    {
        private static readonly Color[] DefaultChartPalette =
        {
            Color.FromRgb(0x4E, 0x9A, 0xF1),
            Color.FromRgb(0xF2, 0x7D, 0x52),
            Color.FromRgb(0x52, 0xC4, 0x9A),
            Color.FromRgb(0xF7, 0xC1, 0x43),
            Color.FromRgb(0x9B, 0x6B, 0xE6),
            Color.FromRgb(0xEB, 0x5E, 0x7A),
            Color.FromRgb(0x45, 0xBD, 0xC6),
            Color.FromRgb(0x8D, 0xB8, 0x5A)
        };

        private sealed class CartesianChartLayout
        {
            public int CatCount { get; set; }
            public bool IsStacked { get; set; }
            public double VMin { get; set; }
            public double VMax { get; set; }
            public double VStep { get; set; }
            public double VRange { get; set; }
            public double PadL { get; set; }
            public Rect Plot { get; set; }
            public List<(string Name, Color Color)> LegendItems { get; set; }
            public double LegendSize { get; set; }
            public bool LegBottom { get; set; }
            public bool LegTop { get; set; }
            public bool LegRight { get; set; }
        }

        internal static void Render(DrawingContext dc, EddxShape shape, double pixelsPerDip)
        {
            if (dc == null || shape == null)
                return;

            double w = Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Width ?? 0.0));
            double h = Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Height ?? 0.0));
            if (!(w >= 8.0) || !(h >= 8.0) || !GeometryHelper.IsFinite(w) || !GeometryHelper.IsFinite(h))
                return;

            var chart = shape.Chart;
            if (chart == null || chart.Series.Count == 0)
                return;

            double safeDpi = TextLayoutHelper.SafePixelsPerDip(pixelsPerDip);
            var bounds = new Rect(0, 0, w, h);
            string axisFamily = !string.IsNullOrWhiteSpace(chart.AxisFontFamily) ? chart.AxisFontFamily : "Arial";
            double rawAxisFs = TextLayoutHelper.SafeNum(chart.AxisFontSize);
            double baseFs = TextLayoutHelper.SafePositiveFontSize(
                rawAxisFs > 4.0
                    ? TextLayoutHelper.Clamp(rawAxisFs * 0.92, 8.5, 13.5)
                    : Math.Max(8.5, Math.Min(11.5, Math.Min(w, h) * 0.036)),
                10.0);

            var labelTf = RenderResourceCache.GetTypeface(axisFamily, FontStyles.Normal, FontWeights.Normal);
            var axisBrush = RenderResourceCache.GetFrozenBrush(Color.FromRgb(65, 70, 78));
            var axisPen = WpfBrushPenFactory.CreateSolidPen(Color.FromRgb(90, 95, 105), 1.0);
            var gridPen = WpfBrushPenFactory.CreateSolidPen(Color.FromArgb(95, 160, 168, 180), 0.75);

            dc.PushClip(WpfBrushPenFactory.CreateFrozenRectGeometry(bounds));
            try
            {
                ChartMainKind primaryKind = ResolvePrimaryChartKind(chart);
                switch (primaryKind)
                {
                    case ChartMainKind.Pie:
                    case ChartMainKind.Doughnut:
                        RenderPieOrDoughnutChart(dc, chart, primaryKind == ChartMainKind.Doughnut, w, h, labelTf, baseFs, axisBrush, safeDpi);
                        break;

                    case ChartMainKind.Radar:
                        RenderRadarChart(dc, chart, w, h, labelTf, baseFs, axisBrush, gridPen, safeDpi);
                        break;

                    case ChartMainKind.Funnel:
                        RenderFunnelChart(dc, chart, w, h, labelTf, baseFs, axisBrush, safeDpi);
                        break;

                    case ChartMainKind.Gauge:
                        RenderGaugeChart(dc, chart, w, h, labelTf, baseFs, axisBrush, safeDpi);
                        break;

                    case ChartMainKind.Line:
                    case ChartMainKind.Area:
                    case ChartMainKind.Scatter:
                        RenderLineAreaChart(dc, chart, primaryKind, w, h, labelTf, baseFs, axisBrush, axisPen, gridPen, safeDpi);
                        break;

                    case ChartMainKind.Bar:
                        RenderHorizontalBarChart(dc, chart, w, h, labelTf, baseFs, axisBrush, axisPen, gridPen, safeDpi);
                        break;

                    default:
                        RenderVerticalColumnChart(dc, chart, w, h, labelTf, baseFs, axisBrush, axisPen, gridPen, safeDpi);
                        break;
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private static ChartMainKind ResolvePrimaryChartKind(EddxChartData chart)
        {
            if (chart.MainKind != ChartMainKind.Unknown)
            {
                if (chart.MainKind == ChartMainKind.Column &&
                    string.Equals(chart.YAxisType, "category", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(chart.XAxisType, "value", StringComparison.OrdinalIgnoreCase))
                {
                    return ChartMainKind.Bar;
                }
                return chart.MainKind;
            }

            if (chart.Series.Count > 0 && chart.Series[0].SeriesKind != ChartMainKind.Unknown)
                return chart.Series[0].SeriesKind;

            string raw = !string.IsNullOrWhiteSpace(chart.MainType)
                ? chart.MainType
                : (chart.Series.Count > 0 ? chart.Series[0].Type : null);

            if (string.Equals(raw, "pie", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Pie;
            if (string.Equals(raw, "doughnut", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "donut", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Doughnut;
            if (string.Equals(raw, "radar", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Radar;
            if (string.Equals(raw, "funnel", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Funnel;
            if (string.Equals(raw, "gauge", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Gauge;
            if (string.Equals(raw, "area", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Area;
            if (string.Equals(raw, "scatter", StringComparison.OrdinalIgnoreCase))
                return ChartMainKind.Scatter;
            if (string.Equals(raw, "line", StringComparison.OrdinalIgnoreCase) ||
                (chart.Series.Count > 0 && string.Equals(chart.Series[0].Type, "line", StringComparison.OrdinalIgnoreCase)))
                return ChartMainKind.Line;
            if (string.Equals(raw, "bar", StringComparison.OrdinalIgnoreCase) ||
                (string.Equals(chart.YAxisType, "category", StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(chart.XAxisType, "value", StringComparison.OrdinalIgnoreCase)))
                return ChartMainKind.Bar;

            return ChartMainKind.Column;
        }

        private static Color GetChartSeriesColor(string colorStr, int index)
        {
            if (!string.IsNullOrWhiteSpace(colorStr))
            {
                var parsed = ColorParser.ParseColor(colorStr, Colors.Transparent);
                if (parsed.A > 0)
                    return parsed;
            }
            return DefaultChartPalette[Math.Abs(index) % DefaultChartPalette.Length];
        }

        private static string FormatChartValue(double val, EddxChartData chart, bool forcePercent = false)
        {
            if (double.IsNaN(val) || double.IsInfinity(val))
                return string.Empty;
            int prec = chart != null ? (int)TextLayoutHelper.Clamp(chart.DataPrecision, 0, 3) : 1;
            double rounded = Math.Round(val, Math.Min(2, prec));
            string numStr = Math.Abs(rounded - Math.Round(rounded)) < 1e-6
                ? Math.Round(rounded).ToString("0", CultureInfo.InvariantCulture)
                : rounded.ToString(prec <= 1 ? "0.#" : "0.##", CultureInfo.InvariantCulture);

            string pre = chart?.PrefixUnit ?? string.Empty;
            string suf = chart?.Unit ?? string.Empty;
            if (forcePercent || (chart != null && chart.IsPercent && suf.IndexOf('%') < 0))
                suf += "%";
            return pre + numStr + suf;
        }

        // =========================================================================
        // Shared Cartesian Axis, Grid & Legend Layout Engine (MAINT-02)
        // =========================================================================

        private static List<(string Name, Color Color)> BuildSeriesLegendItems(EddxChartData chart, bool defaultSeriesPrefix = false)
        {
            var items = new List<(string Name, Color Color)>(chart.Series.Count);
            for (int si = 0; si < chart.Series.Count; si++)
            {
                string nm = chart.Series[si].Name ?? (defaultSeriesPrefix ? ("Series " + (si + 1).ToString(CultureInfo.InvariantCulture)) : string.Empty);
                items.Add((nm, GetChartSeriesColor(chart.Series[si].Color, si)));
            }
            return items;
        }

        private static bool TryPrepareCartesianLayout(
            EddxChartData chart,
            double w,
            double h,
            bool horizontalBars,
            bool signedStackAccumulation,
            bool reserveTopDataLabels,
            Typeface tf,
            double baseFs,
            double pixelsPerDip,
            out CartesianChartLayout layout)
        {
            layout = null;
            int catCount = chart.Categories.Count;
            for (int i = 0; i < chart.Series.Count; i++)
            {
                if (chart.Series[i].Values.Count > catCount)
                    catCount = chart.Series[i].Values.Count;
            }
            if (catCount == 0)
                return false;

            bool isStacked = false;
            for (int i = 0; i < chart.Series.Count; i++)
            {
                if (!string.IsNullOrEmpty(chart.Series[i].Stack))
                {
                    isStacked = true;
                    break;
                }
            }

            double dataMin = 0.0;
            double dataMax = 0.0;
            if (isStacked)
            {
                for (int ci = 0; ci < catCount; ci++)
                {
                    if (signedStackAccumulation)
                    {
                        double posSum = 0.0;
                        double negSum = 0.0;
                        for (int si = 0; si < chart.Series.Count; si++)
                        {
                            var s = chart.Series[si];
                            double v = ci < s.Values.Count ? TextLayoutHelper.SafeNum(s.Values[ci]) : 0.0;
                            if (v >= 0) posSum += v;
                            else negSum += v;
                        }
                        if (GeometryHelper.IsFinite(posSum) && posSum > dataMax) dataMax = posSum;
                        if (GeometryHelper.IsFinite(negSum) && negSum < dataMin) dataMin = negSum;
                    }
                    else
                    {
                        double acc = 0.0;
                        for (int si = 0; si < chart.Series.Count; si++)
                        {
                            var s = chart.Series[si];
                            double v = ci < s.Values.Count ? TextLayoutHelper.SafeNum(s.Values[ci]) : 0.0;
                            acc += v;
                            if (GeometryHelper.IsFinite(acc) && acc > dataMax) dataMax = acc;
                            if (GeometryHelper.IsFinite(acc) && acc < dataMin) dataMin = acc;
                        }
                    }
                }
            }
            else
            {
                for (int si = 0; si < chart.Series.Count; si++)
                {
                    var vals = chart.Series[si].Values;
                    for (int vi = 0; vi < vals.Count; vi++)
                    {
                        double v = TextLayoutHelper.SafeNum(vals[vi]);
                        if (v > dataMax) dataMax = v;
                        if (v < dataMin) dataMin = v;
                    }
                }
            }

            ComputeNiceAxisRange(
                dataMin,
                dataMax,
                chart.HasYMin,
                TextLayoutHelper.SafeNum(chart.YMin),
                chart.HasYMax,
                TextLayoutHelper.SafeNum(chart.YMax, 10.0),
                TextLayoutHelper.SafeNum(chart.YInterval),
                out double vMin,
                out double vMax,
                out double vStep);

            var legItems = BuildSeriesLegendItems(chart);
            double legSize = ComputeChartLegendReserve(
                chart,
                baseFs,
                legItems,
                w,
                tf,
                pixelsPerDip,
                out bool legBottom,
                out bool legTop,
                out bool legRight);

            bool hasNonEmptyCats = false;
            for (int i = 0; i < chart.Categories.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(chart.Categories[i]))
                {
                    hasNonEmptyCats = true;
                    break;
                }
            }

            double padL = chart.ShowYAxis ? Math.Max(34.0, baseFs * (horizontalBars ? 5.5 : 3.7)) : 12.0;
            double padR = 15.0 + (legRight ? legSize : 0.0);
            double padT = (reserveTopDataLabels ? baseFs * 1.9 : 16.0) + (legTop ? legSize : 0.0);
            double padB = ((chart.ShowXAxis && (horizontalBars || hasNonEmptyCats)) ? baseFs * 2.15 : 10.0) + (legBottom ? legSize : 0.0);
            var plot = new Rect(padL, padT, Math.Max(16.0, w - padL - padR), Math.Max(16.0, h - padT - padB));

            layout = new CartesianChartLayout
            {
                CatCount = catCount,
                IsStacked = isStacked,
                VMin = vMin,
                VMax = vMax,
                VStep = vStep,
                VRange = Math.Max(1e-6, vMax - vMin),
                PadL = padL,
                Plot = plot,
                LegendItems = legItems,
                LegendSize = legSize,
                LegBottom = legBottom,
                LegTop = legTop,
                LegRight = legRight
            };
            return true;
        }

        private static void ComputeNiceAxisRange(
            double dataMin,
            double dataMax,
            bool hasMin,
            double cfgMin,
            bool hasMax,
            double cfgMax,
            double cfgInterval,
            out double yMin,
            out double yMax,
            out double step)
        {
            double safeDataMin = TextLayoutHelper.SafeNum(dataMin);
            double safeDataMax = TextLayoutHelper.SafeNum(dataMax);
            double safeCfgMin = TextLayoutHelper.SafeNum(cfgMin);
            double safeCfgMax = TextLayoutHelper.SafeNum(cfgMax, 10.0);
            double safeCfgInterval = TextLayoutHelper.SafeNum(cfgInterval);

            yMin = hasMin ? safeCfgMin : Math.Min(0.0, safeDataMin);
            yMax = hasMax ? safeCfgMax : Math.Max(safeDataMax, yMin + 1.0);
            if (!GeometryHelper.IsFinite(yMin) || !GeometryHelper.IsFinite(yMax) || yMax <= yMin)
            {
                if (!GeometryHelper.IsFinite(yMin))
                    yMin = 0.0;
                yMax = yMin + 10.0;
                if (!GeometryHelper.IsFinite(yMax) || yMax <= yMin)
                {
                    yMin = 0.0;
                    yMax = 10.0;
                }
            }

            double span = yMax - yMin;
            if (!GeometryHelper.IsFinite(span) || !(span > 0.0))
            {
                yMin = 0.0;
                yMax = 10.0;
                span = 10.0;
            }

            if (safeCfgInterval > 1e-6 && span / safeCfgInterval <= 24)
            {
                step = safeCfgInterval;
                return;
            }

            double rawStep = span / 5.0;
            double mag = Math.Pow(10.0, Math.Floor(Math.Log10(Math.Max(1e-9, rawStep))));
            double norm = rawStep / mag;
            double nice = norm <= 1.0 ? 1.0 : (norm <= 2.0 ? 2.0 : (norm <= 5.0 ? 5.0 : 10.0));
            step = nice * mag;

            if (!GeometryHelper.IsFinite(step) || !(step > 0.0))
            {
                yMin = 0.0;
                yMax = 10.0;
                step = 2.0;
                return;
            }

            if (!hasMax)
            {
                double roundedMax = Math.Ceiling(yMax / step) * step;
                if (GeometryHelper.IsFinite(roundedMax) && roundedMax >= yMax)
                    yMax = roundedMax;
            }
            if (!hasMin && yMin < 0)
            {
                double roundedMin = Math.Floor(yMin / step) * step;
                if (GeometryHelper.IsFinite(roundedMin) && roundedMin <= yMin)
                    yMin = roundedMin;
            }

            if (!GeometryHelper.IsFinite(yMin) || !GeometryHelper.IsFinite(yMax) ||
                !GeometryHelper.IsFinite(yMax - yMin) || !(yMax > yMin) ||
                !GeometryHelper.IsFinite(step) || !(step > 0.0))
            {
                yMin = 0.0;
                yMax = 10.0;
                step = 2.0;
            }
        }

        private static void DrawVerticalValueAxisAndGrid(
            DrawingContext dc,
            EddxChartData chart,
            CartesianChartLayout layout,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            Pen axisPen,
            Pen gridPen,
            double pixelsPerDip)
        {
            Rect plot = layout.Plot;
            double rawSteps = layout.VStep > 0.0 ? Math.Round(layout.VRange / layout.VStep) : 1.0;
            int steps = GeometryHelper.IsFinite(rawSteps) ? (int)TextLayoutHelper.Clamp(rawSteps, 1.0, 16.0) : 1;
            for (int k = 0; k <= steps; k++)
            {
                double val = layout.VMin + k * layout.VStep;
                if (val > layout.VMax + 1e-6)
                    break;
                double y = plot.Bottom - ((val - layout.VMin) / layout.VRange) * plot.Height;
                if (k > 0 && chart.ShowYGridLines)
                    dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                if (chart.ShowYAxis)
                {
                    if (chart.ShowYAxisTick)
                        dc.DrawLine(axisPen, new Point(plot.Left - 4, y), new Point(plot.Left, y));
                    string lbl = val.ToString("0.#", CultureInfo.InvariantCulture);
                    DrawChartText(
                        dc,
                        lbl,
                        new Rect(2, y - baseFs * 0.75, Math.Max(2.0, layout.PadL - 8), baseFs * 1.5),
                        tf,
                        baseFs * 0.9,
                        axisBrush,
                        TextAlignment.Right,
                        pixelsPerDip);
                }
            }

            if (chart.ShowYAxis && chart.ShowYAxisLine)
                dc.DrawLine(axisPen, new Point(plot.Left, plot.Top), new Point(plot.Left, plot.Bottom));
            if (chart.ShowXAxis && chart.ShowXAxisLine)
                dc.DrawLine(axisPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));
        }

        private static void DrawHorizontalValueAxisAndGrid(
            DrawingContext dc,
            EddxChartData chart,
            CartesianChartLayout layout,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            Pen axisPen,
            Pen gridPen,
            double pixelsPerDip)
        {
            Rect plot = layout.Plot;
            double rawSteps = layout.VStep > 0.0 ? Math.Round(layout.VRange / layout.VStep) : 1.0;
            int steps = GeometryHelper.IsFinite(rawSteps) ? (int)TextLayoutHelper.Clamp(rawSteps, 1.0, 12.0) : 1;
            for (int k = 0; k <= steps; k++)
            {
                double val = layout.VMin + k * layout.VStep;
                if (val > layout.VMax + 1e-6)
                    break;
                double x = plot.Left + ((val - layout.VMin) / layout.VRange) * plot.Width;
                if (k > 0 && chart.ShowYGridLines)
                    dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
                if (chart.ShowXAxis)
                {
                    DrawChartText(
                        dc,
                        val.ToString("0.#", CultureInfo.InvariantCulture),
                        new Rect(x - 24, plot.Bottom + 3, 48, baseFs * 1.6),
                        tf,
                        baseFs * 0.85,
                        axisBrush,
                        TextAlignment.Center,
                        pixelsPerDip);
                }
            }

            if (chart.ShowYAxis && chart.ShowYAxisLine)
                dc.DrawLine(axisPen, new Point(plot.Left, plot.Top), new Point(plot.Left, plot.Bottom));
            if (chart.ShowXAxis && chart.ShowXAxisLine)
                dc.DrawLine(axisPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));
        }

        private static void DrawCategoryXAxis(
            DrawingContext dc,
            EddxChartData chart,
            CartesianChartLayout layout,
            bool autoSkipCrampedLabels,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            Pen axisPen,
            Pen gridPen,
            double pixelsPerDip)
        {
            if (!chart.ShowXAxis)
                return;

            Rect plot = layout.Plot;
            double slotW = plot.Width / Math.Max(1, layout.CatCount);
            int labelStep = autoSkipCrampedLabels
                ? Math.Max(1, (int)Math.Ceiling(40.0 / Math.Max(1.0, slotW)))
                : 1;

            for (int ci = 0; ci < layout.CatCount; ci++)
            {
                double cx = plot.Left + (ci + 0.5) * slotW;
                if (chart.ShowXAxisTick)
                    dc.DrawLine(axisPen, new Point(cx, plot.Bottom), new Point(cx, plot.Bottom + 4));
                if (autoSkipCrampedLabels && chart.ShowXGridLines)
                    dc.DrawLine(gridPen, new Point(cx, plot.Top), new Point(cx, plot.Bottom));
                if (ci % labelStep == 0 && ci < chart.Categories.Count && !string.IsNullOrEmpty(chart.Categories[ci]))
                {
                    double boxW = autoSkipCrampedLabels ? (slotW * labelStep) : (slotW + 4.0);
                    DrawChartText(
                        dc,
                        chart.Categories[ci],
                        new Rect(cx - boxW * 0.5, plot.Bottom + 4, boxW, baseFs * 1.8),
                        tf,
                        baseFs * (autoSkipCrampedLabels ? 0.85 : 0.9),
                        axisBrush,
                        TextAlignment.Center,
                        pixelsPerDip);
                }
            }
        }

        private static double ComputeChartLegendReserve(
            EddxChartData chart,
            double baseFs,
            List<(string Name, Color Color)> items,
            double chartW,
            Typeface tf,
            double pixelsPerDip,
            out bool legendAtBottom,
            out bool legendAtTop,
            out bool legendAtRight)
        {
            legendAtBottom = false;
            legendAtTop = false;
            legendAtRight = false;
            if (!chart.ShowLegend)
                return 0.0;

            string top = (chart.LegendTop ?? "bottom").Trim();
            string left = (chart.LegendLeft ?? "center").Trim();
            string right = (chart.LegendRight ?? string.Empty).Trim();
            string orient = (chart.LegendOrient ?? "horizontal").Trim();
            double rawLegFs = TextLayoutHelper.SafeNum(chart.LegendFontSize);
            double legFs = TextLayoutHelper.SafePositiveFontSize(
                rawLegFs > 4.0 ? TextLayoutHelper.Clamp(rawLegFs * 0.85, 8.5, 13.5) : baseFs * 0.9,
                10.0);

            if (string.Equals(orient, "vertical", StringComparison.OrdinalIgnoreCase) &&
                (!string.IsNullOrEmpty(right) ||
                 string.Equals(left, "right", StringComparison.OrdinalIgnoreCase) ||
                 left.EndsWith("%", StringComparison.OrdinalIgnoreCase)))
            {
                legendAtRight = true;
                double maxW = 64.0;
                if (items != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (string.IsNullOrEmpty(items[i].Name))
                            continue;
                        var ft = new FormattedText(
                            items[i].Name,
                            CultureInfo.CurrentUICulture,
                            FlowDirection.LeftToRight,
                            tf,
                            legFs,
                            Brushes.Black,
                            pixelsPerDip);
                        if (ft.WidthIncludingTrailingWhitespace + 22.0 > maxW)
                            maxW = ft.WidthIncludingTrailingWhitespace + 22.0;
                    }
                }
                return Math.Min(Math.Max(90.0, chartW * 0.34), Math.Max(78.0, maxW));
            }

            if (string.Equals(top, "top", StringComparison.OrdinalIgnoreCase))
            {
                legendAtTop = true;
                return Math.Max(20.0, legFs * 2.1);
            }

            legendAtBottom = true;
            return Math.Max(20.0, legFs * 2.1);
        }

        private static void DrawCartesianLegendIfEnabled(
            DrawingContext dc,
            EddxChartData chart,
            CartesianChartLayout layout,
            double w,
            double h,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            double pixelsPerDip)
        {
            if (!chart.ShowLegend)
                return;

            Rect plot = layout.Plot;
            double safeLegSize = Math.Max(0.0, TextLayoutHelper.SafeNum(layout.LegendSize));
            Rect legRect = layout.LegRight
                ? new Rect(plot.Right + 8, plot.Top, Math.Max(10, w - plot.Right - 10), plot.Height)
                : (layout.LegTop
                    ? new Rect(4, 2, Math.Max(10, w - 8), safeLegSize)
                    : new Rect(4, Math.Max(0, h - safeLegSize - 2), Math.Max(10, w - 8), safeLegSize));

            DrawEDChartLegend(dc, chart, layout.LegendItems, legRect, layout.LegRight, tf, baseFs * 0.9, axisBrush, pixelsPerDip);
        }

        private static void DrawEDChartLegend(
            DrawingContext dc,
            EddxChartData chart,
            List<(string Name, Color Color)> items,
            Rect area,
            bool vertical,
            Typeface fallbackTf,
            double fallbackFs,
            Brush textBrush,
            double pixelsPerDip)
        {
            if (items == null ||
                items.Count == 0 ||
                !(area.Width >= 12.0) ||
                !(area.Height >= 10.0) ||
                !GeometryHelper.IsFinite(area.Width) ||
                !GeometryHelper.IsFinite(area.Height))
            {
                return;
            }

            var tf = !string.IsNullOrWhiteSpace(chart?.LegendFontFamily)
                ? RenderResourceCache.GetTypeface(chart.LegendFontFamily, FontStyles.Normal, FontWeights.Normal)
                : fallbackTf;
            double rawLegFs = chart != null ? TextLayoutHelper.SafeNum(chart.LegendFontSize) : 0.0;
            double fontSize = TextLayoutHelper.SafePositiveFontSize(
                rawLegFs > 4.0 ? TextLayoutHelper.Clamp(rawLegFs * 0.85, 8.5, 13.5) : fallbackFs,
                10.0);
            bool circleIcon = string.Equals(chart?.LegendIcon, "circle", StringComparison.OrdinalIgnoreCase);

            double boxW = circleIcon ? 9.0 : 12.0;
            double boxH = circleIcon ? 9.0 : 8.0;
            const double gap = 12.0;

            void DrawSwatch(Color col, double sx, double sy)
            {
                var br = RenderResourceCache.GetFrozenBrush(col);
                if (circleIcon)
                    dc.DrawEllipse(br, null, new Point(sx + boxW * 0.5, sy + boxH * 0.5), boxW * 0.5, boxH * 0.5);
                else
                    dc.DrawRoundedRectangle(br, null, new Rect(sx, sy, boxW, boxH), 1.5, 1.5);
            }

            if (vertical)
            {
                double rowH = Math.Max(16.0, fontSize * 1.65);
                double y = area.Top + 4.0;
                double textMaxW = Math.Max(16.0, area.Width - boxW - 8.0);
                for (int i = 0; i < items.Count; i++)
                {
                    if (y + rowH * 0.6 > area.Bottom + 4)
                        break;
                    string label = items[i].Name ?? string.Empty;
                    var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, fontSize, textBrush, pixelsPerDip)
                    {
                        MaxTextWidth = textMaxW,
                        MaxLineCount = 2,
                        Trimming = TextTrimming.CharacterEllipsis
                    };
                    double itemH = Math.Max(rowH, ft.Height + 4.0);
                    DrawSwatch(items[i].Color, area.Left + 2, y + (Math.Min(rowH, itemH) - boxH) * 0.5);
                    dc.DrawText(ft, new Point(area.Left + boxW + 6, y + Math.Max(0, (itemH - ft.Height) * 0.5)));
                    y += itemH;
                }
                return;
            }

            double totalW = 0.0;
            var widths = new double[items.Count];
            double perItemMaxW = Math.Max(60.0, Math.Min(220.0, (area.Width - items.Count * (boxW + gap)) / Math.Max(1, items.Count) + 40.0));
            for (int i = 0; i < items.Count; i++)
            {
                string nm = items[i].Name ?? string.Empty;
                if (string.IsNullOrEmpty(nm))
                {
                    widths[i] = boxW + 2.0;
                }
                else
                {
                    var ft = new FormattedText(nm, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, fontSize, textBrush, pixelsPerDip);
                    widths[i] = boxW + 4.0 + Math.Min(perItemMaxW, ft.WidthIncludingTrailingWhitespace);
                }
                totalW += widths[i] + (i > 0 ? gap : 0);
            }

            double x = area.Left + Math.Max(4.0, (area.Width - totalW) * 0.5);
            double cy = area.Top + area.Height * 0.5;
            for (int i = 0; i < items.Count; i++)
            {
                if (x > area.Right - 10)
                    break;
                DrawSwatch(items[i].Color, x, cy - boxH * 0.5);
                if (!string.IsNullOrEmpty(items[i].Name))
                {
                    double textW = Math.Max(8.0, Math.Min(perItemMaxW, area.Right - (x + boxW + 4.0)));
                    DrawChartText(
                        dc,
                        items[i].Name,
                        new Rect(x + boxW + 4.0, area.Top, textW, area.Height),
                        tf,
                        fontSize,
                        textBrush,
                        TextAlignment.Left,
                        pixelsPerDip);
                }
                x += widths[i] + gap;
            }
        }

        // =========================================================================
        // 1. Vertical Column & Horizontal Bar Sub-Renderers
        // =========================================================================

        private static void RenderVerticalColumnChart(
            DrawingContext dc,
            EddxChartData chart,
            double w,
            double h,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            Pen axisPen,
            Pen gridPen,
            double pixelsPerDip)
        {
            bool anyTopLabel = false;
            for (int i = 0; i < chart.Series.Count; i++)
            {
                if (chart.Series[i].ShowLabel &&
                    !string.Equals(chart.Series[i].LabelPosition, "inside", StringComparison.OrdinalIgnoreCase))
                {
                    anyTopLabel = true;
                    break;
                }
            }

            if (!TryPrepareCartesianLayout(
                    chart,
                    w,
                    h,
                    horizontalBars: false,
                    signedStackAccumulation: true,
                    reserveTopDataLabels: anyTopLabel,
                    tf,
                    baseFs,
                    pixelsPerDip,
                    out var layout))
            {
                return;
            }

            DrawVerticalValueAxisAndGrid(dc, chart, layout, tf, baseFs, axisBrush, axisPen, gridPen, pixelsPerDip);

            Rect plot = layout.Plot;
            double slotW = plot.Width / layout.CatCount;
            double gapPct = chart.Series.Count > 0
                ? TextLayoutHelper.Clamp(chart.Series[0].BarCategoryGapPercent, 0.0, 80.0) / 100.0
                : 0.3;
            double groupW = Math.Max(2.0, slotW * (1.0 - gapPct));
            double baseZeroY = TextLayoutHelper.Clamp(
                plot.Bottom - ((0.0 - layout.VMin) / layout.VRange) * plot.Height,
                plot.Top,
                plot.Bottom);
            Pen stackBorderPen = gapPct <= 0.02 ? WpfBrushPenFactory.CreateSolidPen(Colors.White, 0.8) : null;

            for (int ci = 0; ci < layout.CatCount; ci++)
            {
                double slotX = plot.Left + ci * slotW;
                double gx = slotX + (slotW - groupW) * 0.5;

                if (layout.IsStacked)
                {
                    double posAcc = 0.0;
                    double negAcc = 0.0;
                    for (int si = 0; si < chart.Series.Count; si++)
                    {
                        var ser = chart.Series[si];
                        double val = ci < ser.Values.Count ? TextLayoutHelper.SafeNum(ser.Values[ci]) : 0.0;
                        if (Math.Abs(val) < 1e-9)
                            continue;
                        double y0;
                        double y1;
                        if (val >= 0)
                        {
                            y0 = plot.Bottom - ((posAcc - layout.VMin) / layout.VRange) * plot.Height;
                            posAcc += val;
                            y1 = plot.Bottom - ((posAcc - layout.VMin) / layout.VRange) * plot.Height;
                        }
                        else
                        {
                            y0 = plot.Bottom - ((negAcc - layout.VMin) / layout.VRange) * plot.Height;
                            negAcc += val;
                            y1 = plot.Bottom - ((negAcc - layout.VMin) / layout.VRange) * plot.Height;
                        }

                        if (!GeometryHelper.IsFinite(y0) || !GeometryHelper.IsFinite(y1))
                            continue;
                        double barH = Math.Abs(y0 - y1);
                        if (!GeometryHelper.IsFinite(barH))
                            continue;
                        var col = GetChartSeriesColor(ser.Color, si);
                        var barRect = new Rect(gx, Math.Min(y0, y1), groupW, Math.Max(0.5, barH));
                        dc.DrawRectangle(RenderResourceCache.GetFrozenBrush(col), stackBorderPen, barRect);

                        if (ser.ShowLabel)
                            DrawBarDataLabel(dc, FormatChartValue(val, chart), barRect, col, ser.LabelPosition, tf, baseFs * 0.85, axisBrush, pixelsPerDip);
                    }
                }
                else
                {
                    int nSer = chart.Series.Count;
                    double barGapFrac = nSer > 1
                        ? TextLayoutHelper.Clamp(chart.Series[0].BarGapPercent, 0.0, 80.0) / 100.0
                        : 0.0;
                    double bw = Math.Max(1.5, groupW / (nSer + (nSer - 1) * barGapFrac));
                    double innerGap = bw * barGapFrac;
                    for (int si = 0; si < nSer; si++)
                    {
                        var ser = chart.Series[si];
                        double val = ci < ser.Values.Count ? TextLayoutHelper.SafeNum(ser.Values[ci]) : 0.0;
                        if (Math.Abs(val) < 1e-9)
                            continue;
                        double bx = gx + si * (bw + innerGap);
                        double vy = plot.Bottom - ((val - layout.VMin) / layout.VRange) * plot.Height;
                        if (!GeometryHelper.IsFinite(vy))
                            continue;
                        double barH = Math.Abs(baseZeroY - vy);
                        if (!GeometryHelper.IsFinite(barH))
                            continue;
                        var col = GetChartSeriesColor(ser.Color, si);
                        var barRect = new Rect(bx, Math.Min(baseZeroY, vy), bw, Math.Max(0.5, barH));
                        dc.DrawRectangle(RenderResourceCache.GetFrozenBrush(col), null, barRect);

                        if (ser.ShowLabel)
                            DrawBarDataLabel(dc, FormatChartValue(val, chart), barRect, col, ser.LabelPosition, tf, baseFs * 0.85, axisBrush, pixelsPerDip);
                    }
                }
            }

            DrawCategoryXAxis(dc, chart, layout, autoSkipCrampedLabels: false, tf, baseFs, axisBrush, axisPen, gridPen, pixelsPerDip);
            DrawCartesianLegendIfEnabled(dc, chart, layout, w, h, tf, baseFs, axisBrush, pixelsPerDip);
        }

        private static void RenderHorizontalBarChart(
            DrawingContext dc,
            EddxChartData chart,
            double w,
            double h,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            Pen axisPen,
            Pen gridPen,
            double pixelsPerDip)
        {
            if (!TryPrepareCartesianLayout(
                    chart,
                    w,
                    h,
                    horizontalBars: true,
                    signedStackAccumulation: true,
                    reserveTopDataLabels: false,
                    tf,
                    baseFs,
                    pixelsPerDip,
                    out var layout))
            {
                return;
            }

            DrawHorizontalValueAxisAndGrid(dc, chart, layout, tf, baseFs, axisBrush, axisPen, gridPen, pixelsPerDip);

            Rect plot = layout.Plot;
            double slotH = plot.Height / layout.CatCount;
            double gapPct = chart.Series.Count > 0
                ? TextLayoutHelper.Clamp(chart.Series[0].BarCategoryGapPercent, 0.0, 80.0) / 100.0
                : 0.3;
            double groupH = Math.Max(2.0, slotH * (1.0 - gapPct));

            for (int ci = 0; ci < layout.CatCount; ci++)
            {
                double sy = plot.Top + ci * slotH;
                double gy = sy + (slotH - groupH) * 0.5;
                if (layout.IsStacked)
                {
                    double acc = 0.0;
                    for (int si = 0; si < chart.Series.Count; si++)
                    {
                        var ser = chart.Series[si];
                        double val = ci < ser.Values.Count ? TextLayoutHelper.SafeNum(ser.Values[ci]) : 0.0;
                        if (Math.Abs(val) < 1e-9)
                            continue;
                        double x0 = plot.Left + ((acc - layout.VMin) / layout.VRange) * plot.Width;
                        acc += val;
                        double x1 = plot.Left + ((acc - layout.VMin) / layout.VRange) * plot.Width;
                        if (!GeometryHelper.IsFinite(x0) || !GeometryHelper.IsFinite(x1))
                            continue;
                        double segW = Math.Abs(x1 - x0);
                        if (!GeometryHelper.IsFinite(segW))
                            continue;
                        var col = GetChartSeriesColor(ser.Color, si);
                        dc.DrawRectangle(
                            RenderResourceCache.GetFrozenBrush(col),
                            null,
                            new Rect(Math.Min(x0, x1), gy, Math.Max(0.5, segW), groupH));
                    }
                }
                else
                {
                    double barH = Math.Max(1.5, groupH / Math.Max(1, chart.Series.Count));
                    for (int si = 0; si < chart.Series.Count; si++)
                    {
                        var ser = chart.Series[si];
                        double val = ci < ser.Values.Count ? TextLayoutHelper.SafeNum(ser.Values[ci]) : 0.0;
                        double rawBw = ((val - layout.VMin) / layout.VRange) * plot.Width;
                        double bw = Math.Max(0.0, TextLayoutHelper.SafeNum(rawBw));
                        var col = GetChartSeriesColor(ser.Color, si);
                        dc.DrawRectangle(
                            RenderResourceCache.GetFrozenBrush(col),
                            null,
                            new Rect(plot.Left, gy + si * barH, bw, Math.Max(1.0, barH - 1.0)));
                    }
                }

                if (ci < chart.Categories.Count && !string.IsNullOrEmpty(chart.Categories[ci]))
                {
                    DrawChartText(
                        dc,
                        chart.Categories[ci],
                        new Rect(2, sy, Math.Max(2.0, layout.PadL - 7), slotH),
                        tf,
                        baseFs * 0.9,
                        axisBrush,
                        TextAlignment.Right,
                        pixelsPerDip);
                }
            }

            DrawCartesianLegendIfEnabled(dc, chart, layout, w, h, tf, baseFs, axisBrush, pixelsPerDip);
        }

        private static void DrawBarDataLabel(
            DrawingContext dc,
            string lbl,
            Rect barRect,
            Color barCol,
            string pos,
            Typeface tf,
            double fontSize,
            Brush axisBrush,
            double pixelsPerDip)
        {
            if (string.IsNullOrEmpty(lbl))
                return;
            bool inside = string.Equals(pos, "inside", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(pos, "insideTop", StringComparison.OrdinalIgnoreCase);
            if (inside && barRect.Height >= fontSize * 1.15)
            {
                double lum = 0.299 * barCol.R + 0.587 * barCol.G + 0.114 * barCol.B;
                DrawChartText(dc, lbl, barRect, tf, fontSize, lum < 155 ? Brushes.White : axisBrush, TextAlignment.Center, pixelsPerDip);
            }
            else
            {
                double lblW = Math.Max(barRect.Width + 14.0, 36.0);
                double lx = barRect.X + (barRect.Width - lblW) * 0.5;
                DrawChartText(
                    dc,
                    lbl,
                    new Rect(lx, Math.Max(0, barRect.Top - fontSize * 1.45), lblW, fontSize * 1.35),
                    tf,
                    fontSize,
                    axisBrush,
                    TextAlignment.Center,
                    pixelsPerDip);
            }
        }

        // =========================================================================
        // 2. Line, Area & Scatter Sub-Renderer
        // =========================================================================

        private static void RenderLineAreaChart(
            DrawingContext dc,
            EddxChartData chart,
            ChartMainKind kind,
            double w,
            double h,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            Pen axisPen,
            Pen gridPen,
            double pixelsPerDip)
        {
            if (!TryPrepareCartesianLayout(
                    chart,
                    w,
                    h,
                    horizontalBars: false,
                    signedStackAccumulation: false,
                    reserveTopDataLabels: false,
                    tf,
                    baseFs,
                    pixelsPerDip,
                    out var layout))
            {
                return;
            }

            DrawVerticalValueAxisAndGrid(dc, chart, layout, tf, baseFs, axisBrush, axisPen, gridPen, pixelsPerDip);
            DrawCategoryXAxis(dc, chart, layout, autoSkipCrampedLabels: true, tf, baseFs, axisBrush, axisPen, gridPen, pixelsPerDip);

            Rect plot = layout.Plot;
            double slotW = plot.Width / Math.Max(1, layout.CatCount);
            double baseZeroY = TextLayoutHelper.Clamp(
                plot.Bottom - ((0.0 - layout.VMin) / layout.VRange) * plot.Height,
                plot.Top,
                plot.Bottom);
            double[] stackAcc = layout.IsStacked ? new double[layout.CatCount] : null;
            List<Point> prevStackPts = null;

            for (int si = 0; si < chart.Series.Count; si++)
            {
                var ser = chart.Series[si];
                if (ser.Values.Count == 0)
                    continue;
                var col = GetChartSeriesColor(ser.Color, si);
                var pts = new List<Point>(ser.Values.Count);
                for (int ci = 0; ci < ser.Values.Count; ci++)
                {
                    double v = TextLayoutHelper.SafeNum(ser.Values[ci]);
                    if (layout.IsStacked && !string.IsNullOrEmpty(ser.Stack) && ci < stackAcc.Length)
                    {
                        stackAcc[ci] += v;
                        v = stackAcc[ci];
                    }
                    double x = plot.Left + (ci + 0.5) * slotW;
                    double y = plot.Bottom - ((v - layout.VMin) / layout.VRange) * plot.Height;
                    pts.Add(new Point(x, y));
                }

                List<Point> pathPts = BuildLineSeriesPoints(pts, ser.Step);
                bool hasArea = ser.HasAreaFill || kind == ChartMainKind.Area;
                bool isScatterOnly = kind == ChartMainKind.Scatter && !string.Equals(ser.Type, "line", StringComparison.OrdinalIgnoreCase);

                if (!isScatterOnly && hasArea && pathPts.Count >= 2)
                {
                    DrawAreaSeriesFill(dc, ser, pathPts, prevStackPts, pts.Count, layout.IsStacked, baseZeroY, col);
                }

                if (!isScatterOnly && pathPts.Count >= 2)
                {
                    var lineSg = new StreamGeometry();
                    using (var lctx = lineSg.Open())
                    {
                        lctx.BeginFigure(pathPts[0], false, false);
                        EmitLineSegments(lctx, pathPts, ser.Smooth && string.IsNullOrEmpty(ser.Step), isStroked: true);
                    }
                    lineSg.Freeze();
                    double strokeW = TextLayoutHelper.Clamp(ser.LineWidth > 0.1 ? Math.Max(1.4, ser.LineWidth) : 2.0, 1.0, 4.0);
                    dc.DrawGeometry(null, WpfBrushPenFactory.CreateSolidPen(col, strokeW), lineSg);
                }

                if (isScatterOnly ||
                    (ser.ShowSymbol && ser.SymbolSize >= 0.5 && !string.Equals(ser.Symbol, "none", StringComparison.OrdinalIgnoreCase)))
                {
                    double r = TextLayoutHelper.Clamp(ser.SymbolSize * 0.5, 2.2, 5.5);
                    for (int i = 0; i < pts.Count; i++)
                        DrawChartSymbol(dc, pts[i], r, isScatterOnly ? "circle" : ser.Symbol, col);
                }

                if (ser.ShowLabel)
                {
                    double lblFs = Math.Max(7.5, baseFs * 0.82);
                    bool below = string.Equals(ser.LabelPosition, "bottom", StringComparison.OrdinalIgnoreCase);
                    var lblBrush = RenderResourceCache.GetFrozenBrush(WpfBrushPenFactory.DarkenColor(col, 0.72));
                    for (int i = 0; i < pts.Count && i < ser.Values.Count; i++)
                    {
                        string txtVal = FormatChartValue(ser.Values[i], chart);
                        if (string.IsNullOrEmpty(txtVal))
                            continue;
                        double ly = below ? (pts[i].Y + 5.0) : (pts[i].Y - lblFs * 1.45 - 3.0);
                        ly = TextLayoutHelper.Clamp(ly, 1.0, plot.Bottom - lblFs * 1.2);
                        DrawChartText(dc, txtVal, new Rect(pts[i].X - 24, ly, 48, lblFs * 1.35), tf, lblFs, lblBrush, TextAlignment.Center, pixelsPerDip);
                    }
                }

                if (layout.IsStacked && !string.IsNullOrEmpty(ser.Stack))
                    prevStackPts = pathPts;
            }

            DrawCartesianLegendIfEnabled(dc, chart, layout, w, h, tf, baseFs, axisBrush, pixelsPerDip);
        }

        private static void DrawAreaSeriesFill(
            DrawingContext dc,
            EddxChartSeries ser,
            List<Point> pathPts,
            List<Point> prevStackPts,
            int rawPtCount,
            bool isStacked,
            double baseZeroY,
            Color col)
        {
            var areaSg = new StreamGeometry();
            using (var actx = areaSg.Open())
            {
                bool smooth = ser.Smooth && string.IsNullOrEmpty(ser.Step);
                if (isStacked && prevStackPts != null && prevStackPts.Count == rawPtCount)
                {
                    actx.BeginFigure(pathPts[0], true, true);
                    EmitLineSegments(actx, pathPts, smooth, isStroked: false);
                    for (int i = prevStackPts.Count - 1; i >= 0; i--)
                        actx.LineTo(prevStackPts[i], false, false);
                }
                else
                {
                    actx.BeginFigure(new Point(pathPts[0].X, baseZeroY), true, true);
                    actx.LineTo(pathPts[0], false, false);
                    EmitLineSegments(actx, pathPts, smooth, isStroked: false);
                    actx.LineTo(new Point(pathPts[pathPts.Count - 1].X, baseZeroY), false, false);
                }
            }
            areaSg.Freeze();
            byte alpha = (byte)TextLayoutHelper.Clamp(Math.Round((ser.AreaOpacity > 0 ? ser.AreaOpacity : 0.45) * 255.0), 25, 210);
            dc.DrawGeometry(RenderResourceCache.GetFrozenBrush(Color.FromArgb(alpha, col.R, col.G, col.B)), null, areaSg);
        }

        private static List<Point> BuildLineSeriesPoints(List<Point> pts, string stepMode)
        {
            if (string.IsNullOrEmpty(stepMode) || pts.Count < 2)
                return pts;

            var expanded = new List<Point>(pts.Count * 2) { pts[0] };
            for (int i = 1; i < pts.Count; i++)
            {
                Point prev = pts[i - 1];
                Point curr = pts[i];
                if (string.Equals(stepMode, "start", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(stepMode, "true", StringComparison.OrdinalIgnoreCase))
                {
                    expanded.Add(new Point(prev.X, curr.Y));
                    expanded.Add(curr);
                }
                else if (string.Equals(stepMode, "end", StringComparison.OrdinalIgnoreCase))
                {
                    expanded.Add(new Point(curr.X, prev.Y));
                    expanded.Add(curr);
                }
                else if (string.Equals(stepMode, "middle", StringComparison.OrdinalIgnoreCase))
                {
                    double mx = (prev.X + curr.X) * 0.5;
                    expanded.Add(new Point(mx, prev.Y));
                    expanded.Add(new Point(mx, curr.Y));
                    expanded.Add(curr);
                }
                else
                {
                    expanded.Add(curr);
                }
            }
            return expanded;
        }

        private static void EmitLineSegments(StreamGeometryContext ctx, List<Point> pts, bool smooth, bool isStroked)
        {
            if (pts.Count < 2)
                return;
            if (!smooth || pts.Count == 2)
            {
                for (int i = 1; i < pts.Count; i++)
                    ctx.LineTo(pts[i], isStroked, true);
                return;
            }
            for (int i = 0; i < pts.Count - 1; i++)
            {
                Point p0 = i > 0 ? pts[i - 1] : pts[i];
                Point p1 = pts[i];
                Point p2 = pts[i + 1];
                Point p3 = (i + 2 < pts.Count) ? pts[i + 2] : pts[i + 1];
                var c1 = new Point(p1.X + (p2.X - p0.X) / 6.0, p1.Y + (p2.Y - p0.Y) / 6.0);
                var c2 = new Point(p2.X - (p3.X - p1.X) / 6.0, p2.Y - (p3.Y - p1.Y) / 6.0);
                ctx.BezierTo(c1, c2, p2, isStroked, true);
            }
        }

        private static void DrawChartSymbol(DrawingContext dc, Point center, double r, string symbol, Color col)
        {
            string sym = (symbol ?? "emptyCircle").Trim();
            var fillB = RenderResourceCache.GetFrozenBrush(col);
            if (string.Equals(sym, "emptyCircle", StringComparison.OrdinalIgnoreCase))
            {
                dc.DrawEllipse(Brushes.White, WpfBrushPenFactory.CreateSolidPen(col, 1.5), center, r, r);
            }
            else if (string.Equals(sym, "rect", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(sym, "square", StringComparison.OrdinalIgnoreCase))
            {
                dc.DrawRectangle(fillB, WpfBrushPenFactory.CreateSolidPen(Colors.White, 0.8), new Rect(center.X - r, center.Y - r, r * 2, r * 2));
            }
            else if (string.Equals(sym, "triangle", StringComparison.OrdinalIgnoreCase))
            {
                var tri = new StreamGeometry();
                using (var tctx = tri.Open())
                {
                    tctx.BeginFigure(new Point(center.X, center.Y - r * 1.15), true, true);
                    tctx.LineTo(new Point(center.X + r * 1.05, center.Y + r * 0.85), true, true);
                    tctx.LineTo(new Point(center.X - r * 1.05, center.Y + r * 0.85), true, true);
                }
                tri.Freeze();
                dc.DrawGeometry(fillB, WpfBrushPenFactory.CreateSolidPen(Colors.White, 0.7), tri);
            }
            else if (string.Equals(sym, "diamond", StringComparison.OrdinalIgnoreCase))
            {
                var dia = new StreamGeometry();
                using (var dctx = dia.Open())
                {
                    dctx.BeginFigure(new Point(center.X, center.Y - r * 1.1), true, true);
                    dctx.LineTo(new Point(center.X + r * 1.1, center.Y), true, true);
                    dctx.LineTo(new Point(center.X, center.Y + r * 1.1), true, true);
                    dctx.LineTo(new Point(center.X - r * 1.1, center.Y), true, true);
                }
                dia.Freeze();
                dc.DrawGeometry(fillB, WpfBrushPenFactory.CreateSolidPen(Colors.White, 0.7), dia);
            }
            else
            {
                dc.DrawEllipse(fillB, WpfBrushPenFactory.CreateSolidPen(Colors.White, 1.0), center, r, r);
            }
        }

        // =========================================================================
        // 3. Pie & Doughnut Sub-Renderer
        // =========================================================================

        private static List<EddxChartSlice> ExtractSeriesSlices(EddxChartData chart, EddxChartSeries ser)
        {
            if (ser.Slices.Count > 0)
                return ser.Slices;

            var synthesized = new List<EddxChartSlice>(ser.Values.Count);
            for (int i = 0; i < ser.Values.Count; i++)
            {
                string name = i < chart.Categories.Count && !string.IsNullOrEmpty(chart.Categories[i])
                    ? chart.Categories[i]
                    : ("Item " + (i + 1).ToString(CultureInfo.InvariantCulture));
                synthesized.Add(new EddxChartSlice
                {
                    Name = name,
                    Value = TextLayoutHelper.SafeNum(ser.Values[i])
                });
            }
            return synthesized;
        }

        private static void RenderPieOrDoughnutChart(
            DrawingContext dc,
            EddxChartData chart,
            bool forceDoughnut,
            double w,
            double h,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            double pixelsPerDip)
        {
            var ser = chart.Series[0];
            var slices = ExtractSeriesSlices(chart, ser);
            if (slices.Count == 0)
                return;

            double total = 0.0;
            double maxVal = 0.0;
            bool anySelected = false;
            for (int i = 0; i < slices.Count; i++)
            {
                double v = Math.Max(0, TextLayoutHelper.SafeNum(slices[i].Value));
                total += v;
                if (v > maxVal) maxVal = v;
                if (slices[i].Selected) anySelected = true;
            }
            if (!(total > 1e-9) || !GeometryHelper.IsFinite(total))
                return;

            var legItems = new List<(string Name, Color Color)>(slices.Count);
            for (int i = 0; i < slices.Count; i++)
            {
                string nm = slices[i].Name ?? ("Item " + (i + 1).ToString(CultureInfo.InvariantCulture));
                legItems.Add((nm, GetChartSeriesColor(slices[i].Color, i)));
            }

            double legSize = Math.Max(0.0, TextLayoutHelper.SafeNum(ComputeChartLegendReserve(chart, baseFs, legItems, w, tf, pixelsPerDip, out bool legBottom, out bool legTop, out bool legRight)));
            double availW = Math.Max(0.0, w - (legRight ? legSize : 0));
            double availH = Math.Max(0.0, h - (legTop || legBottom ? legSize : 0));

            double cx = ser.HasCenter ? TextLayoutHelper.Clamp(ser.CenterX, 8.0, Math.Max(8.0, w - 8.0)) : (availW * 0.5);
            double cy = ser.HasCenter ? TextLayoutHelper.Clamp(ser.CenterY, 8.0, Math.Max(8.0, h - 8.0)) : ((legTop ? legSize : 0) + availH * 0.5);

            double maxPossibleR = Math.Max(10.0, Math.Min(Math.Min(cx, w - cx), Math.Min(cy, h - cy)) - 2.0);
            double maxR;
            double innerR = 0.0;
            if (ser.OuterRadius > 0.5)
            {
                maxR = ser.RadiusIsPercent
                    ? Math.Min(availW, availH) * 0.5 * TextLayoutHelper.Clamp(ser.OuterRadius / 100.0, 0.1, 0.96)
                    : Math.Min(ser.OuterRadius, maxPossibleR);
                maxR = Math.Max(1.0, TextLayoutHelper.SafeNum(maxR, 10.0));
                if (ser.InnerRadius > 0.1 && ser.InnerRadius < ser.OuterRadius)
                    innerR = maxR * TextLayoutHelper.Clamp(ser.InnerRadius / ser.OuterRadius, 0.0, 0.85);
            }
            else
            {
                maxR = Math.Max(10.0, Math.Min(availW, availH) * 0.43);
            }

            if (forceDoughnut && innerR <= 1.0)
                innerR = maxR * 0.52;

            if (legBottom && cy + maxR > h - legSize)
            {
                double shiftUp = Math.Min(cy - maxR - 2.0, (cy + maxR) - (h - legSize));
                if (shiftUp > 0) cy -= shiftUp;
                if (cy + maxR > h - legSize)
                    maxR = Math.Max(10.0, h - legSize - cy - 1.0);
                if (innerR > maxR * 0.85) innerR = maxR * 0.55;
            }

            double explodeDist = anySelected ? Math.Min(11.0, maxR * 0.06) : 0.0;
            if (anySelected && maxR + explodeDist > maxPossibleR)
                maxR = Math.Max(10.0, maxPossibleR - explodeDist);

            bool isRose = !string.IsNullOrEmpty(ser.RoseType);
            double curAngleDeg = -TextLayoutHelper.SafeNum(ser.StartAngle, 90.0);
            var sepPen = WpfBrushPenFactory.CreateSolidPen(Colors.White, 1.2);

            for (int i = 0; i < slices.Count; i++)
            {
                double val = Math.Max(0, TextLayoutHelper.SafeNum(slices[i].Value));
                if (val <= 1e-9)
                    continue;
                double sweepDeg = (val / total) * 360.0;
                double sliceOuterR = isRose && maxVal > 0
                    ? innerR + (maxR - innerR) * (0.20 + 0.80 * (val / maxVal))
                    : maxR;
                var col = GetChartSeriesColor(slices[i].Color, i);

                double a0 = curAngleDeg * Math.PI / 180.0;
                double a1 = (curAngleDeg + Math.Min(359.95, sweepDeg)) * Math.PI / 180.0;
                double midA = (a0 + a1) * 0.5;
                bool isLarge = sweepDeg > 180.0;

                double scx = cx + (slices[i].Selected ? explodeDist * Math.Cos(midA) : 0.0);
                double scy = cy + (slices[i].Selected ? explodeDist * Math.Sin(midA) : 0.0);

                var sg = BuildPieSectorGeometry(scx, scy, innerR, sliceOuterR, a0, a1, isLarge);
                dc.DrawGeometry(RenderResourceCache.GetFrozenBrush(col), sepPen, sg);

                if (ser.ShowLabel && sweepDeg >= 16.0)
                {
                    bool outside = string.Equals(ser.LabelPosition, "outside", StringComparison.OrdinalIgnoreCase);
                    double lblR = outside
                        ? (sliceOuterR + baseFs * 1.1)
                        : (innerR > 1.0 ? (innerR + sliceOuterR) * 0.5 : sliceOuterR * 0.62);
                    double lx = scx + lblR * Math.Cos(midA);
                    double ly = scy + lblR * Math.Sin(midA);
                    string txtLbl = chart.IsPercent
                        ? string.Format(CultureInfo.InvariantCulture, "{0:0.#}%", val / total * 100.0)
                        : FormatChartValue(val, chart);
                    double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
                    var lblBrush = outside ? axisBrush : (lum < 155 ? Brushes.White : axisBrush);
                    double lblFs = ser.LabelFontSize > 4.0 ? TextLayoutHelper.Clamp(ser.LabelFontSize * 0.85, 7.5, 13.0) : baseFs * 0.85;
                    DrawChartText(dc, txtLbl, new Rect(lx - 28, ly - lblFs * 0.7, 56, lblFs * 1.4), tf, lblFs, lblBrush, TextAlignment.Center, pixelsPerDip);
                }

                curAngleDeg += sweepDeg;
            }

            if (chart.ShowLegend)
            {
                Rect legRect;
                if (legRight)
                {
                    double legX = Math.Max(cx + maxR * 0.55, w - legSize - 4.0);
                    double legW = Math.Max(40.0, w - legX - 2.0);
                    double legY = string.Equals(chart.LegendTop, "top", StringComparison.OrdinalIgnoreCase)
                        ? 4.0
                        : Math.Max(8.0, (h - slices.Count * 22.0) * 0.5);
                    legRect = new Rect(legX, legY, legW, Math.Max(20.0, h - legY - 4.0));
                }
                else
                {
                    legRect = legTop ? new Rect(4, 2, Math.Max(10, w - 8), legSize) : new Rect(4, Math.Max(0, h - legSize - 2), Math.Max(10, w - 8), legSize);
                }
                DrawEDChartLegend(dc, chart, legItems, legRect, legRight, tf, baseFs * 0.9, axisBrush, pixelsPerDip);
            }
        }

        private static StreamGeometry BuildPieSectorGeometry(
            double scx,
            double scy,
            double innerR,
            double outerR,
            double a0,
            double a1,
            bool isLarge)
        {
            double safeOuterR = Math.Max(0.0, TextLayoutHelper.SafeNum(outerR));
            double safeInnerR = Math.Max(0.0, TextLayoutHelper.SafeNum(innerR));
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                var pOut0 = new Point(scx + safeOuterR * Math.Cos(a0), scy + safeOuterR * Math.Sin(a0));
                var pOut1 = new Point(scx + safeOuterR * Math.Cos(a1), scy + safeOuterR * Math.Sin(a1));
                if (safeInnerR > 1.0)
                {
                    var pIn1 = new Point(scx + safeInnerR * Math.Cos(a1), scy + safeInnerR * Math.Sin(a1));
                    var pIn0 = new Point(scx + safeInnerR * Math.Cos(a0), scy + safeInnerR * Math.Sin(a0));
                    ctx.BeginFigure(pOut0, true, true);
                    ctx.ArcTo(pOut1, new Size(safeOuterR, safeOuterR), 0, isLarge, SweepDirection.Clockwise, true, true);
                    ctx.LineTo(pIn1, true, true);
                    ctx.ArcTo(pIn0, new Size(safeInnerR, safeInnerR), 0, isLarge, SweepDirection.Counterclockwise, true, true);
                }
                else
                {
                    ctx.BeginFigure(new Point(scx, scy), true, true);
                    ctx.LineTo(pOut0, true, true);
                    ctx.ArcTo(pOut1, new Size(safeOuterR, safeOuterR), 0, isLarge, SweepDirection.Clockwise, true, true);
                }
            }
            sg.Freeze();
            return sg;
        }

        // =========================================================================
        // 4. Radar Sub-Renderer
        // =========================================================================

        private static void RenderRadarChart(
            DrawingContext dc,
            EddxChartData chart,
            double w,
            double h,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            Pen gridPen,
            double pixelsPerDip)
        {
            var indicators = chart.RadarIndicators.Count > 0 ? chart.RadarIndicators : chart.Categories;
            int n = indicators.Count;
            if (n < 3)
            {
                for (int i = 0; i < chart.Series.Count; i++)
                {
                    if (chart.Series[i].Values.Count > n)
                        n = chart.Series[i].Values.Count;
                }
                if (n < 3)
                    return;
            }

            double maxVal = TextLayoutHelper.SafeNum(chart.RadarMax);
            for (int si = 0; si < chart.Series.Count; si++)
            {
                var vals = chart.Series[si].Values;
                for (int vi = 0; vi < vals.Count; vi++)
                {
                    double v = TextLayoutHelper.SafeNum(vals[vi]);
                    if (v > maxVal) maxVal = v;
                }
            }
            if (!(maxVal > 1e-6) || !GeometryHelper.IsFinite(maxVal))
                maxVal = 100.0;

            var legItems = BuildSeriesLegendItems(chart, defaultSeriesPrefix: true);
            double legSize = Math.Max(0.0, TextLayoutHelper.SafeNum(ComputeChartLegendReserve(chart, baseFs, legItems, w, tf, pixelsPerDip, out bool legBottom, out bool legTop, out bool legRight)));
            double availW = Math.Max(0.0, w - (legRight ? legSize : 0));
            double availH = Math.Max(0.0, h - (legTop || legBottom ? legSize : 0));
            double cx = chart.HasRadarCenter ? TextLayoutHelper.Clamp(chart.RadarCenterX, 24.0, Math.Max(24.0, w - 24.0)) : (availW * 0.5);
            double cy = chart.HasRadarCenter ? TextLayoutHelper.Clamp(chart.RadarCenterY, 24.0, Math.Max(24.0, h - 24.0)) : ((legTop ? legSize : 0) + availH * 0.5);
            double maxFitR = Math.Max(16.0, Math.Min(availW * 0.36, availH * 0.42));
            double R = chart.RadarRadius > 8.0
                ? Math.Min(chart.RadarRadius, Math.Min(Math.Min(cx, w - cx) - 18.0, Math.Min(cy - 18.0, (h - (legBottom ? legSize : 0)) - cy - 22.0)))
                : maxFitR;
            R = Math.Max(16.0, R);

            DrawRadarWebAndIndicators(dc, chart, indicators, n, cx, cy, R, w, h, tf, baseFs, axisBrush, gridPen, pixelsPerDip);
            DrawRadarSeriesPolygons(dc, chart, n, cx, cy, R, maxVal);

            if (chart.ShowLegend)
            {
                Rect legRect = legRight
                    ? new Rect(availW + 4, 8, Math.Max(10, w - availW - 8), Math.Max(10, h - 16))
                    : (legTop ? new Rect(4, 2, Math.Max(10, w - 8), legSize) : new Rect(4, Math.Max(0, h - legSize - 2), Math.Max(10, w - 8), legSize));
                DrawEDChartLegend(dc, chart, legItems, legRect, legRight, tf, baseFs * 0.9, axisBrush, pixelsPerDip);
            }
        }

        private static void DrawRadarWebAndIndicators(
            DrawingContext dc,
            EddxChartData chart,
            List<string> indicators,
            int n,
            double cx,
            double cy,
            double R,
            double w,
            double h,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            Pen gridPen,
            double pixelsPerDip)
        {
            int rings = (int)TextLayoutHelper.Clamp(chart.RadarSplitNumber > 0 ? chart.RadarSplitNumber : 5, 2, 10);
            bool circular = string.Equals(chart.RadarShape, "circle", StringComparison.OrdinalIgnoreCase);

            for (int r = 1; r <= rings; r++)
            {
                double rad = R * r / rings;
                if (circular)
                {
                    dc.DrawEllipse(null, gridPen, new Point(cx, cy), rad, rad);
                }
                else
                {
                    var ringSg = new StreamGeometry();
                    using (var ctx = ringSg.Open())
                    {
                        for (int i = 0; i < n; i++)
                        {
                            double ang = -Math.PI * 0.5 + i * 2.0 * Math.PI / n;
                            var pt = new Point(cx + rad * Math.Cos(ang), cy + rad * Math.Sin(ang));
                            if (i == 0) ctx.BeginFigure(pt, false, true);
                            else ctx.LineTo(pt, true, true);
                        }
                    }
                    ringSg.Freeze();
                    dc.DrawGeometry(null, gridPen, ringSg);
                }
            }

            double indFs = baseFs * 0.85;
            for (int i = 0; i < n; i++)
            {
                double ang = -Math.PI * 0.5 + i * 2.0 * Math.PI / n;
                double cosA = Math.Cos(ang);
                double sinA = Math.Sin(ang);
                var endPt = new Point(cx + R * cosA, cy + R * sinA);
                dc.DrawLine(gridPen, new Point(cx, cy), endPt);
                if (i < indicators.Count && !string.IsNullOrEmpty(indicators[i]))
                {
                    double boxH = indFs * 2.6;
                    Rect lblRect;
                    TextAlignment lblAlign;
                    if (Math.Abs(cosA) <= 0.25)
                    {
                        double boxW = Math.Max(0.0, Math.Min(160.0, w - 8.0));
                        double lx = TextLayoutHelper.Clamp(endPt.X - boxW * 0.5, 2.0, Math.Max(2.0, w - boxW - 2.0));
                        double ly = sinA < 0 ? Math.Max(2.0, endPt.Y - indFs * 1.75 - 4.0) : Math.Min(h - boxH - 2.0, endPt.Y + 4.0);
                        lblRect = new Rect(lx, ly, boxW, sinA < 0 ? indFs * 1.75 : boxH);
                        lblAlign = TextAlignment.Center;
                    }
                    else if (cosA > 0)
                    {
                        double lx = endPt.X + 7.0;
                        double boxW = Math.Max(28.0, Math.Min(140.0, w - lx - 3.0));
                        double ly = sinA > 0.35 ? (endPt.Y + 2.0) : (endPt.Y - boxH * 0.5);
                        lblRect = new Rect(lx, TextLayoutHelper.Clamp(ly, 2.0, Math.Max(2.0, h - boxH - 2.0)), boxW, boxH);
                        lblAlign = TextAlignment.Left;
                    }
                    else
                    {
                        double rxEdge = endPt.X - 7.0;
                        double boxW = Math.Max(28.0, Math.Min(140.0, rxEdge - 3.0));
                        double ly = sinA > 0.35 ? (endPt.Y + 2.0) : (endPt.Y - boxH * 0.5);
                        lblRect = new Rect(Math.Max(2.0, rxEdge - boxW), TextLayoutHelper.Clamp(ly, 2.0, Math.Max(2.0, h - boxH - 2.0)), boxW, boxH);
                        lblAlign = TextAlignment.Right;
                    }
                    DrawChartText(dc, indicators[i], lblRect, tf, indFs, axisBrush, lblAlign, pixelsPerDip, maxLines: 2);
                }
            }
        }

        private static void DrawRadarSeriesPolygons(
            DrawingContext dc,
            EddxChartData chart,
            int n,
            double cx,
            double cy,
            double R,
            double maxVal)
        {
            for (int si = 0; si < chart.Series.Count; si++)
            {
                var ser = chart.Series[si];
                if (ser.Values.Count == 0)
                    continue;
                var col = GetChartSeriesColor(ser.Color, si);
                var poly = new StreamGeometry();
                var pts = new List<Point>(n);
                using (var ctx = poly.Open())
                {
                    for (int i = 0; i < n; i++)
                    {
                        double indMax = (i < chart.RadarIndicatorMax.Count && chart.RadarIndicatorMax[i] > 1e-6)
                            ? chart.RadarIndicatorMax[i]
                            : maxVal;
                        double val = i < ser.Values.Count ? Math.Max(0, TextLayoutHelper.SafeNum(ser.Values[i])) : 0;
                        double frac = TextLayoutHelper.Clamp(val / indMax, 0.0, 1.0);
                        double ang = -Math.PI * 0.5 + i * 2.0 * Math.PI / n;
                        var pt = new Point(cx + R * frac * Math.Cos(ang), cy + R * frac * Math.Sin(ang));
                        pts.Add(pt);
                        if (i == 0) ctx.BeginFigure(pt, true, true);
                        else ctx.LineTo(pt, true, true);
                    }
                }
                poly.Freeze();
                byte fillA = ser.HasAreaFill
                    ? (byte)TextLayoutHelper.Clamp(Math.Round((ser.AreaOpacity > 0 ? ser.AreaOpacity : 0.25) * 255.0), 30, 110)
                    : (byte)55;
                double lw = TextLayoutHelper.Clamp(ser.LineWidth > 0.1 ? ser.LineWidth : 1.8, 1.0, 3.5);
                dc.DrawGeometry(
                    RenderResourceCache.GetFrozenBrush(Color.FromArgb(fillA, col.R, col.G, col.B)),
                    WpfBrushPenFactory.CreateSolidPen(col, lw),
                    poly);

                if (ser.ShowSymbol && ser.SymbolSize >= 0.5 && !string.Equals(ser.Symbol, "none", StringComparison.OrdinalIgnoreCase))
                {
                    double mr = TextLayoutHelper.Clamp(ser.SymbolSize * 0.55, 2.2, 4.0);
                    for (int i = 0; i < pts.Count; i++)
                        DrawChartSymbol(dc, pts[i], mr, ser.Symbol, col);
                }
            }
        }

        // =========================================================================
        // 5. Funnel & Gauge Sub-Renderers
        // =========================================================================

        private static void RenderFunnelChart(
            DrawingContext dc,
            EddxChartData chart,
            double w,
            double h,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            double pixelsPerDip)
        {
            var ser = chart.Series[0];
            var slices = ExtractSeriesSlices(chart, ser);
            if (slices.Count == 0)
                return;

            double maxVal = 0.0;
            for (int i = 0; i < slices.Count; i++)
            {
                double v = Math.Max(0, TextLayoutHelper.SafeNum(slices[i].Value));
                if (v > maxVal) maxVal = v;
            }
            if (!(maxVal > 1e-9) || !GeometryHelper.IsFinite(maxVal))
                return;

            var legItems = new List<(string Name, Color Color)>(slices.Count);
            for (int i = 0; i < slices.Count; i++)
            {
                string nm = slices[i].Name ?? ("Stage " + (i + 1).ToString(CultureInfo.InvariantCulture));
                legItems.Add((nm, GetChartSeriesColor(slices[i].Color, i)));
            }

            double legSize = Math.Max(0.0, TextLayoutHelper.SafeNum(ComputeChartLegendReserve(chart, baseFs, legItems, w, tf, pixelsPerDip, out bool legBottom, out bool legTop, out bool legRight)));
            double plotLeft = 14.0;
            double plotTop = 10.0 + (legTop ? legSize : 0.0);
            double plotW = Math.Max(20.0, w - 28.0 - (legRight ? legSize : 0.0));
            double plotH = Math.Max(20.0, h - plotTop - 10.0 - (legBottom ? legSize : 0.0));
            double cx = plotLeft + plotW * 0.5;
            double stageH = plotH / slices.Count;
            var sepPen = WpfBrushPenFactory.CreateSolidPen(Colors.White, 1.2);

            for (int i = 0; i < slices.Count; i++)
            {
                double vCur = Math.Max(0, TextLayoutHelper.SafeNum(slices[i].Value));
                double vNext = (i + 1 < slices.Count) ? Math.Max(0, TextLayoutHelper.SafeNum(slices[i + 1].Value)) : vCur * 0.45;
                double wTop = Math.Max(14.0, plotW * 0.88 * (vCur / maxVal));
                double wBot = Math.Max(10.0, plotW * 0.88 * (vNext / maxVal));
                double y0 = plotTop + i * stageH;
                double y1 = y0 + Math.Max(2.0, stageH - 1.5);

                var trap = new StreamGeometry();
                using (var ctx = trap.Open())
                {
                    ctx.BeginFigure(new Point(cx - wTop * 0.5, y0), true, true);
                    ctx.LineTo(new Point(cx + wTop * 0.5, y0), true, true);
                    ctx.LineTo(new Point(cx + wBot * 0.5, y1), true, true);
                    ctx.LineTo(new Point(cx - wBot * 0.5, y1), true, true);
                }
                trap.Freeze();
                var col = GetChartSeriesColor(slices[i].Color, i);
                dc.DrawGeometry(RenderResourceCache.GetFrozenBrush(col), sepPen, trap);

                if (ser.ShowLabel || stageH >= baseFs * 1.3)
                {
                    string lbl = !string.IsNullOrEmpty(slices[i].Name)
                        ? (slices[i].Name + ": " + FormatChartValue(vCur, chart))
                        : FormatChartValue(vCur, chart);
                    double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
                    DrawChartText(
                        dc,
                        lbl,
                        new Rect(cx - Math.Max(30.0, (wTop + wBot) * 0.25), y0, Math.Max(60.0, (wTop + wBot) * 0.5), y1 - y0),
                        tf,
                        baseFs * 0.85,
                        lum < 155 ? Brushes.White : axisBrush,
                        TextAlignment.Center,
                        pixelsPerDip);
                }
            }

            if (chart.ShowLegend)
            {
                Rect legRect = legRight
                    ? new Rect(plotLeft + plotW + 6, plotTop, Math.Max(10, w - (plotLeft + plotW + 10)), plotH)
                    : (legTop ? new Rect(4, 2, Math.Max(10, w - 8), legSize) : new Rect(4, Math.Max(0, h - legSize - 2), Math.Max(10, w - 8), legSize));
                DrawEDChartLegend(dc, chart, legItems, legRect, legRight, tf, baseFs * 0.9, axisBrush, pixelsPerDip);
            }
        }

        private static void RenderGaugeChart(
            DrawingContext dc,
            EddxChartData chart,
            double w,
            double h,
            Typeface tf,
            double baseFs,
            Brush axisBrush,
            double pixelsPerDip)
        {
            var ser = chart.Series[0];
            double val = ser.Slices.Count > 0
                ? TextLayoutHelper.SafeNum(ser.Slices[0].Value)
                : (ser.Values.Count > 0 ? TextLayoutHelper.SafeNum(ser.Values[0]) : 0.0);
            string title = ser.Slices.Count > 0 && !string.IsNullOrEmpty(ser.Slices[0].Name)
                ? ser.Slices[0].Name
                : (ser.Name ?? string.Empty);

            double minV = chart.HasYMin ? TextLayoutHelper.SafeNum(chart.YMin) : 0.0;
            double maxV = chart.HasYMax ? TextLayoutHelper.SafeNum(chart.YMax, 100.0) : Math.Max(100.0, val);
            if (maxV <= minV) maxV = minV + 100.0;
            double frac = TextLayoutHelper.Clamp((val - minV) / (maxV - minV), 0.0, 1.0);

            double cx = w * 0.5;
            double cy = h * 0.56;
            double r = Math.Max(16.0, Math.Min(w, h) * 0.38);
            double bandW = Math.Max(6.0, r * 0.18);

            const double startDeg = 135.0;
            const double totalSweepDeg = 270.0;
            DrawGaugeArc(dc, cx, cy, r, bandW, startDeg, totalSweepDeg, Color.FromRgb(226, 231, 238));

            var activeCol = GetChartSeriesColor(ser.Color, 0);
            if (frac > 0.005)
                DrawGaugeArc(dc, cx, cy, r, bandW, startDeg, totalSweepDeg * frac, activeCol);

            double needleRad = (startDeg + totalSweepDeg * frac) * Math.PI / 180.0;
            var tip = new Point(cx + (r - bandW * 0.7) * Math.Cos(needleRad), cy + (r - bandW * 0.7) * Math.Sin(needleRad));
            dc.DrawLine(WpfBrushPenFactory.CreateSolidPen(activeCol, Math.Max(2.0, bandW * 0.24), PenLineCap.Round), new Point(cx, cy), tip);
            dc.DrawEllipse(RenderResourceCache.GetFrozenBrush(activeCol), WpfBrushPenFactory.CreateSolidPen(Colors.White, 1.2), new Point(cx, cy), Math.Max(3.5, bandW * 0.36), Math.Max(3.5, bandW * 0.36));

            string valText = FormatChartValue(val, chart);
            DrawChartText(dc, valText, new Rect(cx - r, cy + r * 0.24, r * 2.0, baseFs * 1.8), tf, baseFs * 1.25, axisBrush, TextAlignment.Center, pixelsPerDip);
            if (!string.IsNullOrEmpty(title))
                DrawChartText(dc, title, new Rect(cx - r, cy - r * 0.48, r * 2.0, baseFs * 1.5), tf, baseFs * 0.9, axisBrush, TextAlignment.Center, pixelsPerDip);
        }

        private static void DrawGaugeArc(
            DrawingContext dc,
            double cx,
            double cy,
            double r,
            double thickness,
            double startDeg,
            double sweepDeg,
            Color color)
        {
            if (!(sweepDeg > 0.2) || !(r > 0.0) || !GeometryHelper.IsFinite(r) || !GeometryHelper.IsFinite(sweepDeg))
                return;
            double clampedSweep = Math.Min(359.5, sweepDeg);
            double a0 = startDeg * Math.PI / 180.0;
            double a1 = (startDeg + clampedSweep) * Math.PI / 180.0;
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(new Point(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0)), false, false);
                ctx.ArcTo(
                    new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1)),
                    new Size(r, r),
                    0,
                    clampedSweep > 180.0,
                    SweepDirection.Clockwise,
                    true,
                    true);
            }
            sg.Freeze();
            dc.DrawGeometry(null, WpfBrushPenFactory.CreateSolidPen(color, thickness, PenLineCap.Flat), sg);
        }

        private static void DrawChartText(
            DrawingContext dc,
            string text,
            Rect rect,
            Typeface tf,
            double fontSize,
            Brush brush,
            TextAlignment align,
            double pixelsPerDip,
            int maxLines = 1)
        {
            if (string.IsNullOrEmpty(text) ||
                !(rect.Width >= 2.0) ||
                !(rect.Height >= 2.0) ||
                !GeometryHelper.IsFinite(rect.X) ||
                !GeometryHelper.IsFinite(rect.Y) ||
                !GeometryHelper.IsFinite(rect.Width) ||
                !GeometryHelper.IsFinite(rect.Height))
            {
                return;
            }

            var ft = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                tf,
                TextLayoutHelper.SafePositiveFontSize(fontSize),
                brush,
                pixelsPerDip)
            {
                MaxTextWidth = rect.Width,
                MaxTextHeight = rect.Height,
                MaxLineCount = maxLines,
                TextAlignment = align,
                Trimming = TextTrimming.CharacterEllipsis
            };

            double y = rect.Y + Math.Max(0.0, (rect.Height - ft.Height) * 0.5);
            dc.DrawText(ft, new Point(rect.X, y));
        }
    }
}
