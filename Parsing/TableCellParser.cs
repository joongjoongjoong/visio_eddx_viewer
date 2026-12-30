using System.Collections.Generic;
using System.Xml.Linq;
using EddxViewer.Models;

namespace EddxViewer.Parsing
{
    internal static class TableCellParser
    {
        internal static EddxTableCell ParseTableCell(
            XElement tcEl,
            EddxTheme theme,
            HashSet<string> mediaPaths = null)
        {
            if (tcEl == null)
                return null;

            var cell = new EddxTableCell
            {
                Borders = EddxParser.ParseInt(EddxParser.Attr(tcEl, "Borders"), (int)TableBorderFlags.All),
                Traits = EddxParser.ParseInt(EddxParser.Attr(tcEl, "Traits"), 0)
            };

            var pos = tcEl.Element("Position");
            if (pos != null)
            {
                cell.X = EddxParser.ParseDouble(EddxParser.Attr(pos, "X") ?? EddxParser.ElemV(pos, "X"), 0);
                cell.Y = EddxParser.ParseDouble(EddxParser.Attr(pos, "Y") ?? EddxParser.ElemV(pos, "Y"), 0);
                cell.Width = EddxParser.ParseDouble(EddxParser.Attr(pos, "Width") ?? EddxParser.ElemV(pos, "Width"), 0);
                cell.Height = EddxParser.ParseDouble(EddxParser.Attr(pos, "Height") ?? EddxParser.ElemV(pos, "Height"), 0);
            }

            var fmt = tcEl.Element("ShapeFormat");
            if (fmt != null)
            {
                cell.Fill = ShapeXmlParser.ParseFill(fmt.Element("FillFormat"), theme, mediaPaths);
                cell.Line = ShapeXmlParser.ParseLine(fmt.Element("LineFormat"), theme, mediaPaths);
            }

            cell.LeftLine = ParseCellEdgeLine(tcEl, fmt, "LeftLine", theme, mediaPaths);
            cell.TopLine = ParseCellEdgeLine(tcEl, fmt, "TopLine", theme, mediaPaths);
            cell.RightLine = ParseCellEdgeLine(tcEl, fmt, "RightLine", theme, mediaPaths);
            cell.BottomLine = ParseCellEdgeLine(tcEl, fmt, "BottomLine", theme, mediaPaths);

            var tb = tcEl.Element("TextBlock");
            EddxText txt = null;
            if (tb != null)
            {
                txt = ShapeXmlParser.ParseTextBlock(tb, theme);
            }
            else if (tcEl.Element("Text") != null)
            {
                txt = RtfTextParser.ParseLegacyRtfText(tcEl.Element("Text"), theme);
            }

            if (txt != null)
            {
                var margins = tcEl.Element("Margins");
                if (margins != null)
                {
                    txt.MarginLeft = EddxParser.ParseDouble(EddxParser.Attr(margins, "Left"), 2);
                    txt.MarginRight = EddxParser.ParseDouble(EddxParser.Attr(margins, "Right"), 2);
                    txt.MarginTop = EddxParser.ParseDouble(EddxParser.Attr(margins, "Top"), 2);
                    txt.MarginBottom = EddxParser.ParseDouble(EddxParser.Attr(margins, "Bottom"), 2);
                }

                txt.Transform = new EddxTransform
                {
                    Width = cell.Width,
                    Height = cell.Height,
                    GPinX = cell.X + cell.Width * 0.5,
                    GPinY = cell.Y + cell.Height * 0.5,
                    LocPinX = cell.Width * 0.5,
                    LocPinY = cell.Height * 0.5
                };
                cell.Text = txt;
            }

            return cell;
        }

        private static EddxLine ParseCellEdgeLine(
            XElement cellElement,
            XElement shapeFormatElement,
            string edgeElementName,
            EddxTheme theme,
            HashSet<string> mediaPaths)
        {
            var edgeEl = cellElement.Element(edgeElementName) ?? shapeFormatElement?.Element(edgeElementName);
            if (edgeEl == null)
                return null;

            return ShapeXmlParser.ParseLine(edgeEl.Element("LineFormat") ?? edgeEl, theme, mediaPaths);
        }
    }
}
