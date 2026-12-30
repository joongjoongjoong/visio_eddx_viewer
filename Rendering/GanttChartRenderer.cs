using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    internal static class GanttChartRenderer
    {
        private sealed class GanttLayoutContext
        {
            public EddxGanttData Gantt { get; set; }
            public double Width { get; set; }
            public double Height { get; set; }
            public Rect Bounds { get; set; }
            public double ChartLeft { get; set; }
            public double ChartWidth { get; set; }
            public double ColScale { get; set; }
            public double HeaderHeight { get; set; }
            public double DefaultRowHeight { get; set; }
            public double DateStart { get; set; }
            public double DateEnd { get; set; }
            public double TotalDays { get; set; }
            public double FontSize { get; set; }
            public double MinorFontSize { get; set; }
            public double PixelsPerDip { get; set; }
            public Typeface NormalTf { get; set; }
            public Typeface BoldTf { get; set; }
            public Pen OuterPen { get; set; }
            public Pen GridPen { get; set; }
            public Pen StrongGridPen { get; set; }
            public Brush LeftPaneBg { get; set; }
            public Brush RightPaneBg { get; set; }
            public Brush HeaderBgBrush { get; set; }
            public Brush AltRowBrush { get; set; }
            public Brush SuperRowBrush { get; set; }
            public Brush TextBrush { get; set; }
            public Brush SubTextBrush { get; set; }
            public Color DefaultBarColor { get; set; }
            public Color MilestoneColor { get; set; }
            public List<EddxGanttColumn> VisibleColumns { get; set; }
            public RectangleGeometry ChartViewportClip { get; set; }
        }

        internal static void Render(DrawingContext dc, EddxPage page, EddxShape shape, double pixelsPerDip)
        {
            if (dc == null || shape == null)
                return;

            double w = Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Width ?? 0.0));
            double h = Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Height ?? 0.0));
            if (!(w >= 4.0) || !(h >= 4.0) || !GeometryHelper.IsFinite(w) || !GeometryHelper.IsFinite(h))
                return;

            var bounds = new Rect(0, 0, w, h);
            var gantt = shape.Gantt;
            var outerPen = WpfBrushPenFactory.CreatePen(shape.Line, page) ??
                           WpfBrushPenFactory.CreateSolidPen(Color.FromRgb(200, 204, 210), 1.0);

            if (gantt == null)
            {
                var fallbackBg = WpfBrushPenFactory.CreateFillBrush(shape.Fill, page) ?? Brushes.White;
                dc.DrawRectangle(fallbackBg, outerPen, bounds);
                return;
            }

            var ctx = BuildLayoutContext(gantt, w, h, bounds, outerPen, TextLayoutHelper.SafePixelsPerDip(pixelsPerDip));
            dc.DrawRectangle(ctx.RightPaneBg, null, bounds);

            dc.PushClip(WpfBrushPenFactory.CreateFrozenRectGeometry(bounds));
            try
            {
                var colRanges = DrawBackgroundAndColumnHeaders(dc, ctx);
                DrawTimelineHeaderAndGrid(dc, ctx);
                var taskBarRects = DrawTaskRowsAndBars(dc, ctx, colRanges);
                DrawDependencyLinks(dc, ctx, taskBarRects);

                dc.DrawLine(ctx.StrongGridPen, new Point(0, ctx.HeaderHeight), new Point(w, ctx.HeaderHeight));
                dc.DrawLine(ctx.StrongGridPen, new Point(ctx.ChartLeft, 0), new Point(ctx.ChartLeft, h));
                dc.DrawRectangle(null, ctx.OuterPen, bounds);
            }
            finally
            {
                dc.Pop();
            }
        }

        private static GanttLayoutContext BuildLayoutContext(
            EddxGanttData gantt,
            double w,
            double h,
            Rect bounds,
            Pen outerPen,
            double safeDpi)
        {
            var gridColor = ColorParser.ParseColor(gantt.GridLineColor, Color.FromRgb(218, 222, 228));
            var headerBgColor = ColorParser.ParseColor(gantt.HeaderBgColor, Color.FromRgb(242, 245, 250));
            var defaultBarColor = ColorParser.ParseColor(gantt.TaskBarColor, Color.FromRgb(91, 155, 213));
            var milestoneColor = ColorParser.ParseColor(gantt.MilestoneColor, Color.FromRgb(237, 125, 49));
            var textColor = ColorParser.ParseColor(gantt.TextColor, Color.FromRgb(36, 40, 46));
            var subTextColor = Color.FromArgb(200, textColor.R, textColor.G, textColor.B);

            string familySpec = string.IsNullOrWhiteSpace(gantt.FontFamily) ? "Arial" : gantt.FontFamily;
            double rawPt = TextLayoutHelper.SafeNum(gantt.FontSize, 9.0);
            double fontSize = TextLayoutHelper.SafePositiveFontSize(
                Math.Max(7.0, (rawPt > 1.0 ? rawPt : 9.0) * TextLayoutHelper.PointsToDipFactor),
                12.0);
            double minorFontSize = TextLayoutHelper.SafePositiveFontSize(Math.Max(6.5, fontSize * 0.88), 10.0);

            var cols = ResolveVisibleColumns(gantt, w, out double rawColsW);
            double cfgChartLeft = TextLayoutHelper.SafeNum(gantt.ChartLeftX);
            double chartLeft = cfgChartLeft > 1.0 ? cfgChartLeft : rawColsW;
            if (chartLeft > w * 0.82)
                chartLeft = w * 0.55;
            chartLeft = Math.Max(0.0, TextLayoutHelper.SafeNum(chartLeft));
            double colScale = rawColsW > 1.0 ? Math.Min(1.0, chartLeft / rawColsW) : 1.0;
            double chartW = Math.Max(0.0, w - chartLeft);

            double cfgHeaderH = TextLayoutHelper.SafeNum(gantt.HeaderHeight, 44.0);
            double headerH = Math.Max(0.0, Math.Min(cfgHeaderH > 12.0 ? cfgHeaderH : 44.0, h * 0.35));
            double cfgRowH = TextLayoutHelper.SafeNum(gantt.RowHeight, 28.0);
            double defaultRowH = cfgRowH > 6.0 ? cfgRowH : 28.0;

            ResolveDateSpan(gantt, out double dateStart, out double dateEnd, out double totalDays);

            RectangleGeometry chartViewportClip = chartW > 0.5
                ? WpfBrushPenFactory.CreateFrozenRectGeometry(new Rect(chartLeft, headerH, chartW, Math.Max(0.0, h - headerH)))
                : null;

            return new GanttLayoutContext
            {
                Gantt = gantt,
                Width = w,
                Height = h,
                Bounds = bounds,
                ChartLeft = chartLeft,
                ChartWidth = chartW,
                ColScale = colScale,
                HeaderHeight = headerH,
                DefaultRowHeight = defaultRowH,
                DateStart = dateStart,
                DateEnd = dateEnd,
                TotalDays = totalDays,
                FontSize = fontSize,
                MinorFontSize = minorFontSize,
                PixelsPerDip = safeDpi,
                NormalTf = RenderResourceCache.GetTypeface(familySpec, FontStyles.Normal, FontWeights.Normal),
                BoldTf = RenderResourceCache.GetTypeface(familySpec, FontStyles.Normal, FontWeights.SemiBold),
                OuterPen = outerPen,
                GridPen = WpfBrushPenFactory.CreateSolidPen(gridColor, 0.8),
                StrongGridPen = WpfBrushPenFactory.CreateSolidPen(WpfBrushPenFactory.DarkenColor(gridColor, 0.84), 1.0),
                LeftPaneBg = RenderResourceCache.GetFrozenBrush(ColorParser.ParseColor(gantt.LeftFillColor, Colors.White)),
                RightPaneBg = RenderResourceCache.GetFrozenBrush(ColorParser.ParseColor(gantt.RightFillColor, Colors.White)),
                HeaderBgBrush = RenderResourceCache.GetFrozenBrush(headerBgColor),
                AltRowBrush = RenderResourceCache.GetFrozenBrush(Color.FromRgb(249, 250, 252)),
                SuperRowBrush = RenderResourceCache.GetFrozenBrush(Color.FromRgb(241, 246, 252)),
                TextBrush = RenderResourceCache.GetFrozenBrush(textColor),
                SubTextBrush = RenderResourceCache.GetFrozenBrush(subTextColor),
                DefaultBarColor = defaultBarColor,
                MilestoneColor = milestoneColor,
                VisibleColumns = cols,
                ChartViewportClip = chartViewportClip
            };
        }

        private static List<EddxGanttColumn> ResolveVisibleColumns(EddxGanttData gantt, double w, out double rawColsW)
        {
            var cols = new List<EddxGanttColumn>();
            for (int i = 0; i < gantt.Columns.Count; i++)
            {
                var c = gantt.Columns[i];
                if (c != null && c.Visible && TextLayoutHelper.SafeNum(c.Width) > 0.5)
                    cols.Add(c);
            }

            if (cols.Count == 0)
            {
                cols.Add(new EddxGanttColumn { Name = "ID", Title = "ID", Width = 34, Visible = true, Type = (int)GanttColumnKind.Id });
                cols.Add(new EddxGanttColumn { Name = "Task Name", Title = "Task Name", Width = Math.Min(180, w * 0.32), Visible = true, Type = (int)GanttColumnKind.Name });
            }

            rawColsW = 0.0;
            for (int i = 0; i < cols.Count; i++)
                rawColsW += Math.Max(0.0, TextLayoutHelper.SafeNum(cols[i].Width));
            if (!GeometryHelper.IsFinite(rawColsW))
                rawColsW = w * 0.55;
            return cols;
        }

        private static void ResolveDateSpan(
            EddxGanttData gantt,
            out double dateStart,
            out double dateEnd,
            out double totalDays)
        {
            dateStart = TextLayoutHelper.SafeNum(gantt.DateStart);
            dateEnd = TextLayoutHelper.SafeNum(gantt.DateEnd);
            if (dateEnd <= dateStart)
            {
                double minS = double.MaxValue;
                double maxF = double.MinValue;
                for (int i = 0; i < gantt.Tasks.Count; i++)
                {
                    var t = gantt.Tasks[i];
                    if (t == null || t.Hidden)
                        continue;
                    double st = TextLayoutHelper.SafeNum(t.Start);
                    double fn = TextLayoutHelper.SafeNum(t.Finish);
                    if (st > 1.0 && st < minS)
                        minS = st;
                    double endVal = fn >= st ? fn : st;
                    if (endVal > 1.0 && endVal > maxF)
                        maxF = endVal;
                }
                if (minS < double.MaxValue && maxF >= minS)
                {
                    dateStart = minS;
                    dateEnd = maxF;
                }
            }

            totalDays = (dateEnd >= dateStart && dateStart > 1.0)
                ? Math.Max(1.0, dateEnd - dateStart + 1.0)
                : 0.0;
        }

        private static List<(EddxGanttColumn Col, double X, double W)> DrawBackgroundAndColumnHeaders(
            DrawingContext dc,
            GanttLayoutContext ctx)
        {
            if (ctx.ChartLeft > 0.5 && ctx.Height > ctx.HeaderHeight)
            {
                dc.DrawRectangle(
                    ctx.LeftPaneBg,
                    null,
                    new Rect(0, ctx.HeaderHeight, ctx.ChartLeft, Math.Max(0.0, ctx.Height - ctx.HeaderHeight)));
            }

            dc.DrawRectangle(ctx.HeaderBgBrush, null, new Rect(0, 0, ctx.Width, ctx.HeaderHeight));

            double colX = 0.0;
            var colRanges = new List<(EddxGanttColumn Col, double X, double W)>(ctx.VisibleColumns.Count);
            for (int i = 0; i < ctx.VisibleColumns.Count; i++)
            {
                var col = ctx.VisibleColumns[i];
                double cw = Math.Max(0.0, TextLayoutHelper.SafeNum(col.Width) * ctx.ColScale);
                colRanges.Add((col, colX, cw));

                string title = !string.IsNullOrEmpty(col.Title) ? col.Title : (col.Name ?? string.Empty);
                double titleW = cw - 6.0;
                double titleH = ctx.HeaderHeight - 4.0;
                if (titleW >= 2.0 && titleH >= 2.0)
                {
                    DrawGanttCellText(
                        dc,
                        title,
                        new Rect(colX + 3, 2, titleW, titleH),
                        ctx.BoldTf,
                        ctx.FontSize,
                        ctx.TextBrush,
                        TextAlignment.Center,
                        ctx.PixelsPerDip);
                }

                colX += cw;
                if (i + 1 < ctx.VisibleColumns.Count)
                    dc.DrawLine(ctx.GridPen, new Point(colX, 0), new Point(colX, ctx.HeaderHeight));
            }

            return colRanges;
        }

        private static void DrawTimelineHeaderAndGrid(DrawingContext dc, GanttLayoutContext ctx)
        {
            if (ctx.ChartWidth <= 12.0)
                return;

            double midHeaderY = ctx.HeaderHeight * 0.5;
            dc.DrawLine(ctx.GridPen, new Point(ctx.ChartLeft, midHeaderY), new Point(ctx.Width, midHeaderY));

            if (ctx.TotalDays > 0.5 && TryFromOADate(ctx.DateStart, out DateTime dtStart))
            {
                double maxDateSpan = Math.Max(0.0, (DateTime.MaxValue.Date - dtStart).TotalDays);
                int maxIntDays = (int)Math.Min(36500.0, Math.Floor(maxDateSpan));
                if (maxIntDays >= 1)
                {
                    double dayW = ctx.ChartWidth / ctx.TotalDays;
                    double boundedTotal = Math.Min((double)maxIntDays, Math.Ceiling(ctx.TotalDays));
                    int totalIntDays = Math.Max(1, Math.Min(maxIntDays, (int)boundedTotal));
                    ResolveTimelineUnits(ctx.Gantt, ctx.TotalDays, dayW, out int majorUnit, out int minorUnit);

                    DrawMajorTimelineRow(dc, ctx, dtStart, totalIntDays, majorUnit, midHeaderY);
                    DrawMinorTimelineRowAndGrid(dc, ctx, dtStart, totalIntDays, minorUnit, midHeaderY);
                    return;
                }
            }

            {
                int colsGrid = Math.Max(4, Math.Min(16, (int)(ctx.ChartWidth / 36.0)));
                double step = ctx.ChartWidth / colsGrid;
                for (int k = 1; k < colsGrid; k++)
                {
                    double gx = ctx.ChartLeft + k * step;
                    dc.DrawLine(ctx.GridPen, new Point(gx, midHeaderY), new Point(gx, ctx.Height));
                }
            }
        }

        private static void ResolveTimelineUnits(
            EddxGanttData gantt,
            double totalDays,
            double dayW,
            out int majorUnit,
            out int minorUnit)
        {
            majorUnit = gantt.MajorUnit;
            minorUnit = gantt.MinorUnit;
            if (majorUnit < 0 || majorUnit > 3)
            {
                if (totalDays > 240.0) majorUnit = 0;
                else if (totalDays > 80.0) majorUnit = 1;
                else if (totalDays > 21.0) majorUnit = 2;
                else majorUnit = 3;
            }
            if (minorUnit < 1 || minorUnit > 4 || minorUnit <= majorUnit)
            {
                if (majorUnit == 0) minorUnit = totalDays > 450.0 ? 1 : 2;
                else if (majorUnit == 1) minorUnit = 2;
                else if (majorUnit == 2) minorUnit = dayW >= 14.0 ? 4 : 3;
                else minorUnit = 4;
            }

            if (minorUnit == 4 && dayW < 10.0) minorUnit = 3;
            if (minorUnit == 3 && dayW * 7.0 < 16.0) minorUnit = 2;
            if (minorUnit == 2 && dayW * 30.0 < 16.0) minorUnit = 1;
            if (majorUnit >= minorUnit) majorUnit = Math.Max(0, minorUnit - 1);
        }

        private static void DrawMajorTimelineRow(
            DrawingContext dc,
            GanttLayoutContext ctx,
            DateTime dtStart,
            int totalIntDays,
            int majorUnit,
            double midHeaderY)
        {
            int segStartIdx = 0;
            for (int d = 1; d <= totalIntDays; d++)
            {
                DateTime prevDt = SafeAddDays(dtStart, d - 1);
                DateTime curDt = SafeAddDays(dtStart, d);
                bool boundary = (d == totalIntDays) || IsGanttUnitBoundary(prevDt, curDt, majorUnit);
                if (!boundary)
                    continue;

                double x0 = ctx.ChartLeft + (segStartIdx / ctx.TotalDays) * ctx.ChartWidth;
                double x1 = ctx.ChartLeft + (Math.Min(ctx.TotalDays, d) / ctx.TotalDays) * ctx.ChartWidth;
                double cellW = x1 - x0;
                DateTime segDt = SafeAddDays(dtStart, segStartIdx);
                string majorLabel = FormatGanttUnitLabel(segDt, majorUnit, cellW, isMajor: true);
                if (cellW >= 16.0 && !string.IsNullOrEmpty(majorLabel))
                {
                    DrawGanttCellText(
                        dc,
                        majorLabel,
                        new Rect(x0 + 2, 1, Math.Max(1.0, cellW - 4), Math.Max(1.0, midHeaderY - 2)),
                        ctx.BoldTf,
                        ctx.MinorFontSize,
                        ctx.TextBrush,
                        TextAlignment.Center,
                        ctx.PixelsPerDip);
                }
                if (d < totalIntDays)
                    dc.DrawLine(ctx.GridPen, new Point(x1, 0), new Point(x1, midHeaderY));
                segStartIdx = d;
            }
        }

        private static void DrawMinorTimelineRowAndGrid(
            DrawingContext dc,
            GanttLayoutContext ctx,
            DateTime dtStart,
            int totalIntDays,
            int minorUnit,
            double midHeaderY)
        {
            var weekendBrush = RenderResourceCache.GetFrozenBrush(Color.FromArgb(14, 120, 130, 150));
            int minorStartIdx = 0;
            int minorTicks = 0;
            for (int d = 1; d <= totalIntDays && minorTicks < 240; d++)
            {
                DateTime prevDt = SafeAddDays(dtStart, d - 1);
                DateTime curDt = SafeAddDays(dtStart, d);
                bool boundary = (d == totalIntDays) || IsGanttUnitBoundary(prevDt, curDt, minorUnit);
                if (!boundary)
                    continue;

                double x0 = ctx.ChartLeft + (minorStartIdx / ctx.TotalDays) * ctx.ChartWidth;
                double x1 = ctx.ChartLeft + (Math.Min(ctx.TotalDays, d) / ctx.TotalDays) * ctx.ChartWidth;
                double cellW = x1 - x0;
                DateTime tickDt = SafeAddDays(dtStart, minorStartIdx);

                if (minorUnit == 4 &&
                    cellW > 0.0 &&
                    ctx.Height > ctx.HeaderHeight &&
                    (tickDt.DayOfWeek == DayOfWeek.Saturday || tickDt.DayOfWeek == DayOfWeek.Sunday))
                {
                    dc.DrawRectangle(
                        weekendBrush,
                        null,
                        new Rect(x0, ctx.HeaderHeight, Math.Max(0.0, cellW), Math.Max(0.0, ctx.Height - ctx.HeaderHeight)));
                }

                string minorLabel = FormatGanttUnitLabel(tickDt, minorUnit, cellW, isMajor: false);
                if (cellW >= 10.0 && !string.IsNullOrEmpty(minorLabel))
                {
                    DrawGanttCellText(
                        dc,
                        minorLabel,
                        new Rect(x0 + 1, midHeaderY + 1, Math.Max(1.0, cellW - 2), Math.Max(1.0, ctx.HeaderHeight - midHeaderY - 2)),
                        ctx.NormalTf,
                        ctx.MinorFontSize,
                        ctx.SubTextBrush,
                        TextAlignment.Center,
                        ctx.PixelsPerDip);
                }

                if (minorStartIdx > 0)
                    dc.DrawLine(ctx.GridPen, new Point(x0, midHeaderY), new Point(x0, ctx.Height));

                minorStartIdx = d;
                minorTicks++;
            }
        }

        private static Dictionary<int, Rect> DrawTaskRowsAndBars(
            DrawingContext dc,
            GanttLayoutContext ctx,
            List<(EddxGanttColumn Col, double X, double W)> colRanges)
        {
            var visibleTasks = new List<EddxGanttTask>();
            for (int i = 0; i < ctx.Gantt.Tasks.Count; i++)
            {
                var t = ctx.Gantt.Tasks[i];
                if (t != null && !t.Hidden)
                    visibleTasks.Add(t);
            }

            var taskBarRects = new Dictionary<int, Rect>();
            double runningY = ctx.HeaderHeight;

            for (int r = 0; r < visibleTasks.Count; r++)
            {
                var task = visibleTasks[r];
                double posY = TextLayoutHelper.SafeNum(task.PosY);
                double taskH = TextLayoutHelper.SafeNum(task.Height);
                double rowY = (posY >= ctx.HeaderHeight - 1.0 && posY < ctx.Height + 200.0) ? posY : runningY;
                double rowH = taskH > 4.0 ? taskH : ctx.DefaultRowHeight;
                runningY = rowY + rowH;

                if (rowY > ctx.Height + 2.0)
                    break;

                DrawTaskTableRow(dc, ctx, task, r, rowY, rowH, colRanges);
                dc.DrawLine(ctx.GridPen, new Point(0, rowY + rowH), new Point(ctx.Width, rowY + rowH));

                if (ctx.ChartWidth > 4.0 && ctx.ChartViewportClip != null &&
                    TryResolveTaskBarBounds(ctx, task, rowY, rowH, out double bx, out double by, out double bw, out double bh))
                {
                    dc.PushClip(ctx.ChartViewportClip);
                    try
                    {
                        DrawTaskTimelineItem(dc, ctx, task, rowY, rowH, bx, by, bw, bh, taskBarRects);
                    }
                    finally
                    {
                        dc.Pop();
                    }
                }
            }

            return taskBarRects;
        }

        private static void DrawTaskTableRow(
            DrawingContext dc,
            GanttLayoutContext ctx,
            EddxGanttTask task,
            int rowIndex,
            double rowY,
            double rowH,
            List<(EddxGanttColumn Col, double X, double W)> colRanges)
        {
            Brush rowBg = null;
            if (!string.IsNullOrEmpty(task.RowFillColor))
            {
                var rc = ColorParser.ParseColor(task.RowFillColor, Colors.Transparent);
                if (rc.A > 0)
                    rowBg = RenderResourceCache.GetFrozenBrush(rc);
            }
            else if (task.SuperTask)
            {
                rowBg = ctx.SuperRowBrush;
            }
            else if ((rowIndex & 1) == 1)
            {
                rowBg = ctx.AltRowBrush;
            }

            if (rowBg != null && ctx.ChartLeft > 0.5)
                dc.DrawRectangle(rowBg, null, new Rect(0, rowY, ctx.ChartLeft, rowH));

            for (int ci = 0; ci < colRanges.Count; ci++)
            {
                var (col, cx, cw) = colRanges[ci];
                string cellVal = ResolveGanttCellValue(task, col);
                bool isTaskNameCol = col.ColumnKind == GanttColumnKind.Name ||
                                     (col.Name != null && col.Name.IndexOf("Name", StringComparison.OrdinalIgnoreCase) >= 0);

                double indent = isTaskNameCol ? Math.Max(0, task.Level) * 12.0 : 0.0;
                double padL = 4.0 + indent;
                var cellTf = (isTaskNameCol && task.SuperTask) ? ctx.BoldTf : ctx.NormalTf;
                var align = isTaskNameCol ? TextAlignment.Left : TextAlignment.Center;

                if (isTaskNameCol && task.SuperTask && cw > padL + 10.0)
                {
                    DrawSummaryExpandIndicator(dc, cx + Math.Max(2.0, padL - 1.0), rowY + rowH * 0.5, task.Collapsed, ctx.SubTextBrush);
                    padL += 8.0;
                }

                double textW = cw - padL - 4.0;
                if (!string.IsNullOrEmpty(cellVal) && textW >= 2.0)
                {
                    DrawGanttCellText(
                        dc,
                        cellVal,
                        new Rect(cx + padL, rowY + 1, textW, Math.Max(1.0, rowH - 2)),
                        cellTf,
                        ctx.FontSize,
                        ctx.TextBrush,
                        align,
                        ctx.PixelsPerDip);
                }

                if (ci + 1 < colRanges.Count)
                    dc.DrawLine(ctx.GridPen, new Point(cx + cw, rowY), new Point(cx + cw, rowY + rowH));
            }
        }

        private static void DrawSummaryExpandIndicator(
            DrawingContext dc,
            double triX,
            double triY,
            bool collapsed,
            Brush brush)
        {
            var tri = new StreamGeometry();
            using (var tctx = tri.Open())
            {
                if (collapsed)
                {
                    tctx.BeginFigure(new Point(triX, triY - 3.5), true, true);
                    tctx.LineTo(new Point(triX + 5.0, triY), true, true);
                    tctx.LineTo(new Point(triX, triY + 3.5), true, true);
                }
                else
                {
                    tctx.BeginFigure(new Point(triX - 0.5, triY - 2.0), true, true);
                    tctx.LineTo(new Point(triX + 5.5, triY - 2.0), true, true);
                    tctx.LineTo(new Point(triX + 2.5, triY + 3.0), true, true);
                }
            }
            tri.Freeze();
            dc.DrawGeometry(brush, null, tri);
        }

        private static bool TryResolveTaskBarBounds(
            GanttLayoutContext ctx,
            EddxGanttTask task,
            double rowY,
            double rowH,
            out double bx,
            out double by,
            out double bw,
            out double bh)
        {
            bx = 0.0;
            by = 0.0;
            bw = 0.0;
            bh = 0.0;

            double barX = TextLayoutHelper.SafeNum(task.BarX);
            double barY = TextLayoutHelper.SafeNum(task.BarY);
            double barW = TextLayoutHelper.SafeNum(task.BarWidth);
            double barH = TextLayoutHelper.SafeNum(task.BarHeight);
            double start = TextLayoutHelper.SafeNum(task.Start);
            double finish = TextLayoutHelper.SafeNum(task.Finish);

            if (barW > 0.5 || barX > 0.01)
            {
                bx = ctx.ChartLeft + barX;
                bw = Math.Max(0.0, barW);
                bh = barH > 2.0 ? Math.Max(1.0, Math.Min(barH, rowH - 4.0)) : Math.Min(14.0, Math.Max(6.0, rowH * 0.42));
                by = rowY + (barY > 0.1 ? Math.Min(barY, Math.Max(0.0, rowH - bh)) : (rowH - bh) * 0.5);
                return GeometryHelper.IsFinite(bx) && GeometryHelper.IsFinite(by) &&
                       GeometryHelper.IsFinite(bw) && GeometryHelper.IsFinite(bh);
            }

            if (ctx.TotalDays > 0.5 && start > 1.0)
            {
                bx = ctx.ChartLeft + ((start - ctx.DateStart) / ctx.TotalDays) * ctx.ChartWidth;
                double endD = finish >= start ? finish : start;
                bw = task.Milestone ? 0.0 : Math.Max(4.0, ((endD - start + 1.0) / ctx.TotalDays) * ctx.ChartWidth);
                bh = Math.Min(14.0, Math.Max(6.0, rowH * 0.42));
                by = rowY + (rowH - bh) * 0.5;
                return GeometryHelper.IsFinite(bx) && GeometryHelper.IsFinite(by) &&
                       GeometryHelper.IsFinite(bw) && GeometryHelper.IsFinite(bh);
            }

            return false;
        }

        private static void DrawTaskTimelineItem(
            DrawingContext dc,
            GanttLayoutContext ctx,
            EddxGanttTask task,
            double rowY,
            double rowH,
            double bx,
            double by,
            double bw,
            double bh,
            Dictionary<int, Rect> taskBarRects)
        {
            double chartRight = ctx.ChartLeft + ctx.ChartWidth;
            var barColor = ColorParser.ParseColor(
                task.BarFillColor,
                task.SuperTask ? Color.FromRgb(74, 108, 148) : ctx.DefaultBarColor);

            if (task.Milestone)
            {
                double mr = Math.Min(7.0, Math.Max(4.5, rowH * 0.25));
                double mcx = bx + bw * 0.5;
                double mcy = rowY + rowH * 0.5;
                if (mcx + mr >= ctx.ChartLeft && mcx - mr <= chartRight)
                {
                    var mCol = ColorParser.ParseColor(task.BarFillColor, ctx.MilestoneColor);
                    var diamond = new StreamGeometry();
                    using (var mctx = diamond.Open())
                    {
                        mctx.BeginFigure(new Point(mcx, mcy - mr), true, true);
                        mctx.LineTo(new Point(mcx + mr, mcy), true, true);
                        mctx.LineTo(new Point(mcx, mcy + mr), true, true);
                        mctx.LineTo(new Point(mcx - mr, mcy), true, true);
                    }
                    diamond.Freeze();
                    dc.DrawGeometry(
                        RenderResourceCache.GetFrozenBrush(mCol),
                        WpfBrushPenFactory.CreateSolidPen(WpfBrushPenFactory.DarkenColor(mCol, 0.72), 1.0),
                        diamond);
                    taskBarRects[task.Id] = new Rect(mcx - mr, mcy - mr, mr * 2, mr * 2);
                }
                return;
            }

            if (task.SuperTask && bw > 2.0)
            {
                double visL = Math.Max(ctx.ChartLeft, bx);
                double visR = Math.Min(chartRight, bx + bw);
                double visW = visR - visL;
                if (visW > 0.5)
                {
                    double capH = Math.Max(0.0, Math.Min(5.0, bh * 0.55));
                    double topH = Math.Max(3.5, bh * 0.48);
                    double topY = rowY + (rowH - (topH + capH)) * 0.5;
                    var summaryGeom = new StreamGeometry();
                    using (var sctx = summaryGeom.Open())
                    {
                        sctx.BeginFigure(new Point(visL, topY), true, true);
                        sctx.LineTo(new Point(visR, topY), true, true);
                        sctx.LineTo(new Point(visR, topY + topH + capH), true, true);
                        sctx.LineTo(new Point(visR - Math.Min(6.0, visW * 0.2), topY + topH), true, true);
                        sctx.LineTo(new Point(visL + Math.Min(6.0, visW * 0.2), topY + topH), true, true);
                        sctx.LineTo(new Point(visL, topY + topH + capH), true, true);
                    }
                    summaryGeom.Freeze();
                    dc.DrawGeometry(
                        RenderResourceCache.GetFrozenBrush(barColor),
                        WpfBrushPenFactory.CreateSolidPen(WpfBrushPenFactory.DarkenColor(barColor, 0.7), 0.8),
                        summaryGeom);
                    taskBarRects[task.Id] = new Rect(visL, topY, visW, topH + capH);
                }
                return;
            }

            if (bw <= 0.5)
                return;

            double barVisL = Math.Max(ctx.ChartLeft, bx);
            double barVisR = Math.Min(chartRight, bx + bw);
            double barVisW = barVisR - barVisL;
            if (barVisW <= 0.5)
                return;

            var barRect = new Rect(barVisL, by, barVisW, Math.Max(1.0, bh));
            double rad = Math.Min(3.0, bh * 0.28);
            var barPen = WpfBrushPenFactory.CreateSolidPen(WpfBrushPenFactory.DarkenColor(barColor, 0.76), 0.8);
            dc.DrawRoundedRectangle(RenderResourceCache.GetFrozenBrush(barColor), barPen, barRect, rad, rad);

            double pctX = TextLayoutHelper.SafeNum(task.PercentX);
            double pct = TextLayoutHelper.SafeNum(task.Percent);
            double progW = 0.0;
            if (pctX > 0.5)
            {
                progW = Math.Min(bw, pctX);
            }
            else if (pct > 0.001)
            {
                double frac = pct <= 1.01 ? pct : (pct / 100.0);
                progW = bw * TextLayoutHelper.Clamp(frac, 0.0, 1.0);
            }

            if (progW > 1.0)
            {
                double pVisL = Math.Max(ctx.ChartLeft, bx + 0.5);
                double pVisR = Math.Min(chartRight, bx + progW - 0.5);
                double pVisW = pVisR - pVisL;
                if (pVisW > 1.0)
                {
                    var progColor = WpfBrushPenFactory.DarkenColor(barColor, 0.68);
                    double innerH = Math.Max(3.0, bh * 0.44);
                    double innerY = by + (bh - innerH) * 0.5;
                    double innerRad = Math.Min(2.0, innerH * 0.4);
                    dc.DrawRoundedRectangle(
                        RenderResourceCache.GetFrozenBrush(progColor),
                        null,
                        new Rect(pVisL, innerY, pVisW, innerH),
                        innerRad,
                        innerRad);
                }
            }

            taskBarRects[task.Id] = barRect;
        }

        private static void DrawDependencyLinks(
            DrawingContext dc,
            GanttLayoutContext ctx,
            Dictionary<int, Rect> taskBarRects)
        {
            if (ctx.Gantt.Links.Count == 0 || ctx.ChartWidth <= 4.0 || ctx.ChartViewportClip == null)
                return;

            dc.PushClip(ctx.ChartViewportClip);
            try
            {
                var linkColor = Color.FromRgb(105, 110, 118);
                var linkPen = WpfBrushPenFactory.CreateSolidPen(linkColor, 1.0);
                for (int i = 0; i < ctx.Gantt.Links.Count; i++)
                {
                    var link = ctx.Gantt.Links[i];
                    if (link == null)
                        continue;
                    if (!taskBarRects.TryGetValue(link.FromId, out var fromR))
                        continue;
                    if (!taskBarRects.TryGetValue(link.ToId, out var toR))
                        continue;
                    DrawSingleDependencyLink(dc, fromR, toR, link.LinkKind, linkPen, linkColor);
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private static void DrawSingleDependencyLink(
            DrawingContext dc,
            Rect fromR,
            Rect toR,
            GanttLinkKind linkKind,
            Pen pen,
            Color color)
        {
            bool fromStart = linkKind == GanttLinkKind.StartToStart || linkKind == GanttLinkKind.StartToFinish;
            bool toFinish = linkKind == GanttLinkKind.FinishToFinish || linkKind == GanttLinkKind.StartToFinish;

            Point startPt = new Point(fromStart ? fromR.Left : fromR.Right, fromR.Top + fromR.Height * 0.5);
            Point endPt = new Point(toFinish ? toR.Right : toR.Left, toR.Top + toR.Height * 0.5);

            double outDir = fromStart ? -1.0 : 1.0;
            double inDir = toFinish ? 1.0 : -1.0;
            const double stub = 8.0;

            var pts = new List<Point>(6) { startPt };
            Point p1 = new Point(startPt.X + outDir * stub, startPt.Y);
            Point pEndPre = new Point(endPt.X + inDir * stub, endPt.Y);
            pts.Add(p1);

            bool needDetour = (!fromStart && !toFinish && p1.X > pEndPre.X) ||
                              (fromStart && toFinish && p1.X < pEndPre.X);
            if (needDetour)
            {
                double midY = (startPt.Y <= endPt.Y) ? (fromR.Bottom + 4.0) : (fromR.Top - 4.0);
                pts.Add(new Point(p1.X, midY));
                pts.Add(new Point(pEndPre.X, midY));
                pts.Add(pEndPre);
            }
            else
            {
                double midX = (!fromStart && !toFinish) ? Math.Max(p1.X, pEndPre.X) : p1.X;
                pts.Add(new Point(midX, startPt.Y));
                pts.Add(new Point(midX, endPt.Y));
            }
            pts.Add(endPt);

            var sg = new StreamGeometry();
            using (var gctx = sg.Open())
            {
                gctx.BeginFigure(pts[0], false, false);
                for (int i = 1; i < pts.Count; i++)
                    gctx.LineTo(pts[i], true, true);
            }
            sg.Freeze();
            dc.DrawGeometry(null, pen, sg);

            ArrowRenderer.DrawArrow(dc, endPt, new Vector(-inDir, 0), arrowId: 4, sizeCode: 2, lineWeight: 0.9, color: color);
        }

        private static bool IsGanttUnitBoundary(DateTime prevDt, DateTime curDt, int unit)
        {
            switch (unit)
            {
                case 0: return curDt.Year != prevDt.Year;
                case 1: return ((curDt.Month - 1) / 3) != ((prevDt.Month - 1) / 3) || curDt.Year != prevDt.Year;
                case 2: return curDt.Month != prevDt.Month || curDt.Year != prevDt.Year;
                case 3: return curDt.DayOfWeek == DayOfWeek.Monday;
                default: return true;
            }
        }

        private static string FormatGanttUnitLabel(DateTime dt, int unit, double cellW, bool isMajor)
        {
            switch (unit)
            {
                case 0:
                    return cellW >= 30.0
                        ? dt.ToString("yyyy", CultureInfo.InvariantCulture)
                        : dt.ToString("yy", CultureInfo.InvariantCulture);
                case 1:
                {
                    int q = (dt.Month - 1) / 3 + 1;
                    return (isMajor && cellW >= 54.0)
                        ? string.Format(CultureInfo.InvariantCulture, "{0} Q{1}", dt.Year, q)
                        : ("Q" + q.ToString(CultureInfo.InvariantCulture));
                }
                case 2:
                    if (isMajor && cellW >= 52.0) return dt.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                    if (cellW >= 26.0) return dt.ToString("MMM", CultureInfo.InvariantCulture);
                    return dt.Month.ToString(CultureInfo.InvariantCulture);
                case 3:
                    if (isMajor && cellW >= 64.0) return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (cellW >= 32.0) return dt.ToString("MM/dd", CultureInfo.InvariantCulture);
                    return dt.Day.ToString(CultureInfo.InvariantCulture);
                default:
                    return dt.Day.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string ResolveGanttCellValue(EddxGanttTask task, EddxGanttColumn col)
        {
            if (task.CellValues != null && task.CellValues.Count > 0)
            {
                if (!string.IsNullOrEmpty(col.Name) && task.CellValues.TryGetValue(col.Name, out var v1) && !string.IsNullOrEmpty(v1))
                    return v1;
                if (!string.IsNullOrEmpty(col.Title) && task.CellValues.TryGetValue(col.Title, out var v2) && !string.IsNullOrEmpty(v2))
                    return v2;
                if (col.Type > 0 && task.CellValues.TryGetValue(col.Type.ToString(CultureInfo.InvariantCulture), out var v3) && !string.IsNullOrEmpty(v3))
                    return v3;
            }

            switch (col.ColumnKind)
            {
                case GanttColumnKind.Id:
                    return task.Id.ToString(CultureInfo.InvariantCulture);
                case GanttColumnKind.Name:
                    return task.Name ?? string.Empty;
                case GanttColumnKind.Start:
                    return FormatOADate(task.Start);
                case GanttColumnKind.Finish:
                    return FormatOADate(task.Finish);
                case GanttColumnKind.Duration:
                    return task.Duration > 0.001
                        ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} d", task.Duration)
                        : string.Empty;
                case GanttColumnKind.Percent:
                {
                    double rawPct = TextLayoutHelper.SafeNum(task.Percent);
                    double pct = rawPct <= 1.01 ? rawPct * 100.0 : rawPct;
                    return string.Format(CultureInfo.InvariantCulture, "{0:0.#}%", pct);
                }
                case GanttColumnKind.Predecessors:
                    return task.Priority > 0 ? task.Priority.ToString(CultureInfo.InvariantCulture) : string.Empty;
                default:
                    if (col.Name != null)
                    {
                        if (col.Name.IndexOf("ID", StringComparison.OrdinalIgnoreCase) >= 0)
                            return task.Id.ToString(CultureInfo.InvariantCulture);
                        if (col.Name.IndexOf("Name", StringComparison.OrdinalIgnoreCase) >= 0)
                            return task.Name ?? string.Empty;
                        if (col.Name.IndexOf("Start", StringComparison.OrdinalIgnoreCase) >= 0)
                            return FormatOADate(task.Start);
                        if (col.Name.IndexOf("Finish", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            col.Name.IndexOf("End", StringComparison.OrdinalIgnoreCase) >= 0)
                            return FormatOADate(task.Finish);
                        if (col.Name.IndexOf("Dur", StringComparison.OrdinalIgnoreCase) >= 0)
                            return task.Duration > 0.001
                                ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} d", task.Duration)
                                : string.Empty;
                    }
                    return string.Empty;
            }
        }

        private static DateTime SafeAddDays(DateTime dtStart, int days)
        {
            if (days >= 0)
            {
                long maxWholeDays = (DateTime.MaxValue.Ticks - dtStart.Ticks) / TimeSpan.TicksPerDay;
                return days > maxWholeDays ? DateTime.MaxValue : dtStart.AddDays(days);
            }

            long minWholeDays = (DateTime.MinValue.Ticks - dtStart.Ticks) / TimeSpan.TicksPerDay;
            return days < minWholeDays ? DateTime.MinValue : dtStart.AddDays(days);
        }

        private static bool TryFromOADate(double oaDate, out DateTime dt)
        {
            dt = default;
            if (double.IsNaN(oaDate) || double.IsInfinity(oaDate) || oaDate < 1.0 || oaDate > 2958465.0)
                return false;
            try
            {
                dt = DateTime.FromOADate(oaDate);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string FormatOADate(double oaDate)
        {
            return TryFromOADate(oaDate, out var dt)
                ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : string.Empty;
        }

        private static void DrawGanttCellText(
            DrawingContext dc,
            string text,
            Rect rect,
            Typeface tf,
            double fontSize,
            Brush brush,
            TextAlignment align,
            double pixelsPerDip)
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
                MaxLineCount = 2,
                TextAlignment = align,
                Trimming = TextTrimming.CharacterEllipsis
            };

            double y = rect.Y + Math.Max(0.0, (rect.Height - ft.Height) * 0.5);
            dc.DrawText(ft, new Point(rect.X, y));
        }
    }
}
