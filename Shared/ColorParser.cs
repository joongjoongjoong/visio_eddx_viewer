using System.Windows.Media;

namespace EddxViewer.Shared
{
    public static class ColorParser
    {
        public static bool TryParseHexArgb(string hex, out Color color)
        {
            color = default;
            if (string.IsNullOrEmpty(hex))
            {
                return false;
            }

            int start = 0;
            int end = hex.Length - 1;

            while (start <= end && char.IsWhiteSpace(hex[start]))
            {
                start++;
            }

            while (end >= start && char.IsWhiteSpace(hex[end]))
            {
                end--;
            }

            if (start <= end && hex[start] == '#')
            {
                start++;
            }

            int len = end - start + 1;
            switch (len)
            {
                case 3:
                {
                    if (!TryParseNibble(hex[start], out int r) ||
                        !TryParseNibble(hex[start + 1], out int g) ||
                        !TryParseNibble(hex[start + 2], out int b))
                    {
                        return false;
                    }

                    color = Color.FromArgb(
                        255,
                        (byte)((r << 4) | r),
                        (byte)((g << 4) | g),
                        (byte)((b << 4) | b));
                    return true;
                }

                case 4:
                {
                    if (!TryParseNibble(hex[start], out int a) ||
                        !TryParseNibble(hex[start + 1], out int r) ||
                        !TryParseNibble(hex[start + 2], out int g) ||
                        !TryParseNibble(hex[start + 3], out int b))
                    {
                        return false;
                    }

                    color = Color.FromArgb(
                        (byte)((a << 4) | a),
                        (byte)((r << 4) | r),
                        (byte)((g << 4) | g),
                        (byte)((b << 4) | b));
                    return true;
                }

                case 6:
                {
                    if (!TryParseHexByte(hex, start, out byte r) ||
                        !TryParseHexByte(hex, start + 2, out byte g) ||
                        !TryParseHexByte(hex, start + 4, out byte b))
                    {
                        return false;
                    }

                    color = Color.FromArgb(255, r, g, b);
                    return true;
                }

                case 8:
                {
                    if (!TryParseHexByte(hex, start, out byte a) ||
                        !TryParseHexByte(hex, start + 2, out byte r) ||
                        !TryParseHexByte(hex, start + 4, out byte g) ||
                        !TryParseHexByte(hex, start + 6, out byte b))
                    {
                        return false;
                    }

                    color = Color.FromArgb(a, r, g, b);
                    return true;
                }

                default:
                    return false;
            }
        }

        public static Color ParseColor(string hex, Color fallback)
        {
            return TryParseHexArgb(hex, out Color parsed) ? parsed : fallback;
        }

        public static bool IsNearWhite(string hex, byte threshold = 245)
        {
            if (!TryParseHexArgb(hex, out Color c))
            {
                return false;
            }

            return c.A > 0 && c.R >= threshold && c.G >= threshold && c.B >= threshold;
        }

        private static bool TryParseHexByte(string s, int offset, out byte result)
        {
            if (TryParseNibble(s[offset], out int hi) && TryParseNibble(s[offset + 1], out int lo))
            {
                result = (byte)((hi << 4) | lo);
                return true;
            }

            result = 0;
            return false;
        }

        private static bool TryParseNibble(char c, out int value)
        {
            if (c >= '0' && c <= '9')
            {
                value = c - '0';
                return true;
            }

            if (c >= 'A' && c <= 'F')
            {
                value = c - 'A' + 10;
                return true;
            }

            if (c >= 'a' && c <= 'f')
            {
                value = c - 'a' + 10;
                return true;
            }

            value = 0;
            return false;
        }
    }
}
