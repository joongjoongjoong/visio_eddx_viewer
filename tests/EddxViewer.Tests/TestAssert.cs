using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;

namespace EddxViewer.Tests
{
    [Serializable]
    internal sealed class TestFailureException : Exception
    {
        public TestFailureException()
        {
        }

        public TestFailureException(string message)
            : base(message)
        {
        }

        public TestFailureException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        private TestFailureException(SerializationInfo info, StreamingContext context)
            : base(info, context)
        {
        }
    }

    internal static class TestAssert
    {
        public static void True(bool condition, string message = "Expected condition to be true.")
        {
            if (!condition)
            {
                throw new TestFailureException(message);
            }
        }

        public static void False(bool condition, string message = "Expected condition to be false.")
        {
            if (condition)
            {
                throw new TestFailureException(message);
            }
        }

        public static void NotNull(object value, string message = "Expected non-null reference.")
        {
            if (value == null)
            {
                throw new TestFailureException(message);
            }
        }

        public static void Null(object value, string message = "Expected null reference.")
        {
            if (value != null)
            {
                throw new TestFailureException($"{message} Actual: {value}");
            }
        }

        public static void Equal<T>(T expected, T actual, string message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                string prefix = string.IsNullOrEmpty(message) ? "Values are not equal." : message;
                throw new TestFailureException($"{prefix} Expected: <{expected}>, Actual: <{actual}>.");
            }
        }

        public static void EqualApprox(double expected, double actual, double tolerance = 1e-4, string message = null)
        {
            if (double.IsNaN(actual) || double.IsInfinity(actual) || Math.Abs(expected - actual) > tolerance)
            {
                string prefix = string.IsNullOrEmpty(message) ? "Floating-point values differ." : message;
                throw new TestFailureException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} Expected: {1:G17} (+/- {2:G6}), Actual: {3:G17}.",
                        prefix,
                        expected,
                        tolerance,
                        actual));
            }
        }

        public static void Same(object expected, object actual, string message = "Expected identical object references.")
        {
            if (!ReferenceEquals(expected, actual))
            {
                throw new TestFailureException(message);
            }
        }

        public static void NotSame(object first, object second, string message = "Expected distinct object references.")
        {
            if (ReferenceEquals(first, second))
            {
                throw new TestFailureException(message);
            }
        }

        public static void Contains(string expectedSubstring, string actualText, StringComparison comparison = StringComparison.Ordinal, string message = null)
        {
            if (actualText == null || actualText.IndexOf(expectedSubstring, comparison) < 0)
            {
                string prefix = string.IsNullOrEmpty(message) ? "Substring not found." : message;
                throw new TestFailureException($"{prefix} Expected to contain <{expectedSubstring}> inside <{actualText ?? "null"}>.");
            }
        }

        public static void DoesNotContain(string forbiddenSubstring, string actualText, StringComparison comparison = StringComparison.Ordinal, string message = null)
        {
            if (actualText != null && actualText.IndexOf(forbiddenSubstring, comparison) >= 0)
            {
                string prefix = string.IsNullOrEmpty(message) ? "Forbidden substring was found." : message;
                throw new TestFailureException($"{prefix} Did not expect <{forbiddenSubstring}> inside <{actualText}>.");
            }
        }

        public static TException Throws<TException>(Action action, string message = null)
            where TException : Exception
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            Exception caught = null;
#pragma warning disable CA1031 // Test assertion helper intentionally captures any thrown exception
            try
            {
                action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
#pragma warning restore CA1031

            if (caught is TException expectedEx)
            {
                return expectedEx;
            }

            string prefix = string.IsNullOrEmpty(message) ? "Unexpected exception outcome." : message;
            if (caught == null)
            {
                throw new TestFailureException($"{prefix} Expected <{typeof(TException).FullName}>, but no exception was thrown.");
            }

            throw new TestFailureException(
                $"{prefix} Expected <{typeof(TException).FullName}>, but <{caught.GetType().FullName}> was thrown: {caught.Message}",
                caught);
        }
    }
}
