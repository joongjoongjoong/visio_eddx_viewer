using System;
using System.Globalization;

namespace EddxViewer.Shared
{
    public static class NumberParser
    {
        public static double SanitizeDouble(double value, double fallback = 0.0)
        {
            return (double.IsNaN(value) || double.IsInfinity(value)) ? fallback : value;
        }

        public static bool TryParseFiniteDouble(string text, out double value)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                value = 0.0;
                return false;
            }

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
                !double.IsNaN(parsed) &&
                !double.IsInfinity(parsed))
            {
                value = parsed;
                return true;
            }

            value = 0.0;
            return false;
        }

        public static double ParseDouble(string text, double fallback = 0.0)
        {
            return TryParseFiniteDouble(text, out double parsed) ? parsed : fallback;
        }

        public static int ParseInt(string text, int fallback = 0)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return fallback;
            }

            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val))
            {
                return val;
            }

            if (TryParseFiniteDouble(text, out double dval))
            {
                double rounded = Math.Round(dval);
                if (rounded >= int.MinValue && rounded <= int.MaxValue)
                {
                    return (int)rounded;
                }
            }

            return fallback;
        }
    }
}
