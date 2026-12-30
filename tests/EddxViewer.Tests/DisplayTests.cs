using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using EddxViewer.UI;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;

namespace EddxViewer.Tests
{
    internal static class DisplayTests
    {
        public static void HelpShortcut()
        {
            TestAssert.Equal(DiagramShortcutCommand.Help, DiagramShortcutRouter.ResolveWpfKey(
                System.Windows.Input.Key.F1, System.Windows.Input.ModifierKeys.None));
            TestAssert.Equal(DiagramShortcutCommand.Help, DiagramShortcutRouter.ResolveWinFormsKey(
                System.Windows.Forms.Keys.F1));
            TestAssert.Equal(DiagramShortcutCommand.None, DiagramShortcutRouter.ResolveWinFormsKey(
                System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.F1));
        }

        public static void FindAndPaper()
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 800, 600));
                dc.PushTransform(new TranslateTransform(100, 200));
                dc.PushTransform(new ScaleTransform(2, 2));
                dc.DrawText(new FormattedText("도면ABC abc", CultureInfo.GetCultureInfo("ko-KR"),
                    FlowDirection.LeftToRight, new Typeface("Malgun Gothic"), 14, Brushes.Black, 1),
                    new Point(10, 20));
                dc.Pop();
                dc.Pop();
            }
            drawing.Freeze();
            var text = new DiagramTextIndex(drawing, CancellationToken.None);
            var hits = text.Find("abc").ToList();
            TestAssert.Equal(2, hits.Count);
            TestAssert.True(hits[0].Left > 120 && hits[0].Top > 225 && hits[0].Top < 260);
            TestAssert.True(hits[1].Left > hits[0].Left);
            TestAssert.Equal(1, text.Find("면a").Count());
            TestAssert.Equal(0, text.Find("없는 글자").Count());
            VerifyPaper(drawing);
        }

        private static void VerifyPaper(DrawingGroup drawing)
        {
            var display = VectorDiagramHost.WithPaper(drawing, Brushes.Pink);
            TestAssert.True(((GeometryDrawing)display.Children[0]).Brush == Brushes.Pink);
            TestAssert.True(((GeometryDrawing)drawing.Children[0]).Brush != Brushes.Pink);
            TestAssert.True(drawing.Children[1] == display.Children[1]);
            TestAssert.True(VectorDiagramHost.WithPaper(drawing, null) == drawing);
        }

        public static void SearchExamples()
        {
            string root = Path.Combine(RepoLocator.FindRepoRoot(), "reference");
            using (var doc = new VsdxDiagramViewer().Load(Path.Combine(root, "vsdx", "vsdx_08_multi_page.vsdx")))
            {
                string[] queries = { "gateway", "challenge", "incident" };
                for (int i = 0; i < queries.Length; i++)
                {
                    var drawing = doc.Pages[i].GetOrRenderDrawing();
                    VerifyPaper(drawing);
                    var hits = new DiagramTextIndex(drawing, CancellationToken.None).Find(queries[i]);
                    var page = new Rect(0, 0, doc.Pages[i].Width, doc.Pages[i].Height);
                    TestAssert.True(hits.Any(r => page.Contains(r)), queries[i]);
                }
            }
            using (var doc = new EddxDiagramViewer().Load(Path.Combine(root, "eddx_template", "graph-chart",
                "1004328_Athlete_Power_Chart.eddx")))
            {
                var drawing = doc.Pages[0].GetOrRenderDrawing();
                VerifyPaper(drawing);
                TestAssert.True(new DiagramTextIndex(drawing, CancellationToken.None).Find("Attack").Any(), "EDDX chart");
            }
        }
    }
}
