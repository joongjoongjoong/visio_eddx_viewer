using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WinForms = System.Windows.Forms;

namespace EddxViewer.Viewers
{
    public enum DiagramShortcutCommand
    {
        None = 0,
        OpenFile,
        ZoomIn,
        ZoomOut,
        PreviousPage,
        NextPage,
        Find,
        Help
    }

    /// <summary>
    /// Centralized keyboard shortcut router shared between WPF MainWindow and WinForms VisioAxControl (MAINT-02).
    /// </summary>
    public static class DiagramShortcutRouter
    {
        public static DiagramShortcutCommand ResolveWpfKey(Key key, ModifierKeys modifiers)
        {
            bool ctrlOnly = modifiers == ModifierKeys.Control;
            bool ctrlShift = modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
            bool noMods = modifiers == ModifierKeys.None;

            if (noMods && key == Key.F1) return DiagramShortcutCommand.Help;
            if (ctrlOnly && key == Key.F) return DiagramShortcutCommand.Find;
            if (ctrlOnly && key == Key.O)
                return DiagramShortcutCommand.OpenFile;

            if ((ctrlOnly && key == Key.Add) || ((ctrlOnly || ctrlShift) && key == Key.OemPlus))
                return DiagramShortcutCommand.ZoomIn;

            if (ctrlOnly && (key == Key.Subtract || key == Key.OemMinus))
                return DiagramShortcutCommand.ZoomOut;

            if ((noMods || ctrlOnly) && key == Key.PageUp)
                return DiagramShortcutCommand.PreviousPage;

            if ((noMods || ctrlOnly) && key == Key.PageDown)
                return DiagramShortcutCommand.NextPage;

            return DiagramShortcutCommand.None;
        }

        public static DiagramShortcutCommand ResolveWinFormsKey(WinForms.Keys keyData)
        {
            WinForms.Keys modifiers = keyData & WinForms.Keys.Modifiers;
            WinForms.Keys keyCode = keyData & WinForms.Keys.KeyCode;

            bool ctrlOnly = modifiers == WinForms.Keys.Control;
            bool ctrlShift = modifiers == (WinForms.Keys.Control | WinForms.Keys.Shift);
            bool noMods = modifiers == WinForms.Keys.None;

            if (noMods && keyCode == WinForms.Keys.F1) return DiagramShortcutCommand.Help;
            if (ctrlOnly && keyCode == WinForms.Keys.F) return DiagramShortcutCommand.Find;
            if (ctrlOnly && keyCode == WinForms.Keys.O)
                return DiagramShortcutCommand.OpenFile;

            if ((ctrlOnly && keyCode == WinForms.Keys.Add) || ((ctrlOnly || ctrlShift) && keyCode == WinForms.Keys.Oemplus))
                return DiagramShortcutCommand.ZoomIn;

            if (ctrlOnly && (keyCode == WinForms.Keys.Subtract || keyCode == WinForms.Keys.OemMinus))
                return DiagramShortcutCommand.ZoomOut;

            if ((noMods || ctrlOnly) && keyCode == WinForms.Keys.PageUp)
                return DiagramShortcutCommand.PreviousPage;

            if ((noMods || ctrlOnly) && keyCode == WinForms.Keys.PageDown)
                return DiagramShortcutCommand.NextPage;

            return DiagramShortcutCommand.None;
        }
    }

    /// <summary>
    /// Unified diagram session contract abstracting managed WPF vector rendering (EDDX / VSDX fallback)
    /// and 64-bit Native Microsoft Visio ActiveX hosting behind a single polymorphic interface (ARCH-01).
    /// </summary>
    public interface IDiagramSession : IDisposable
    {
        bool IsActive { get; }
        bool UsesWpfViewport { get; }
        string FilePath { get; }
        int PageCount { get; }
        int ActivePageIndex { get; }

        event Action<bool> StateChanged;

        IReadOnlyList<string> GetPageNames();
        int GetRecommendedSplashDelayMs(int pageIndex);
        Task<object> PreparePageAsync(int pageIndex, CancellationToken cancellationToken);
        bool ApplyPage(int pageIndex, object preparedState);

        void ActivateHost();
        void DeactivateHost();
        void OnWindowActivityChanged(bool isWindowActiveAndVisible);

        void FitToWindow();
        void ZoomBy(double factor);

        string FormatWindowTitle(string defaultTitle);
        string FormatStatusText();
    }
}
