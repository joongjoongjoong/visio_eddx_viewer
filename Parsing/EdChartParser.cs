using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Xml.Linq;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Parsing
{
    internal static class EdChartParser
    {
        internal static EddxChartData ParseEDChart(XElement el)
        {
            if (el == null)
                return null;

            var chart = new EddxChartData();

            ParseChartTypeHeader(el.Element("ChartType")?.Element("Object"), chart);

            var dsSeriesNames = new List<string>();
            var dsColumns = new List<List<double>>();
            ParseChartDataSheet(el.Element("ChartDataSheet")?.Element("Array"), chart, dsSeriesNames, dsColumns);

            var coObj = el.Element("ChartOption")?.Element("Object");
            if (coObj != null)
            {
                ParseChartFormat(FindChartChild(coObj, "Object", "_chartFormat"), chart);
                ParseChartLegend(FindChartChild(coObj, "Object", "legend"), chart);
                ParseChartXAxis(FindChartAxisObject(coObj, "xAxis"), chart);
                ParseChartYAxis(FindChartAxisObject(coObj, "yAxis"), chart);
                ParseChartRadarOption(FindChartChild(coObj, "Object", "radar"), chart);
                ParseChartSeriesArray(FindChartChild(coObj, "Array", "series"), chart, dsSeriesNames, dsColumns);
            }

            if (chart.Series.Count == 0 && dsColumns.Count > 0)
            {
                BuildFallbackSeriesFromDataSheet(chart, dsSeriesNames, dsColumns);
            }

            return chart;
        }

        private static void ParseChartTypeHeader(XElement ctObj, EddxChartData chart)
        {
            if (ctObj == null)
                return;

            string mt = ReadChartString(ctObj, "mainType");
            if (!string.IsNullOrWhiteSpace(mt))
                chart.MainType = mt.Trim().ToLowerInvariant();

            chart.SubIndex = ReadChartInt(ctObj, "subIndex", 0, -1000, 1000);
        }

        private static void ParseChartDataSheet(
            XElement dsArr,
            EddxChartData chart,
            List<string> dsSeriesNames,
            List<List<double>> dsColumns)
        {
            if (dsArr == null)
                return;

            var rowEls = dsArr.Elements("Array").ToList();
            if (rowEls.Count == 0)
                return;

            var headerCells = rowEls[0].Elements().ToList();
            for (int c = 1; c < headerCells.Count; c++)
            {
                dsSeriesNames.Add(ReadChartElementText(headerCells[c]));
                dsColumns.Add(new List<double>());
            }

            for (int r = 1; r < rowEls.Count; r++)
            {
                var cells = rowEls[r].Elements().ToList();
                if (cells.Count == 0)
                    continue;

                chart.Categories.Add(ReadChartElementText(cells[0]));

                for (int c = 1; c < headerCells.Count; c++)
                {
                    double v = c < cells.Count
                        ? EddxParser.ParseDouble(ReadChartElementText(cells[c]), 0)
                        : 0;
                    dsColumns[c - 1].Add(v);
                }
            }
        }

        private static void ParseChartFormat(XElement fmtObj, EddxChartData chart)
        {
            if (fmtObj == null)
                return;

            chart.DataPrecision = ReadChartInt(fmtObj, "dataPrecision", 1, 0, 10);
            chart.IsPercent = ReadChartBool(fmtObj, "isPercent", false);
            chart.PrefixUnit = ReadChartString(fmtObj, "prefixUnit");
            chart.Unit = ReadChartString(fmtObj, "unit");
        }

        private static void ParseChartLegend(XElement legObj, EddxChartData chart)
        {
            if (legObj == null)
                return;

            chart.ShowLegend = ReadChartBool(legObj, "show", true);
            chart.LegendTop = ReadChartString(legObj, "top") ?? chart.LegendTop;
            chart.LegendLeft = ReadChartString(legObj, "left") ?? chart.LegendLeft;
            chart.LegendRight = ReadChartString(legObj, "right");
            chart.LegendOrient = ReadChartString(legObj, "orient") ?? chart.LegendOrient;
            chart.LegendIcon = ReadChartString(legObj, "icon");

            ApplyLegendTextStyle(FindChartChild(legObj, "Object", "textStyle"), chart);

            var legData = FindChartChild(legObj, "Array", "data");
            if (legData != null)
            {
                foreach (var ldItem in legData.Elements("Object"))
                {
                    var itemTs = FindChartChild(ldItem, "Object", "textStyle");
                    if (itemTs != null)
                    {
                        ApplyLegendTextStyle(itemTs, chart);
                        break;
                    }
                }
            }
        }

        private static void ApplyLegendTextStyle(XElement textStyleObj, EddxChartData chart)
        {
            if (textStyleObj == null)
                return;

            double lfs = ReadChartNumber(textStyleObj, "fontSize", 0);
            if (lfs > 0)
                chart.LegendFontSize = lfs;

            string lff = ReadChartString(textStyleObj, "fontFamily");
            if (!string.IsNullOrWhiteSpace(lff))
                chart.LegendFontFamily = lff;
        }

        private static void ParseChartXAxis(XElement xObj, EddxChartData chart)
        {
            if (xObj == null)
                return;

            chart.ShowXAxis = ReadChartBool(xObj, "show", true);
            chart.XAxisType = ReadChartString(xObj, "type");
            chart.XAxisName = ReadChartString(xObj, "name");

            var xLine = FindChartChild(xObj, "Object", "axisLine");
            if (xLine != null)
                chart.ShowXAxisLine = ReadChartBool(xLine, "show", true);

            var xTick = FindChartChild(xObj, "Object", "axisTick");
            if (xTick != null)
                chart.ShowXAxisTick = ReadChartBool(xTick, "show", false);

            var xSplit = FindChartChild(xObj, "Object", "splitLine");
            if (xSplit != null)
                chart.ShowXGridLines = ReadChartBool(xSplit, "show", false);

            var xLbl = FindChartChild(xObj, "Object", "axisLabel");
            if (xLbl != null)
            {
                double afs = ReadChartNumber(xLbl, "fontSize", 0);
                if (afs > 0)
                    chart.AxisFontSize = afs;

                string aff = ReadChartString(xLbl, "fontFamily");
                if (!string.IsNullOrWhiteSpace(aff))
                    chart.AxisFontFamily = aff;
            }

            var xData = FindChartChild(xObj, "Array", "data");
            if (xData != null && chart.Categories.Count == 0)
            {
                foreach (var item in xData.Elements())
                    chart.Categories.Add(ReadChartElementText(item));
            }
        }

        private static void ParseChartYAxis(XElement yObj, EddxChartData chart)
        {
            if (yObj == null)
                return;

            chart.ShowYAxis = ReadChartBool(yObj, "show", true);
            chart.YAxisType = ReadChartString(yObj, "type");
            chart.YAxisName = ReadChartString(yObj, "name");

            var yLine = FindChartChild(yObj, "Object", "axisLine");
            if (yLine != null)
                chart.ShowYAxisLine = ReadChartBool(yLine, "show", true);

            var yTick = FindChartChild(yObj, "Object", "axisTick");
            if (yTick != null)
                chart.ShowYAxisTick = ReadChartBool(yTick, "show", false);

            var ySplit = FindChartChild(yObj, "Object", "splitLine");
            if (ySplit != null)
                chart.ShowYGridLines = ReadChartBool(ySplit, "show", true);

            var yLbl = FindChartChild(yObj, "Object", "axisLabel");
            if (yLbl != null)
            {
                double afs = ReadChartNumber(yLbl, "fontSize", 0);
                if (afs > 0 && chart.AxisFontSize <= 0)
                    chart.AxisFontSize = afs;

                string aff = ReadChartString(yLbl, "fontFamily");
                if (!string.IsNullOrWhiteSpace(aff) && string.IsNullOrEmpty(chart.AxisFontFamily))
                    chart.AxisFontFamily = aff;
            }

            if (TryReadChartNumber(yObj, "min", out double ymin))
            {
                chart.HasYMin = true;
                chart.YMin = ymin;
            }

            if (TryReadChartNumber(yObj, "max", out double ymax))
            {
                chart.HasYMax = true;
                chart.YMax = ymax;
            }

            chart.YInterval = ReadChartNumber(yObj, "interval", 0);
        }

        private static void ParseChartRadarOption(XElement radarObj, EddxChartData chart)
        {
            if (radarObj == null)
                return;

            string rShape = ReadChartString(radarObj, "shape");
            if (!string.IsNullOrWhiteSpace(rShape))
                chart.RadarShape = rShape.Trim().ToLowerInvariant();

            int rSplits = ReadChartInt(radarObj, "splitNumber", 5, 1, 100);
            if (rSplits >= 2 && rSplits <= 12)
                chart.RadarSplitNumber = rSplits;

            double rRad = ReadChartNumber(radarObj, "radius", 0);
            if (rRad > 1.0)
                chart.RadarRadius = rRad;

            var rCenter = FindChartChild(radarObj, "Array", "center");
            if (rCenter != null)
            {
                var rcVals = rCenter.Elements().ToList();
                if (rcVals.Count >= 2 &&
                    TryParseFiniteDouble(ReadChartElementText(rcVals[0]).Trim().TrimEnd('%'), out double rcx) &&
                    TryParseFiniteDouble(ReadChartElementText(rcVals[1]).Trim().TrimEnd('%'), out double rcy))
                {
                    chart.HasRadarCenter = true;
                    chart.RadarCenterX = rcx;
                    chart.RadarCenterY = rcy;
                }
            }

            var indArr = FindChartChild(radarObj, "Array", "indicator");
            if (indArr != null)
            {
                foreach (var ind in indArr.Elements("Object"))
                {
                    chart.RadarIndicators.Add(ReadChartString(ind, "name") ?? string.Empty);
                    double m = ReadChartNumber(ind, "max", 0);
                    chart.RadarIndicatorMax.Add(m);
                    if (m > chart.RadarMax)
                        chart.RadarMax = m;
                }
            }
        }

        private static void ParseChartSeriesArray(
            XElement seriesArr,
            EddxChartData chart,
            List<string> dsSeriesNames,
            List<List<double>> dsColumns)
        {
            if (seriesArr == null)
                return;

            int sIdx = 0;
            var extraNestedSeries = new List<EddxChartSeries>();
            foreach (var sObj in seriesArr.Elements("Object"))
            {
                extraNestedSeries.Clear();
                var ser = ParseSingleChartSeries(sObj, sIdx, chart, dsSeriesNames, dsColumns, extraNestedSeries);
                chart.Series.Add(ser);
                if (extraNestedSeries.Count > 0)
                    chart.Series.AddRange(extraNestedSeries);
                sIdx++;
            }
        }

        private static EddxChartSeries ParseSingleChartSeries(
            XElement sObj,
            int sIdx,
            EddxChartData chart,
            List<string> dsSeriesNames,
            List<List<double>> dsColumns,
            List<EddxChartSeries> extraNestedSeries)
        {
            string rawStep = ReadChartString(sObj, "step");
            string stepMode = (!string.IsNullOrWhiteSpace(rawStep) &&
                !rawStep.Equals("false", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(rawStep, "0", StringComparison.Ordinal))
                ? rawStep.Trim().ToLowerInvariant()
                : null;

            string rawName = ReadChartString(sObj, "name");
            string serName = rawName != null
                ? rawName
                : (sIdx < dsSeriesNames.Count ? dsSeriesNames[sIdx] : ("Series " + (sIdx + 1).ToString(CultureInfo.InvariantCulture)));

            var ser = new EddxChartSeries
            {
                Name = serName,
                Type = (ReadChartString(sObj, "type") ?? chart.MainType ?? "bar").Trim().ToLowerInvariant(),
                Stack = ReadChartString(sObj, "stack"),
                Smooth = ReadChartBool(sObj, "smooth", false),
                Step = stepMode,
                ShowSymbol = ReadChartBool(sObj, "showSymbol", true),
                Symbol = ReadChartString(sObj, "symbol") ?? "emptyCircle",
                SymbolSize = ReadChartNumber(sObj, "symbolSize", 5.0),
                StartAngle = ReadChartNumber(sObj, "startAngle", 90.0),
                RoseType = ReadChartString(sObj, "roseType")
            };

            string gapStr = ReadChartString(sObj, "barCategoryGap");
            if (!string.IsNullOrWhiteSpace(gapStr))
                ser.BarCategoryGapPercent = EddxParser.ParseDouble(gapStr.Trim().TrimEnd('%'), 30.0);

            string barGapStr = ReadChartString(sObj, "barGap");
            if (!string.IsNullOrWhiteSpace(barGapStr))
                ser.BarGapPercent = EddxParser.ParseDouble(barGapStr.Trim().TrimEnd('%'), 20.0);

            ApplyChartSeriesStyles(sObj, chart, ser);
            ApplyChartSeriesPieGeometry(sObj, ser);
            ParseChartSeriesDataItems(FindChartChild(sObj, "Array", "data"), ser, extraNestedSeries);

            if (ser.Values.Count == 0 && sIdx < dsColumns.Count)
            {
                ser.Values.AddRange(dsColumns[sIdx]);
            }

            if (ser.SeriesKind == ChartMainKind.Pie && ser.Slices.Count == 0 && ser.Values.Count > 0)
            {
                PopulateSlicesFromValues(ser, chart.Categories);
            }

            return ser;
        }

        private static void ApplyChartSeriesStyles(XElement sObj, EddxChartData chart, EddxChartSeries ser)
        {
            var itemStyle = FindChartChild(sObj, "Object", "itemStyle");
            if (itemStyle != null)
            {
                ser.Color = ReadChartString(itemStyle, "color");
                ser.BorderColor = ReadChartString(itemStyle, "borderColor");
            }

            var lineStyle = FindChartChild(sObj, "Object", "lineStyle");
            if (lineStyle != null)
            {
                if (string.IsNullOrWhiteSpace(ser.Color))
                    ser.Color = ReadChartString(lineStyle, "color");
                double lw = ReadChartNumber(lineStyle, "width", 0);
                if (lw > 0.1)
                    ser.LineWidth = lw;
            }

            var areaStyle = FindChartChild(sObj, "Object", "areaStyle");
            if (areaStyle != null)
            {
                if (TryReadChartNumber(areaStyle, "opacity", out double op))
                {
                    if (op > 0.001)
                    {
                        ser.HasAreaFill = true;
                        ser.AreaOpacity = op;
                        if (string.IsNullOrWhiteSpace(ser.Color))
                            ser.Color = ReadChartString(areaStyle, "color");
                    }
                }
                else
                {
                    ser.HasAreaFill = true;
                    ser.AreaOpacity = ser.SeriesKind == ChartMainKind.Radar ? 0.28 : 0.45;
                    if (string.IsNullOrWhiteSpace(ser.Color))
                        ser.Color = ReadChartString(areaStyle, "color");
                }
            }
            else if (chart.MainKind == ChartMainKind.Area)
            {
                ser.HasAreaFill = true;
                ser.AreaOpacity = 0.45;
            }

            var lblObj = FindChartChild(sObj, "Object", "label");
            if (lblObj != null)
            {
                ser.ShowLabel = ReadChartBool(lblObj, "show", false);
                ser.LabelPosition = ReadChartString(lblObj, "position");
                if (string.Equals(ser.LabelPosition, "hide", StringComparison.OrdinalIgnoreCase))
                    ser.ShowLabel = false;

                double lfs = ReadChartNumber(lblObj, "fontSize", 0);
                if (lfs > 0)
                    ser.LabelFontSize = lfs;

                string lff = ReadChartString(lblObj, "fontFamily");
                if (!string.IsNullOrWhiteSpace(lff))
                    ser.LabelFontFamily = lff;
            }
        }

        private static void ApplyChartSeriesPieGeometry(XElement sObj, EddxChartSeries ser)
        {
            var centerArr = FindChartChild(sObj, "Array", "center");
            if (centerArr != null)
            {
                var cVals = centerArr.Elements().ToList();
                if (cVals.Count >= 2)
                {
                    string sx = ReadChartElementText(cVals[0]).Trim();
                    string sy = ReadChartElementText(cVals[1]).Trim();
                    if (!EndsWithPercent(sx) && !EndsWithPercent(sy) &&
                        TryParseFiniteDouble(sx, out double cxVal) &&
                        TryParseFiniteDouble(sy, out double cyVal))
                    {
                        ser.HasCenter = true;
                        ser.CenterX = cxVal;
                        ser.CenterY = cyVal;
                    }
                }
            }

            var radArr = FindChartChild(sObj, "Array", "radius");
            if (radArr != null)
            {
                var radVals = radArr.Elements().ToList();
                if (radVals.Count >= 2)
                {
                    string s0 = ReadChartElementText(radVals[0]).Trim();
                    string s1 = ReadChartElementText(radVals[1]).Trim();
                    ser.RadiusIsPercent = EndsWithPercent(s0) || EndsWithPercent(s1);
                    ser.InnerRadius = EddxParser.ParseDouble(s0.TrimEnd('%'), 0);
                    ser.OuterRadius = EddxParser.ParseDouble(s1.TrimEnd('%'), 0);
                }
                else if (radVals.Count == 1)
                {
                    string s0 = ReadChartElementText(radVals[0]).Trim();
                    ser.RadiusIsPercent = EndsWithPercent(s0);
                    ser.OuterRadius = EddxParser.ParseDouble(s0.TrimEnd('%'), 0);
                }
            }
        }

        private static void ParseChartSeriesDataItems(
            XElement dataArr,
            EddxChartSeries ser,
            List<EddxChartSeries> extraNestedSeries)
        {
            if (dataArr == null)
                return;

            foreach (var dEl in dataArr.Elements())
            {
                if (dEl.Name.LocalName != "Object")
                {
                    ser.Values.Add(EddxParser.ParseDouble(ReadChartElementText(dEl), 0));
                    continue;
                }

                var valArr = FindChartChild(dEl, "Array", "value");
                if (valArr != null)
                {
                    ParseNestedMultiValueDataObject(dEl, valArr, ser, extraNestedSeries);
                }
                else
                {
                    var sliceStyle = FindChartChild(dEl, "Object", "itemStyle");
                    double sv = ReadChartNumber(dEl, "value", 0);
                    ser.Slices.Add(new EddxChartSlice
                    {
                        Name = ReadChartString(dEl, "name") ?? string.Empty,
                        Value = sv,
                        Color = ReadChartString(sliceStyle, "color"),
                        BorderColor = ReadChartString(sliceStyle, "borderColor"),
                        Selected = ReadChartBool(dEl, "selected", false)
                    });
                    ser.Values.Add(sv);
                }
            }
        }

        private static void ParseNestedMultiValueDataObject(
            XElement dEl,
            XElement valArr,
            EddxChartSeries ser,
            List<EddxChartSeries> extraNestedSeries)
        {
            string subName = ReadChartString(dEl, "name") ?? ser.Name;
            var subStyle = FindChartChild(dEl, "Object", "itemStyle");
            var subArea = FindChartChild(dEl, "Object", "areaStyle");
            string subColor = ReadChartString(subStyle, "color") ?? ReadChartString(subArea, "color") ?? ser.Color;

            if (ser.Values.Count == 0 && extraNestedSeries.Count == 0)
            {
                ser.Name = subName;
                if (!string.IsNullOrWhiteSpace(subColor))
                    ser.Color = subColor;
                foreach (var vn in valArr.Elements())
                    ser.Values.Add(EddxParser.ParseDouble(ReadChartElementText(vn), 0));
            }
            else
            {
                var extraSer = new EddxChartSeries
                {
                    Name = subName,
                    Type = ser.Type,
                    Color = subColor,
                    LineWidth = ser.LineWidth,
                    ShowSymbol = ser.ShowSymbol,
                    Symbol = ser.Symbol,
                    SymbolSize = ser.SymbolSize,
                    ShowLabel = ser.ShowLabel,
                    LabelPosition = ser.LabelPosition,
                    HasAreaFill = ser.HasAreaFill || subArea != null,
                    AreaOpacity = ser.AreaOpacity > 0 ? ser.AreaOpacity : 0.28
                };
                foreach (var vn in valArr.Elements())
                    extraSer.Values.Add(EddxParser.ParseDouble(ReadChartElementText(vn), 0));
                extraNestedSeries.Add(extraSer);
            }
        }

        private static void BuildFallbackSeriesFromDataSheet(
            EddxChartData chart,
            List<string> dsSeriesNames,
            List<List<double>> dsColumns)
        {
            string stype;
            switch (chart.MainKind)
            {
                case ChartMainKind.Pie:
                    stype = "pie";
                    break;
                case ChartMainKind.Radar:
                    stype = "radar";
                    break;
                case ChartMainKind.Line:
                case ChartMainKind.Area:
                    stype = "line";
                    break;
                default:
                    stype = "bar";
                    break;
            }

            bool isArea = chart.MainKind == ChartMainKind.Area;
            for (int i = 0; i < dsColumns.Count; i++)
            {
                var ser = new EddxChartSeries
                {
                    Name = i < dsSeriesNames.Count ? dsSeriesNames[i] : ("Series " + (i + 1).ToString(CultureInfo.InvariantCulture)),
                    Type = stype,
                    HasAreaFill = isArea,
                    AreaOpacity = isArea ? 0.45 : 0
                };
                ser.Values.AddRange(dsColumns[i]);
                if (ser.SeriesKind == ChartMainKind.Pie)
                {
                    PopulateSlicesFromValues(ser, chart.Categories);
                }
                chart.Series.Add(ser);
            }
        }

        private static void PopulateSlicesFromValues(EddxChartSeries ser, List<string> categories)
        {
            for (int i = 0; i < ser.Values.Count; i++)
            {
                ser.Slices.Add(new EddxChartSlice
                {
                    Name = i < categories.Count ? categories[i] : ("Item " + (i + 1).ToString(CultureInfo.InvariantCulture)),
                    Value = ser.Values[i]
                });
            }
        }

        private static bool EndsWithPercent(string value)
        {
            return !string.IsNullOrEmpty(value) && value[value.Length - 1] == '%';
        }

        private static bool TryParseFiniteDouble(string text, out double value)
        {
            return NumberParser.TryParseFiniteDouble(text, out value);
        }

        private static XElement FindChartAxisObject(XElement coObj, string axisName)
        {
            var obj = FindChartChild(coObj, "Object", axisName);
            if (obj != null)
                return obj;
            var arr = FindChartChild(coObj, "Array", axisName);
            return arr?.Elements("Object").FirstOrDefault();
        }

        private static XElement FindChartChild(XElement parent, string tagName, string nameAttr)
        {
            if (parent == null)
                return null;
            foreach (var ch in parent.Elements(tagName))
            {
                if (string.Equals(EddxParser.Attr(ch, "name"), nameAttr, StringComparison.OrdinalIgnoreCase))
                    return ch;
            }
            return null;
        }

        private static string ReadChartElementText(XElement el)
        {
            if (el == null)
                return string.Empty;

            var segs = el.Elements("Segment").ToList();
            if (segs.Count > 0)
            {
                var sb = new StringBuilder();
                for (int i = 0; i < segs.Count; i++)
                    sb.Append(segs[i].Value);
                return WebUtility.HtmlDecode(WebUtility.HtmlDecode(sb.ToString()));
            }

            return el.Value ?? string.Empty;
        }

        private static string ReadChartString(XElement parent, string nameAttr)
        {
            if (parent == null)
                return null;

            foreach (var ch in parent.Elements())
            {
                if (string.Equals(EddxParser.Attr(ch, "name"), nameAttr, StringComparison.OrdinalIgnoreCase) &&
                    (ch.Name.LocalName == "String" || ch.Name.LocalName == "Number"))
                {
                    string v = ReadChartElementText(ch);
                    return string.IsNullOrEmpty(v) ? null : v;
                }
            }

            return null;
        }

        private static bool TryReadChartNumber(XElement parent, string nameAttr, out double val)
        {
            val = 0;
            if (parent == null)
                return false;

            foreach (var ch in parent.Elements())
            {
                if (string.Equals(EddxParser.Attr(ch, "name"), nameAttr, StringComparison.OrdinalIgnoreCase) &&
                    (ch.Name.LocalName == "Number" || ch.Name.LocalName == "String"))
                {
                    string s = ReadChartElementText(ch).Trim();
                    if (TryParseFiniteDouble(s, out val))
                        return true;
                }
            }

            return false;
        }

        private static double ReadChartNumber(XElement parent, string nameAttr, double fallback)
        {
            return TryReadChartNumber(parent, nameAttr, out double v) ? v : fallback;
        }

        private static int ReadChartInt(XElement parent, string nameAttr, int fallback, int minValue, int maxValue)
        {
            if (!TryReadChartNumber(parent, nameAttr, out double v))
                return fallback;
            double rounded = Math.Round(v);
            if (rounded <= minValue)
                return minValue;
            if (rounded >= maxValue)
                return maxValue;
            return (int)rounded;
        }

        private static bool ReadChartBool(XElement parent, string nameAttr, bool fallback)
        {
            if (parent == null)
                return fallback;

            foreach (var ch in parent.Elements("Boolean"))
            {
                if (string.Equals(EddxParser.Attr(ch, "name"), nameAttr, StringComparison.OrdinalIgnoreCase))
                    return EddxParser.ParseBool(ch.Value, fallback);
            }

            return fallback;
        }
    }
}
