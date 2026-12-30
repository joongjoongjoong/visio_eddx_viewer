using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EddxViewer.Export;
using EddxViewer.Shared;
using EddxViewer.UI;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;
using Microsoft.Win32;

namespace EddxViewer
{
    public sealed partial class MainWindow : Window, IDisposable
    {
        private void RefreshRecentFilesUi()
        {
            if (_disposed || RecentFilesPopupItemsPanel == null || EmptyRecentFilesItemsPanel == null)
                return;

            IReadOnlyList<string> recentFiles = _recentFilesStore.Load();
            var dropdownStyle = TryFindResource("ToolbarDropdownItemStyle") as Style;
            var emptyItemStyle = TryFindResource("RecentFileEmptyItemStyle") as Style;

            RecentFilesPopupItemsPanel.Children.Clear();
            EmptyRecentFilesItemsPanel.Children.Clear();

            bool hasItems = recentFiles.Count > 0;
            RecentFilesEmptyText.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            RecentFilesSeparator.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            ClearRecentFilesButton.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            EmptyRecentFilesPanel.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;

            for (int i = 0; i < recentFiles.Count; i++)
            {
                string filePath = recentFiles[i];
                string fileName = Path.GetFileName(filePath);
                if (string.IsNullOrEmpty(fileName))
                {
                    fileName = filePath;
                }

                string extLabel = (Path.GetExtension(filePath) ?? string.Empty).TrimStart('.').ToUpperInvariant();
                string dirPath = string.Empty;
                try
                {
                    dirPath = Path.GetDirectoryName(filePath) ?? string.Empty;
                }
                catch
                {
                    dirPath = string.Empty;
                }

                var popupRow = new Grid();
                popupRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                popupRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var popupName = new TextBlock
                {
                    Text = fileName,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                popupRow.Children.Add(popupName);

                if (!string.IsNullOrEmpty(extLabel))
                {
                    var badge = new TextBlock
                    {
                        Text = extLabel,
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(14, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    badge.SetResourceReference(TextBlock.ForegroundProperty, "ThemeMutedTextBrush");
                    Grid.SetColumn(badge, 1);
                    popupRow.Children.Add(badge);
                }

                var popupBtn = new Button
                {
                    Style = dropdownStyle,
                    ToolTip = filePath,
                    Content = popupRow
                };
                popupBtn.Click += (_, _) => OpenRecentFile(filePath);
                RecentFilesPopupItemsPanel.Children.Add(popupBtn);

                var emptyContent = new StackPanel();
                var emptyRow = new Grid();
                emptyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                emptyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var emptyFileName = new TextBlock
                {
                    Text = fileName,
                    FontSize = 12,
                    FontWeight = FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                emptyFileName.SetResourceReference(TextBlock.ForegroundProperty, "ThemePrimaryTextBrush");
                emptyRow.Children.Add(emptyFileName);

                if (!string.IsNullOrEmpty(extLabel))
                {
                    var emptyBadge = new TextBlock
                    {
                        Text = extLabel,
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(12, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    emptyBadge.SetResourceReference(TextBlock.ForegroundProperty, "ThemeMutedTextBrush");
                    Grid.SetColumn(emptyBadge, 1);
                    emptyRow.Children.Add(emptyBadge);
                }

                emptyContent.Children.Add(emptyRow);

                if (!string.IsNullOrEmpty(dirPath))
                {
                    var emptyDirText = new TextBlock
                    {
                        Text = dirPath,
                        FontSize = 11,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 1, 0, 0)
                    };
                    emptyDirText.SetResourceReference(TextBlock.ForegroundProperty, "ThemeSubtleTextBrush");
                    emptyContent.Children.Add(emptyDirText);
                }

                var contextMenu = new ContextMenu();
                var revealItem = new MenuItem { Header = "파일 탐색기에서 보기" };
                revealItem.Click += (_, _) => RevealRecentFileInExplorer(filePath, dirPath);
                var removeItem = new MenuItem { Header = "목록에서 삭제" };
                removeItem.Click += (_, _) => RemoveRecentFile(filePath);
                contextMenu.Items.Add(revealItem);
                contextMenu.Items.Add(new Separator());
                contextMenu.Items.Add(removeItem);

                var emptyBtn = new Button
                {
                    Style = emptyItemStyle,
                    ToolTip = filePath,
                    Content = emptyContent,
                    ContextMenu = contextMenu
                };
                emptyBtn.Click += (_, _) => OpenRecentFile(filePath);
                EmptyRecentFilesItemsPanel.Children.Add(emptyBtn);
            }
        }

        private void RevealRecentFileInExplorer(string filePath, string fallbackFolder)
        {
            if (_disposed || string.IsNullOrWhiteSpace(filePath))
                return;

            if (File.Exists(filePath) || (!string.IsNullOrWhiteSpace(fallbackFolder) && Directory.Exists(fallbackFolder)))
            {
                OpenExplorerLocation(filePath, fallbackFolder);
                return;
            }

            MessageBox.Show(
                this,
                $"파일과 폴더를 찾을 수 없습니다.\n\n{filePath}",
                DefaultWindowTitle,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        private void RemoveRecentFile(string filePath)
        {
            if (_disposed || string.IsNullOrWhiteSpace(filePath))
                return;

            _recentFilesStore.Remove(filePath);
            RefreshRecentFilesUi();
        }

        private async void OpenRecentFile(string filePath)
        {
            CloseRecentFilesMenu();
            if (_disposed || string.IsNullOrWhiteSpace(filePath))
                return;

            if (!DiagramViewerDispatcher.IsSupportedFile(filePath))
            {
                _recentFilesStore.Remove(filePath);
                RefreshRecentFilesUi();
                MessageBox.Show(
                    this,
                    $"지원하지 않는 파일 형식입니다.\n최근 파일 목록에서 제거했습니다.\n\n{filePath}",
                    DefaultWindowTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            int request = _loadVersion;
            while (!await Task.Run(() => File.Exists(filePath)))
            {
                if (_disposed || request != _loadVersion) return;
                var choice = MessageBox.Show(this,
                    $"파일에 접근할 수 없습니다.\n{filePath}\n\n예 — 다시 시도\n아니요 — 최근 목록에서 제거\n취소 — 목록에 유지",
                    DefaultWindowTitle, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
                if (choice == MessageBoxResult.Yes) continue;
                if (choice == MessageBoxResult.No) RemoveRecentFile(filePath);
                return;
            }
            if (!_disposed && request == _loadVersion) await LoadDocumentAsync(filePath);
        }

        private void RecentFilesPopup_Opened(object sender, EventArgs e)
        {
            if (RecentFilesMenuButton != null)
            {
                RecentFilesMenuButton.IsChecked = true;
            }
        }

        private void RecentFilesPopup_Closed(object sender, EventArgs e)
        {
            if (RecentFilesMenuButton != null)
            {
                RecentFilesMenuButton.IsChecked = false;
            }
        }

        private void ClearRecentFilesButton_Click(object sender, RoutedEventArgs e)
        {
            CloseRecentFilesMenu();
            _recentFilesStore.Clear();
            RefreshRecentFilesUi();
        }
    }
}
