using System;
using System.Windows;
using System.Windows.Media;

namespace EddxViewer
{
    public sealed partial class MainWindow
    {
        private string _paperColor;

        private void ApplyDisplaySettings()
        {
            string hex = _paperColor = _appSettingsStore.GetDiagramBackground();
            var paper = hex.Length == 0 ? null : new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            paper?.Freeze();
            PaperLabel.Text = paper == null ? "원본" : hex;
            PaperSample.Background = paper ?? Brushes.White;
            DiagramHost.SetPaper(paper);
        }

        private void Paper_Click(object sender, RoutedEventArgs e)
        {
            CloseSettingsMenu();
            using (var dialog = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                Color = System.Drawing.ColorTranslator.FromHtml(_paperColor.Length == 0 ? "#FFFFFF" : _paperColor)
            })
            {
                if (dialog.ShowDialog(new DialogOwner(this)) != System.Windows.Forms.DialogResult.OK) return;
                var color = dialog.Color;
                SavePaper($"#{color.R:X2}{color.G:X2}{color.B:X2}");
            }
        }

        private sealed class DialogOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; }
            public DialogOwner(Window window) => Handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        }

        private void ResetPaper_Click(object sender, RoutedEventArgs e) => SavePaper("");

        private void SavePaper(string color)
        {
            _appSettingsStore.SetDiagramBackground(color);
            ApplyDisplaySettings();
            NotifySettingFailure();
        }
    }
}
