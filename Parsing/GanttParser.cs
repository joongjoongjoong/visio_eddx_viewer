using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Parsing
{
    internal static class GanttParser
    {
        internal static EddxGanttData ParseGantt(XElement el, EddxShape shape, EddxTheme theme)
        {
            if (el == null)
                return null;

            var gantt = new EddxGanttData
            {
                FontFamily = theme?.DefaultFontFamily ?? "Arial",
                FontSize = 9.0,
                TextColor = theme?.DefaultTextColor ?? "#ff000000"
            };

            ApplyGanttDateSettings(el.Element("GanttDate"), gantt);
            ApplyGanttThemeAndDefaults(el.Element("GanttTheme"), shape, gantt);

            var colTypeToName = new Dictionary<int, string>();
            ParseGanttColumns(el.Element("GanttColumns"), gantt, theme, colTypeToName);
            ParseGanttTasks(el.Element("GanttTasks"), gantt, theme, colTypeToName);
            ParseGanttLinks(el.Element("GanttLinks"), gantt);

            return gantt;
        }

        private static void ApplyGanttDateSettings(XElement dateEl, EddxGanttData gantt)
        {
            if (dateEl == null)
                return;

            gantt.DateStart = EddxParser.ParseDouble(EddxParser.ElemV(dateEl, "StartDate"), 0);
            gantt.DateEnd = EddxParser.ParseDouble(EddxParser.ElemV(dateEl, "FinishDate"), 0);
            gantt.MajorUnit = EddxParser.ParseInt(EddxParser.ElemV(dateEl, "MajorUnit"), -1);
            gantt.MinorUnit = EddxParser.ParseInt(EddxParser.ElemV(dateEl, "MinorUnit"), -1);

            double titleH = EddxParser.ParseDouble(EddxParser.ElemV(dateEl, "TitleHeight"), 40.0);
            if (titleH > 0)
                gantt.HeaderHeight = titleH;
        }

        private static void ApplyGanttThemeAndDefaults(XElement themeEl, EddxShape shape, EddxGanttData gantt)
        {
            if (themeEl != null)
            {
                string connLine = EddxParser.Attr(themeEl, "ConnectLineFill");
                if (!string.IsNullOrWhiteSpace(connLine))
                    gantt.GridLineColor = connLine;

                string barColor = EddxParser.Attr(themeEl, "BNodeFillColor");
                if (!string.IsNullOrWhiteSpace(barColor))
                    gantt.TaskBarColor = barColor;

                string proColor = EddxParser.Attr(themeEl, "ProFillColor");
                if (!string.IsNullOrWhiteSpace(proColor))
                    gantt.MilestoneColor = proColor;

                string leftFill = EddxParser.Attr(themeEl, "LeftFillColor");
                if (!string.IsNullOrWhiteSpace(leftFill))
                    gantt.LeftFillColor = leftFill;

                string rightFill = EddxParser.Attr(themeEl, "RightFillColor");
                if (!string.IsNullOrWhiteSpace(rightFill))
                    gantt.RightFillColor = rightFill;

                string hdrBg = EddxParser.Attr(themeEl, "SelectFillColor");
                if (string.IsNullOrWhiteSpace(hdrBg))
                    hdrBg = leftFill;
                if (!string.IsNullOrWhiteSpace(hdrBg))
                    gantt.HeaderBgColor = hdrBg;
            }

            // In modern EdrawMax Gantt templates, a colored Solid ShapeFormat/FillFormat defines the header banner color
            if (shape?.Fill != null &&
                shape.Fill.Kind == FillKind.Solid &&
                !string.IsNullOrWhiteSpace(shape.Fill.Color) &&
                !ColorParser.IsNearWhite(shape.Fill.Color, 246) &&
                !ThemeParser.IsTransparentColor(shape.Fill.Color))
            {
                gantt.HeaderBgColor = shape.Fill.Color;
            }

            if (string.IsNullOrWhiteSpace(gantt.GridLineColor))
                gantt.GridLineColor = shape?.Line?.Fill?.Color ?? "#ffd7d7d7";
            if (string.IsNullOrWhiteSpace(gantt.TaskBarColor))
                gantt.TaskBarColor = "#ff467dfe";
            if (string.IsNullOrWhiteSpace(gantt.MilestoneColor))
                gantt.MilestoneColor = "#ffff5f5f";
            if (string.IsNullOrWhiteSpace(gantt.HeaderBgColor))
                gantt.HeaderBgColor = "#fff5f7fa";
        }

        private static void ParseGanttColumns(
            XElement colsEl,
            EddxGanttData gantt,
            EddxTheme theme,
            Dictionary<int, string> colTypeToName)
        {
            if (colsEl == null)
                return;

            var colsTf = colsEl.Element("TextFormat");
            if (colsTf != null)
            {
                var ch = colsTf.Element("Character");
                if (ch != null)
                {
                    string family = EddxParser.Attr(ch, "Family");
                    if (!string.IsNullOrWhiteSpace(family))
                        gantt.FontFamily = family;

                    double fs = EddxParser.ParseDouble(EddxParser.Attr(ch, "Size"), gantt.FontSize);
                    if (fs > 0)
                        gantt.FontSize = fs;
                }

                string tc = ThemeParser.ReadColor(colsTf.Element("Color"), theme) ?? EddxParser.Attr(ch, "Color");
                if (!string.IsNullOrWhiteSpace(tc))
                    gantt.TextColor = tc;
            }

            double leftSum = 0;
            foreach (var colEl in colsEl.Elements("Column"))
            {
                string name = EddxParser.Attr(colEl, "Name") ?? string.Empty;
                int type = EddxParser.ParseInt(EddxParser.Attr(colEl, "Type"), (int)GanttColumnKind.Unknown);
                double width = EddxParser.ParseDouble(EddxParser.Attr(colEl, "Width"), 80.0);
                bool hidden = EddxParser.ParseBool(EddxParser.Attr(colEl, "Hidden") ?? EddxParser.Attr(colEl, "Hide"), false);
                bool visible = !hidden && EddxParser.ParseBool(EddxParser.Attr(colEl, "Visible") ?? EddxParser.Attr(colEl, "Show"), true);

                string title = ShapeXmlParser.ExtractTextBlockPlainText(colEl.Element("GanttText")?.Element("TextBlock"));
                if (string.IsNullOrWhiteSpace(title))
                    title = name;

                gantt.Columns.Add(new EddxGanttColumn
                {
                    Name = name,
                    Title = title,
                    Width = width,
                    Visible = visible,
                    Type = type
                });

                if (type > 0 && !string.IsNullOrEmpty(name))
                    colTypeToName[type] = name;

                if (visible && width > 0)
                    leftSum += width;
            }

            gantt.ChartLeftX = leftSum;
        }

        private static void ParseGanttTasks(
            XElement tasksEl,
            EddxGanttData gantt,
            EddxTheme theme,
            Dictionary<int, string> colTypeToName)
        {
            if (tasksEl == null)
                return;

            bool rowHeightSet = false;
            foreach (var taskEl in tasksEl.Elements("Task"))
            {
                var task = ParseSingleGanttTask(taskEl, gantt, theme, colTypeToName, ref rowHeightSet);
                if (task != null)
                    gantt.Tasks.Add(task);
            }
        }

        private static EddxGanttTask ParseSingleGanttTask(
            XElement taskEl,
            EddxGanttData gantt,
            EddxTheme theme,
            Dictionary<int, string> colTypeToName,
            ref bool rowHeightSet)
        {
            var task = new EddxGanttTask
            {
                Id = EddxParser.ParseInt(EddxParser.Attr(taskEl, "ID"), 0),
                Name = EddxParser.Attr(taskEl, "Name") ?? string.Empty
            };

            var disp = taskEl.Element("Display");
            if (disp != null)
            {
                task.Collapsed = EddxParser.ParseBool(EddxParser.Attr(disp, "Collapsed"), false);
                task.Hidden = EddxParser.ParseBool(EddxParser.Attr(disp, "Hidden"), false);
                task.SuperTask = EddxParser.ParseBool(EddxParser.Attr(disp, "SuperTask"), false);
                task.Level = EddxParser.ParseInt(EddxParser.Attr(disp, "Level"), 0);
                task.PosY = EddxParser.ParseDouble(EddxParser.Attr(disp, "PosY"), 0);
                task.Height = EddxParser.ParseDouble(EddxParser.Attr(disp, "Height"), gantt.RowHeight);
                if (!rowHeightSet && task.Height > 1.0)
                {
                    gantt.RowHeight = task.Height;
                    rowHeightSet = true;
                }
            }

            var bar = taskEl.Element("Bar");
            if (bar != null)
            {
                task.BarX = EddxParser.ParseDouble(EddxParser.Attr(bar, "X"), 0);
                task.BarY = EddxParser.ParseDouble(EddxParser.Attr(bar, "Y"), 0);
                task.BarWidth = EddxParser.ParseDouble(EddxParser.Attr(bar, "Width"), 0);
                task.BarHeight = EddxParser.ParseDouble(EddxParser.Attr(bar, "Height"), 10.0);
                task.PercentX = EddxParser.ParseDouble(EddxParser.Attr(bar, "PercentX"), 0);
            }

            var data = taskEl.Element("Data");
            if (data != null)
            {
                task.Percent = EddxParser.ParseDouble(EddxParser.Attr(data, "Percent"), 0);
                task.Start = EddxParser.ParseDouble(EddxParser.Attr(data, "Start"), 0);
                task.Finish = EddxParser.ParseDouble(EddxParser.Attr(data, "Finish"), 0);
                task.Duration = EddxParser.ParseDouble(EddxParser.Attr(data, "Duration"), 0);
                task.Priority = EddxParser.ParseInt(EddxParser.Attr(data, "Priority"), 0);
                task.Milestone = EddxParser.ParseBool(EddxParser.Attr(data, "Milestone"), false);
                task.BarFillColor = EddxParser.Attr(data, "TaskBarFillColor");
            }

            if (string.IsNullOrWhiteSpace(task.BarFillColor))
            {
                var barFill = ShapeXmlParser.ParseFill(taskEl.Element("BarFormat")?.Element("FillFormat"), theme);
                task.BarFillColor = ShapeXmlParser.ExtractPrimaryFillColor(barFill);
            }

            var rowFill = ShapeXmlParser.ParseFill(taskEl.Element("FillFormat"), theme);
            task.RowFillColor = ShapeXmlParser.ExtractPrimaryFillColor(rowFill);

            var cellsEl = taskEl.Element("GanttCells");
            if (cellsEl != null)
            {
                foreach (var cellEl in cellsEl.Elements("GanttCell"))
                {
                    int cellType = EddxParser.ParseInt(EddxParser.Attr(cellEl, "Type"), (int)GanttColumnKind.Unknown);
                    string cellText = ShapeXmlParser.ExtractTextBlockPlainText(cellEl.Element("GanttText")?.Element("TextBlock"));
                    if (string.IsNullOrEmpty(cellText))
                        cellText = EddxParser.Attr(cellEl, "Text") ?? string.Empty;

                    if (cellType > 0)
                    {
                        task.CellValues[cellType.ToString(CultureInfo.InvariantCulture)] = cellText;
                        if (colTypeToName.TryGetValue(cellType, out var colName))
                            task.CellValues[colName] = cellText;
                        if (cellType == (int)GanttColumnKind.Name && !string.IsNullOrEmpty(cellText))
                            task.Name = cellText;
                    }
                }
            }

            return task;
        }

        private static void ParseGanttLinks(XElement linksEl, EddxGanttData gantt)
        {
            if (linksEl == null)
                return;

            foreach (var linkEl in linksEl.Elements("Link"))
            {
                int fromId = EddxParser.ParseInt(
                    EddxParser.Attr(linkEl, "BeginID") ?? EddxParser.Attr(linkEl, "FromID") ?? EddxParser.Attr(linkEl, "FromId"),
                    0);
                int toId = EddxParser.ParseInt(
                    EddxParser.Attr(linkEl, "EndID") ?? EddxParser.Attr(linkEl, "ToID") ?? EddxParser.Attr(linkEl, "ToId"),
                    0);
                if (fromId == 0 && toId == 0)
                    continue;

                int rawLinkType;
                string explicitType = EddxParser.Attr(linkEl, "Type");
                if (!string.IsNullOrWhiteSpace(explicitType))
                {
                    rawLinkType = EddxParser.ParseInt(explicitType, (int)GanttLinkKind.FinishToStart);
                }
                else
                {
                    bool bFromB = EddxParser.ParseBool(EddxParser.Attr(linkEl, "BFromB"), false);
                    bool eFromB = EddxParser.ParseBool(EddxParser.Attr(linkEl, "EFromB"), true);
                    GanttLinkKind resolvedKind;
                    if (!bFromB && eFromB)
                        resolvedKind = GanttLinkKind.FinishToStart;
                    else if (bFromB && eFromB)
                        resolvedKind = GanttLinkKind.StartToStart;
                    else if (!bFromB && !eFromB)
                        resolvedKind = GanttLinkKind.FinishToFinish;
                    else
                        resolvedKind = GanttLinkKind.StartToFinish;

                    rawLinkType = (int)resolvedKind;
                }

                gantt.Links.Add(new EddxGanttLink
                {
                    FromId = fromId,
                    ToId = toId,
                    Type = rawLinkType
                });
            }
        }
    }
}
