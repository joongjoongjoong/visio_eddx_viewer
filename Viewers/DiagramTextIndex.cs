using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace EddxViewer.Viewers
{
    // Keep text and positions only. Retaining GlyphRuns would pin evicted pages.
    internal sealed class DiagramTextIndex
    {
        private sealed class Line
        {
            internal string Text;
            internal Matrix Transform;
            internal double Top, Bottom;
            internal double[] X;
        }

        private readonly List<Line> _lines = new List<Line>();
        internal long Weight { get; private set; }

        internal DiagramTextIndex(DrawingGroup drawing, CancellationToken token)
        {
            if (drawing != null) Visit(drawing, Matrix.Identity, token);
        }

        private void Visit(DrawingGroup group, Matrix parent, CancellationToken token)
        {
            if (group.Opacity <= 0) return;
            Matrix transform = (group.Transform?.Value ?? Matrix.Identity) * parent;
            var text = new StringBuilder();
            var positions = new List<double>();
            double baseline = 0, top = 0, bottom = 0;

            void Flush()
            {
                if (text.Length == 0) return;
                _lines.Add(new Line { Text = text.ToString(), X = positions.ToArray(),
                    Transform = transform, Top = top, Bottom = bottom });
                Weight += 192L + text.Length * 10L;
                text.Clear();
                positions.Clear();
            }

            foreach (var child in group.Children)
            {
                token.ThrowIfCancellationRequested();
                if (child is DrawingGroup nested)
                {
                    Flush();
                    Visit(nested, transform, token);
                    continue;
                }

                var run = (child as GlyphRunDrawing)?.GlyphRun;
                if (run?.Characters == null || run.Characters.Count == 0) continue;
                var origin = run.BaselineOrigin;
                double em = run.FontRenderingEmSize;
                // Font fallback or a style change can split a single word.
                if (text.Length != 0 && (Math.Abs(baseline - origin.Y) > em * .25 ||
                    Math.Abs(positions[positions.Count - 1] - origin.X) > em * .35)) Flush();

                double y = origin.Y - run.GlyphTypeface.Baseline * em;
                double endY = y + run.GlyphTypeface.Height * em;
                if (text.Length == 0)
                {
                    baseline = origin.Y;
                    top = y;
                    bottom = endY;
                    positions.Add(origin.X);
                }
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, endY);
                double x = origin.X;
                int direction = (run.BidiLevel & 1) == 0 ? 1 : -1;
                int glyph = 0;
                var clusters = run.ClusterMap;
                for (int i = 0; i < run.Characters.Count; i++)
                {
                    text.Append(run.Characters[i]);
                    int next = i + 1 == run.Characters.Count ? run.AdvanceWidths.Count :
                        clusters == null || clusters.Count == 0 ? i + 1 : clusters[i + 1];
                    while (glyph < next && glyph < run.AdvanceWidths.Count)
                        x += direction * run.AdvanceWidths[glyph++];
                    positions.Add(x);
                }
            }
            Flush();
        }

        internal IEnumerable<Rect> Find(string query)
        {
            if (string.IsNullOrEmpty(query)) yield break;
            foreach (var line in _lines)
            {
                int start = 0;
                while ((start = line.Text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    int end = start + query.Length;
                    int right = end;
                    while (right < line.X.Length - 1 && line.X[right] == line.X[start]) right++;
                    var rect = new Rect(new Point(line.X[start], line.Top), new Point(line.X[right], line.Bottom));
                    rect.Transform(line.Transform);
                    if (rect.Width > 0 && rect.Height > 0 && !double.IsInfinity(rect.Width + rect.Height))
                        yield return rect;
                    start = end;
                }
            }
        }
    }
}
