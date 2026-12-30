using System;
using System.Text;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Models;

namespace EddxViewer.Rendering
{
    public static class TextLayoutHelper
    {
        public const double DefaultSafeFontSize = 10.0;
        public const double MinSafeFontSize = 0.5;
        public const double MaxSafeFontSize = 1000.0;
        public const double PointsToDipFactor = 96.0 / 72.0;

        private static readonly TextDecorationCollection FrozenUnderline = CreateFrozenDecorations(underline: true, strikethrough: false);
        private static readonly TextDecorationCollection FrozenStrikethrough = CreateFrozenDecorations(underline: false, strikethrough: true);
        private static readonly TextDecorationCollection FrozenUnderlineAndStrikethrough = CreateFrozenDecorations(underline: true, strikethrough: true);

        public static double SafePositiveFontSize(double size, double fallback = DefaultSafeFontSize)
        {
            double safeFallback = (double.IsNaN(fallback) || double.IsInfinity(fallback) || fallback <= 0.0)
                ? DefaultSafeFontSize
                : Clamp(fallback, MinSafeFontSize, MaxSafeFontSize);

            if (double.IsNaN(size) || double.IsInfinity(size) || size <= 0.0)
                return safeFallback;

            return Clamp(size, MinSafeFontSize, MaxSafeFontSize);
        }

        public static double SafePixelsPerDip(double pixelsPerDip)
        {
            if (double.IsNaN(pixelsPerDip) || double.IsInfinity(pixelsPerDip) || pixelsPerDip <= 0.1)
                return 1.0;
            return pixelsPerDip > 16.0 ? 16.0 : pixelsPerDip;
        }

        public static double SafeNum(double value, double fallback = 0.0)
        {
            return (double.IsNaN(value) || double.IsInfinity(value)) ? fallback : value;
        }

        public static double Clamp(double value, double min, double max)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return min;
            if (value < min)
                return min;
            if (value > max)
                return max;
            return value;
        }

        internal static TextDecorationCollection GetTextDecorations(CharStyleFlags flags)
        {
            bool hasUnderline = (flags & CharStyleFlags.Underline) != 0;
            bool hasStrike = (flags & CharStyleFlags.Strikethrough) != 0;
            if (hasUnderline && hasStrike)
                return FrozenUnderlineAndStrikethrough;
            if (hasUnderline)
                return FrozenUnderline;
            if (hasStrike)
                return FrozenStrikethrough;
            return null;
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

        public static string PreserveHangulWords(string text, ref char prevChar)
        {
            return PreserveHangulWords(text, ref prevChar, maxJoinedRunLength: 16);
        }

        public static string PreserveHangulWords(string text, ref char prevChar, int maxJoinedRunLength)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            bool needsJoin = false;
            char p = prevChar;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (ShouldInsertHangulWordJoiner(p, c))
                {
                    needsJoin = true;
                    break;
                }
                p = c;
            }

            if (!needsJoin)
            {
                prevChar = text[text.Length - 1];
                return text;
            }

            var sb = new StringBuilder(text.Length + text.Length / 2);
            p = prevChar;
            int idx = 0;
            while (idx < text.Length)
            {
                if (!IsHangulWordPartner(text[idx]))
                {
                    sb.Append(text[idx]);
                    p = text[idx];
                    idx++;
                    continue;
                }

                int runStart = idx;
                while (idx < text.Length && IsHangulWordPartner(text[idx]))
                    idx++;
                int runLen = idx - runStart;

                bool skipJoinForLongRun = maxJoinedRunLength > 0 && runLen > maxJoinedRunLength;
                for (int j = runStart; j < idx; j++)
                {
                    char c = text[j];
                    if (!skipJoinForLongRun && ShouldInsertHangulWordJoiner(p, c))
                        sb.Append('\u2060');
                    sb.Append(c);
                    p = c;
                }
            }

            prevChar = p;
            return sb.ToString();
        }

        public static bool ShouldInsertHangulWordJoiner(char prev, char curr)
        {
            if (prev == '\0' || prev == '\u2060' || curr == '\u2060')
                return false;
            return (IsHangulChar(prev) && IsHangulWordPartner(curr)) ||
                   (IsHangulWordPartner(prev) && IsHangulChar(curr));
        }

        public static bool IsHangulChar(char c)
        {
            return (c >= '\uAC00' && c <= '\uD7A3') ||
                   (c >= '\u1100' && c <= '\u11FF') ||
                   (c >= '\u3130' && c <= '\u318F') ||
                   (c >= '\uA960' && c <= '\uA97F') ||
                   (c >= '\uD7B0' && c <= '\uD7FF');
        }

        internal static bool IsHangulWordPartner(char c)
        {
            return IsHangulChar(c) ||
                   (c >= '0' && c <= '9') ||
                   (c >= 'A' && c <= 'Z') ||
                   (c >= 'a' && c <= 'z') ||
                   c == '_';
        }
    }
}
