using System;
using System.IO;
using System.Threading;

namespace EddxViewer.Shared
{
    internal sealed class DocumentVersion
    {
        private readonly string _path;
        private readonly long _length;
        private readonly DateTime _written;

        public DocumentVersion(string path)
        {
            var info = new FileInfo(path);
            _path = info.FullName;
            _length = info.Length;
            _written = info.LastWriteTimeUtc;
        }

        public void Validate()
        {
            var info = new FileInfo(_path);
            if (!info.Exists || info.Length != _length || info.LastWriteTimeUtc != _written)
                throw new IOException("원본 파일이 변경되었거나 이동했습니다. 파일을 다시 열어 주세요.");
        }
    }

    // Cancellation belongs to the current render job, never to a retained lazy page.
    internal static class RenderJob
    {
        [ThreadStatic] private static CancellationToken _token;
        [ThreadStatic] internal static Action<string> Report;
        internal static void Warn(string message) => Report?.Invoke(message);
        public static void Check() => _token.ThrowIfCancellationRequested();
        public static T Run<T>(Func<T> work, CancellationToken token)
        {
            var previous = _token;
            _token = token;
            try { Check(); return work(); }
            finally { _token = previous; }
        }
    }
}
