using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text;

[assembly: SuppressMessage(
    "Naming",
    "CA1716:Identifiers should not match keywords",
    Justification = "C#-only WPF application; EddxViewer.Shared is the shared infrastructure namespace.",
    Scope = "namespace",
    Target = "~N:EddxViewer.Shared")]

namespace EddxViewer.Shared
{
    public static class AppLogger
    {
        private const long MaxLogFileBytes = 5L * 1024 * 1024;
        private static readonly object LogLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        public static string CurrentLogFilePath
        {
            get
            {
                try
                {
                    string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (string.IsNullOrWhiteSpace(baseDir))
                    {
                        baseDir = Path.GetTempPath();
                    }

                    string dateStamp = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    return Path.Combine(baseDir, "EddxViewer", "logs", "eddx-viewer-" + dateStamp + ".log");
                }
                catch
                {
                    return string.Empty;
                }
            }
        }

        public static void LogInfo(string context, string message)
        {
            WriteEntry("INFO", context, message, null);
        }

        public static void LogWarning(string context, string message)
        {
            RenderJob.Warn(context + " — " + message);
            WriteEntry("WARN", context, message, null);
        }

        public static void LogError(string context, Exception ex, string message = null)
        {
            WriteEntry("ERROR", context, message, ex);
        }

        private static void WriteEntry(string level, string context, string message, Exception ex)
        {
            try
            {
                string logPath = CurrentLogFilePath;
                if (string.IsNullOrEmpty(logPath))
                {
                    return;
                }

                string formatted = FormatEntry(level, context, message, ex);

                lock (LogLock)
                {
                    string dir = Path.GetDirectoryName(logPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    RotateIfOversized(logPath);
                    File.AppendAllText(logPath, formatted, Utf8NoBom);
                }
            }
            catch
            {
                // Never throw from logging infrastructure, even on read-only or full disks.
            }
        }

        private static string FormatEntry(string level, string context, string message, Exception ex)
        {
            var sb = new StringBuilder(256);
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
            sb.Append(" [");
            sb.Append(level);
            sb.Append("] [");
            sb.Append(string.IsNullOrWhiteSpace(context) ? "App" : context.Trim());
            sb.Append("] ");

            if (!string.IsNullOrWhiteSpace(message))
            {
                sb.Append(message.Trim());
            }

            if (ex != null)
            {
                if (!string.IsNullOrWhiteSpace(message))
                {
                    sb.Append(" | ");
                }

                sb.Append(ex.GetType().FullName);
                sb.Append(": ");
                sb.Append(ex.Message);

                if (!string.IsNullOrWhiteSpace(ex.StackTrace))
                {
                    sb.AppendLine();
                    sb.Append(ex.StackTrace);
                }

                Exception inner = ex.InnerException;
                int depth = 0;
                while (inner != null && depth < 4)
                {
                    sb.AppendLine();
                    sb.Append("  ---> Inner ");
                    sb.Append(inner.GetType().FullName);
                    sb.Append(": ");
                    sb.Append(inner.Message);
                    inner = inner.InnerException;
                    depth++;
                }
            }

            sb.AppendLine();
            return sb.ToString();
        }

        private static void RotateIfOversized(string logPath)
        {
            var info = new FileInfo(logPath);
            if (!info.Exists || info.Length < MaxLogFileBytes)
            {
                return;
            }

            string archivePath = logPath + ".1";
            if (File.Exists(archivePath))
            {
                File.Delete(archivePath);
            }

            File.Move(logPath, archivePath);
        }
    }
}
