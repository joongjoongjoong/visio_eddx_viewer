using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using EddxViewer.Shared;
using EddxViewer.Viewers;

namespace EddxViewer
{
    public partial class App : Application
    {
        private const string AppTitle = "Visio & EDDX Viewer";
        private const long CrashLoopWindowSeconds = 3;
        private const int MaxRecoverableExceptionsInWindow = 3;

        private readonly object _crashWindowLock = new object();
        private long _crashWindowStartTimestamp;
        private int _crashWindowCount;
        private int _showingErrorDialog;
        private Exception _lastReportedTerminatingException;
        private bool _globalHandlersRegistered;

        private void Application_Startup(object sender, StartupEventArgs e)
        {
            RegisterGlobalExceptionHandlers();

            if (!Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess)
            {
                AppLogger.LogWarning("App.Startup", "Rejected startup on non-64-bit OS or process.");
                MessageBox.Show(
                    "이 프로그램은 64비트 전용 프로그램입니다.\n64비트 Windows 환경에서 실행해 주세요.",
                    AppTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }

            UpdateStartupFlags updateFlags = AppUpdater.ParseStartupFlags(e?.Args);

            string cliCandidate = ExtractFirstFileArgument(e?.Args);
            string validInitialFile = null;
            string startupErrorMessage = null;

            if (!string.IsNullOrEmpty(cliCandidate))
            {
                if (!File.Exists(cliCandidate))
                {
                    AppLogger.LogWarning("App.Startup", $"CLI file argument does not exist: '{cliCandidate}'");
                    startupErrorMessage = $"지정한 파일을 찾을 수 없습니다.\n\n{cliCandidate}";
                }
                else if (!DiagramViewerDispatcher.IsSupportedFile(cliCandidate))
                {
                    AppLogger.LogWarning("App.Startup", $"CLI file argument has unsupported extension: '{cliCandidate}'");
                    startupErrorMessage =
                        $"지원하지 않는 파일 형식입니다.\n지원 형식: {DiagramViewerDispatcher.SupportedExtensionsDisplay}\n\n{cliCandidate}";
                }
                else
                {
                    validInitialFile = cliCandidate;
                }
            }

            var mainWindow = new MainWindow(
                validInitialFile,
                skipAutoUpdate: updateFlags.UpdateApplied,
                updatedFromVersion: updateFlags.UpdatedFromVersion);
            MainWindow = mainWindow;
            if (updateFlags.UpdateApplied)
                mainWindow.ContentRendered += (_, _) => AppUpdater.CleanupResidualFiles(AppUpdater.GetCurrentExecutablePath(), e.Args);
            mainWindow.Show();

            if (!string.IsNullOrEmpty(startupErrorMessage))
            {
                MessageBox.Show(
                    mainWindow,
                    startupErrorMessage,
                    AppTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        internal static string ExtractFirstFileArgument(string[] args)
        {
            if (args == null)
                return null;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.IsNullOrWhiteSpace(arg) || arg.StartsWith("--", StringComparison.Ordinal))
                    continue;

                return arg.Trim();
            }

            return null;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (MainWindow is IDisposable disposableWindow)
            {
                disposableWindow.Dispose();
            }

            UnregisterGlobalExceptionHandlers();
            base.OnExit(e);
        }

        private void RegisterGlobalExceptionHandlers()
        {
            if (_globalHandlersRegistered)
                return;

            _globalHandlersRegistered = true;
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        private void UnregisterGlobalExceptionHandlers()
        {
            if (!_globalHandlersRegistered)
                return;

            _globalHandlersRegistered = false;
            DispatcherUnhandledException -= OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            bool fatal = IsFatalException(e.Exception);
            bool crashLoop = !fatal && IsRapidRecursiveCrashLoop();

            if (fatal || crashLoop)
            {
                AppLogger.LogError(
                    "App.DispatcherUnhandledException",
                    e.Exception,
                    fatal
                        ? "Fatal UI exception; allowing process termination."
                        : "Rapid recursive UI exception loop detected; allowing process termination.");

                // Leave e.Handled = false so fatal state corruption or infinite crash loops terminate cleanly.
                if (e.Exception is not StackOverflowException)
                {
                    ShowErrorDialog(e.Exception, isTerminating: true);
                }
                return;
            }

            if (Volatile.Read(ref _showingErrorDialog) != 0)
            {
                AppLogger.LogError(
                    "App.DispatcherUnhandledException",
                    e.Exception,
                    "Unhandled UI dispatcher exception occurred while an error dialog is already displayed.");
                e.Handled = true;
                return;
            }

            AppLogger.LogError("App.DispatcherUnhandledException", e.Exception, "Unhandled UI dispatcher exception.");
            e.Handled = true;
            ShowErrorDialog(e.Exception, isTerminating: false);
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var ex = e.ExceptionObject as Exception;
            string termFlag = e.IsTerminating ? "true" : "false";
            AppLogger.LogError(
                "App.DomainUnhandledException",
                ex,
                $"AppDomain unhandled exception (IsTerminating={termFlag}).");

            if (ex is StackOverflowException)
                return;

            Exception alreadyReported = Volatile.Read(ref _lastReportedTerminatingException);
            if (IsSameReportedException(ex, alreadyReported))
                return;

            ShowErrorDialog(ex, isTerminating: e.IsTerminating);
        }

        private void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            AppLogger.LogError("App.UnobservedTaskException", e.Exception, "Unobserved background task exception.");
            e.SetObserved();

            if (IsFatalException(e.Exception))
                return;

            Exception ex = UnwrapException(e.Exception);
            Dispatcher dispatcher = Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                _ = dispatcher.BeginInvoke(new Action(() => ShowErrorDialog(ex, isTerminating: false)));
            }
            else
            {
                ShowErrorDialog(ex, isTerminating: false);
            }
        }

        private bool IsRapidRecursiveCrashLoop()
        {
            long now = Stopwatch.GetTimestamp();
            long windowTicks = Stopwatch.Frequency * CrashLoopWindowSeconds;

            lock (_crashWindowLock)
            {
                if (_crashWindowStartTimestamp == 0 || (now - _crashWindowStartTimestamp) > windowTicks)
                {
                    _crashWindowStartTimestamp = now;
                    _crashWindowCount = 1;
                    return false;
                }

                _crashWindowCount++;
                return _crashWindowCount > MaxRecoverableExceptionsInWindow;
            }
        }

        private static bool IsSameReportedException(Exception candidate, Exception reported)
        {
            if (candidate == null || reported == null)
                return false;

            if (ReferenceEquals(candidate, reported))
                return true;

            if (ReferenceEquals(candidate.InnerException, reported) ||
                ReferenceEquals(reported.InnerException, candidate))
                return true;

            return ReferenceEquals(UnwrapException(candidate), UnwrapException(reported));
        }

        private static bool IsFatalException(Exception ex)
        {
            if (ex == null)
                return false;

            if (ex is OutOfMemoryException ||
                ex is StackOverflowException ||
                ex is AccessViolationException)
            {
                return true;
            }

            if (ex is AggregateException agg)
            {
                var innerList = agg.InnerExceptions;
                for (int i = 0; i < innerList.Count; i++)
                {
                    if (IsFatalException(innerList[i]))
                        return true;
                }
            }

            return ex.InnerException != null && IsFatalException(ex.InnerException);
        }

        private static Exception UnwrapException(Exception ex)
        {
            if (ex is AggregateException agg)
            {
                AggregateException flattened = agg.Flatten();
                if (flattened.InnerExceptions.Count > 0)
                    return flattened.InnerExceptions[0];
            }
            return ex;
        }

        private void ShowErrorDialog(Exception exception, bool isTerminating)
        {
            if (Interlocked.CompareExchange(ref _showingErrorDialog, 1, 0) != 0)
                return;

            if (isTerminating && exception != null)
            {
                Volatile.Write(ref _lastReportedTerminatingException, exception);
            }

            try
            {
                Exception root = UnwrapException(exception);
                string detail = string.IsNullOrWhiteSpace(root?.Message)
                    ? "알 수 없는 오류가 발생했습니다."
                    : root.Message;

                string logPath = AppLogger.CurrentLogFilePath;
                string logNotice = string.IsNullOrWhiteSpace(logPath)
                    ? string.Empty
                    : $"\n\n로그 파일: {logPath}";

                string text = isTerminating
                    ? $"치명적인 오류가 발생하여 프로그램을 종료합니다.\n\n{detail}{logNotice}"
                    : $"예기치 않은 오류가 발생했습니다.\n\n{detail}\n\n문제가 반복되면 프로그램을 다시 시작해 주세요.{logNotice}";

                Window owner = null;
                try
                {
                    if (Dispatcher != null && Dispatcher.CheckAccess() && MainWindow != null && MainWindow.IsLoaded)
                        owner = MainWindow;
                }
                catch
                {
                    owner = null;
                }

                if (owner != null)
                {
                    MessageBox.Show(owner, text, AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                }
                else
                {
                    MessageBox.Show(text, AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch
            {
                // Avoid secondary crashes while reporting an unhandled exception.
            }
            finally
            {
                Interlocked.Exchange(ref _showingErrorDialog, 0);
            }
        }
    }
}
