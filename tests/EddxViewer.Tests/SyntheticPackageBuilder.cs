using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace EddxViewer.Tests
{
    internal static class SyntheticPackageBuilder
    {
        public static void WriteZipPackage(string outputFilePath, IReadOnlyDictionary<string, string> textEntries)
        {
            using (FileStream fs = new FileStream(outputFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                foreach (KeyValuePair<string, string> kv in textEntries)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(kv.Key, CompressionLevel.Fastest);
                    using (Stream entryStream = entry.Open())
                    {
                        byte[] utf8 = Encoding.UTF8.GetBytes(kv.Value);
                        entryStream.Write(utf8, 0, utf8.Length);
                    }
                }
            }
        }

        public static string BuildDeepNestedEddxPageXml(int depth)
        {
            StringBuilder sb = new StringBuilder(depth * 180 + 256);
            sb.Append("<Page ID=\"1\" Name=\"DeepPage\">");
            sb.Append("<PageProps><Width V=\"800\"/><Height V=\"600\"/></PageProps>");

            for (int i = 1; i <= depth; i++)
            {
                sb.Append("<Shape ID=\"");
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
                sb.Append("\" Type=\"Group\">");
                sb.Append("<Transform><Width V=\"100\"/><Height V=\"80\"/><GPinX V=\"50\"/><GPinY V=\"40\"/><LocPinX V=\"50\"/><LocPinY V=\"40\"/></Transform>");
                if (i == depth)
                {
                    sb.Append("<Geometries><Geometry><MoveTo><X V=\"0\"/><Y V=\"0\"/></MoveTo><LineTo><X V=\"20\"/><Y V=\"20\"/></LineTo></Geometry></Geometries>");
                }
                else
                {
                    sb.Append("<Shapes>");
                }
            }

            for (int i = depth; i >= 1; i--)
            {
                if (i < depth)
                {
                    sb.Append("</Shapes>");
                }

                sb.Append("</Shape>");
            }

            sb.Append("</Page>");
            return sb.ToString();
        }

        public static void WriteDeepNestedVsdxPackage(string outputFilePath, int depth)
        {
            StringBuilder pageSb = new StringBuilder(depth * 220 + 256);
            pageSb.Append("<PageContents xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\"><Shapes>");

            for (int i = 1; i <= depth; i++)
            {
                pageSb.Append("<Shape ID=\"");
                pageSb.Append(i.ToString(CultureInfo.InvariantCulture));
                pageSb.Append("\" Type=\"Group\">");
                pageSb.Append("<Cell N=\"PinX\" V=\"2\"/><Cell N=\"PinY\" V=\"2\"/><Cell N=\"Width\" V=\"2\"/><Cell N=\"Height\" V=\"2\"/>");
                if (i == depth)
                {
                    pageSb.Append("<Section N=\"Geometry\" IX=\"0\">");
                    pageSb.Append("<Row T=\"MoveTo\" IX=\"1\"><Cell N=\"X\" V=\"0\"/><Cell N=\"Y\" V=\"0\"/></Row>");
                    pageSb.Append("<Row T=\"LineTo\" IX=\"2\"><Cell N=\"X\" V=\"1\"/><Cell N=\"Y\" V=\"1\"/></Row>");
                    pageSb.Append("</Section>");
                }
                else
                {
                    pageSb.Append("<Shapes>");
                }
            }

            for (int i = depth; i >= 1; i--)
            {
                if (i < depth)
                {
                    pageSb.Append("</Shapes>");
                }

                pageSb.Append("</Shape>");
            }

            pageSb.Append("</Shapes></PageContents>");

            Dictionary<string, string> entries = new Dictionary<string, string>
            {
                ["_rels/.rels"] =
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/document\" Target=\"visio/document.xml\"/>" +
                    "</Relationships>",
                ["visio/document.xml"] =
                    "<VisioDocument xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\"/>",
                ["visio/_rels/document.xml.rels"] =
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/pages\" Target=\"pages/pages.xml\"/>" +
                    "</Relationships>",
                ["visio/pages/pages.xml"] =
                    "<Pages xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                    "<Page ID=\"0\" NameU=\"Page-1\" Name=\"Page-1\">" +
                    "<PageSheet><Cell N=\"PageWidth\" V=\"8.5\"/><Cell N=\"PageHeight\" V=\"11\"/></PageSheet>" +
                    "<Rel r:id=\"rId1\"/>" +
                    "</Page></Pages>",
                ["visio/pages/_rels/pages.xml.rels"] =
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/page\" Target=\"page1.xml\"/>" +
                    "</Relationships>",
                ["visio/pages/page1.xml"] = pageSb.ToString()
            };

            WriteZipPackage(outputFilePath, entries);
        }
    }
}
