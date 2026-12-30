using System;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Media;
using EddxViewer.UI;
using Microsoft.Win32;

namespace EddxViewer.Shared
{
    public static class AppThemeManager
    {
        private const string WindowsPersonalizeSubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const string AppsUseLightThemeValueName = "AppsUseLightTheme";
        private const string ThemeDictionaryMarkerKey = "__EddxViewerThemePalette";

        public static bool IsSystemDarkMode()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(WindowsPersonalizeSubKey, writable: false))
                {
                    if (key == null)
                        return false;

                    object raw = key.GetValue(AppsUseLightThemeValueName);
                    if (raw is int intVal)
                        return intVal == 0;

                    if (raw is long longVal)
                        return longVal == 0;

                    return false;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is SecurityException || ex is IOException || ex is ObjectDisposedException)
            {
                AppLogger.LogWarning("AppThemeManager.IsSystemDarkMode", $"Failed to query Windows theme preference: {ex.Message}");
                return false;
            }
        }

        public static bool ResolveEffectiveIsDark(AppThemeMode mode, Func<bool> systemIsDarkProvider = null)
        {
            switch (mode)
            {
                case AppThemeMode.Dark:
                    return true;
                case AppThemeMode.Light:
                    return false;
                default:
                    return (systemIsDarkProvider ?? IsSystemDarkMode)();
            }
        }

        public static string FormatThemeModeDescription(AppThemeMode mode, bool effectiveIsDark)
        {
            switch (mode)
            {
                case AppThemeMode.Light:
                    return "라이트";
                case AppThemeMode.Dark:
                    return "다크";
                default:
                    return effectiveIsDark ? "시스템 설정 (다크)" : "시스템 설정 (라이트)";
            }
        }

        public static bool ApplyTheme(AppThemeMode mode, Window window = null, Func<bool> systemIsDarkProvider = null)
        {
            bool isDark = ResolveEffectiveIsDark(mode, systemIsDarkProvider);
            ResourceDictionary palette = BuildThemeDictionary(isDark);

            ResourceDictionary hostResources = Application.Current != null
                ? Application.Current.Resources
                : window?.Resources;

            if (hostResources != null)
            {
                var merged = hostResources.MergedDictionaries;
                for (int i = merged.Count - 1; i >= 0; i--)
                {
                    if (merged[i] != null && merged[i].Contains(ThemeDictionaryMarkerKey))
                    {
                        merged.RemoveAt(i);
                    }
                }

                merged.Add(palette);
            }

            if (window != null)
            {
                WindowChromeDpiHelper.ApplyTitleBarDarkMode(window, isDark);
            }

            return isDark;
        }

        internal static ResourceDictionary BuildThemeDictionary(bool isDark)
        {
            var dict = new ResourceDictionary
            {
                [ThemeDictionaryMarkerKey] = isDark ? "Dark" : "Light"
            };

            if (!isDark)
            {
                AddBrush(dict, "ThemeWindowBackgroundBrush", 0xF7, 0xF7, 0xF7);
                AddBrush(dict, "ThemeToolbarBorderBrush", 0xD6, 0xD6, 0xD6);
                AddBrush(dict, "ThemeToolbarTopHighlightBrush", 0xEA, 0xEA, 0xEA);
                AddBrush(dict, "ThemeToolbarSeparatorBrush", 0xD4, 0xD4, 0xD4);
                AddBrush(dict, "ThemeViewportBackgroundBrush", 0xD6, 0xD6, 0xD6);
                AddBrush(dict, "ThemePageBorderBrush", 0x9E, 0x9E, 0x9E);

                AddBrush(dict, "ThemePrimaryTextBrush", 0x1F, 0x1F, 0x1F);
                AddBrush(dict, "ThemeHeadingTextBrush", 0x33, 0x33, 0x33);
                AddBrush(dict, "ThemeSecondaryTextBrush", 0x55, 0x55, 0x55);
                AddBrush(dict, "ThemeMutedTextBrush", 0x6B, 0x72, 0x80);
                AddBrush(dict, "ThemeSubtleTextBrush", 0x66, 0x66, 0x66);
                AddBrush(dict, "ThemeDisabledTextBrush", 0x88, 0x88, 0x88);

                AddBrush(dict, "ThemeAccentTextBrush", 0x00, 0x5A, 0x9E);
                AddBrush(dict, "ThemeAccentBackgroundBrush", 0x00, 0x78, 0xD7);
                AddBrush(dict, "ThemeSwitchOffTrackBrush", 0xC4, 0xC4, 0xC4);

                AddBrush(dict, "ThemeHoverBackgroundBrush", 0x0E, 0x00, 0x00, 0x00);
                AddBrush(dict, "ThemeHoverBorderBrush", 0x14, 0x00, 0x00, 0x00);
                AddBrush(dict, "ThemePressedBackgroundBrush", 0x18, 0x00, 0x00, 0x00);
                AddBrush(dict, "ThemePressedBorderBrush", 0x22, 0x00, 0x00, 0x00);

                AddBrush(dict, "ThemeToggleCheckedBackgroundBrush", 0xE5, 0xF0, 0xFA);
                AddBrush(dict, "ThemeToggleCheckedBorderBrush", 0x9D, 0xC5, 0xEC);
                AddBrush(dict, "ThemeToggleCheckedHoverBackgroundBrush", 0xD8, 0xE9, 0xF8);
                AddBrush(dict, "ThemeToggleCheckedHoverBorderBrush", 0x84, 0xB6, 0xE6);
                AddBrush(dict, "ThemeTogglePressedBackgroundBrush", 0xCC, 0xE2, 0xF6);
                AddBrush(dict, "ThemeTogglePressedBorderBrush", 0x74, 0xAA, 0xE0);

                AddBrush(dict, "ThemePopupBackgroundBrush", 0xFF, 0xFF, 0xFF);
                AddBrush(dict, "ThemePopupBorderBrush", 0xCF, 0xCF, 0xCF);
                AddBrush(dict, "ThemePopupSeparatorBrush", 0xEA, 0xEA, 0xEA);
                AddBrush(dict, "ThemePopupShadowOuterBrush", 0x12, 0x00, 0x00, 0x00);
                AddBrush(dict, "ThemePopupShadowInnerBrush", 0x18, 0x00, 0x00, 0x00);
                AddBrush(dict, "ThemeDropdownHoverBrush", 0xF0, 0xF2, 0xF5);
                AddBrush(dict, "ThemeDropdownPressedBrush", 0xE4, 0xE8, 0xEE);

                AddBrush(dict, "ThemeSegmentTrackBrush", 0xEC, 0xEE, 0xF1);
                AddBrush(dict, "ThemeSegmentTrackBorderBrush", 0xD5, 0xD8, 0xDD);
                AddBrush(dict, "ThemeSegmentSelectedBrush", 0xFF, 0xFF, 0xFF);
                AddBrush(dict, "ThemeSegmentSelectedBorderBrush", 0xC4, 0xC8, 0xCE);

                AddBrush(dict, "ThemeSidebarBackgroundBrush", 0xEF, 0xEF, 0xEF);
                AddBrush(dict, "ThemeSidebarBorderBrush", 0xCF, 0xCF, 0xCF);
                AddBrush(dict, "ThemeCardBackgroundBrush", 0xFF, 0xFF, 0xFF);
                AddBrush(dict, "ThemeCardBorderBrush", 0xD4, 0xD4, 0xD4);
                AddBrush(dict, "ThemeCardHoverBackgroundBrush", 0xE5, 0xF1, 0xFB);
                AddBrush(dict, "ThemeCardHoverBorderBrush", 0x00, 0x78, 0xD7);
                AddBrush(dict, "ThemeCardPressedBackgroundBrush", 0xCC, 0xE4, 0xF7);
                AddBrush(dict, "ThemeCardPressedBorderBrush", 0x00, 0x54, 0x99);

                AddBrush(dict, "ThemeClassicButtonBackgroundBrush", 0xE1, 0xE1, 0xE1);
                AddBrush(dict, "ThemeClassicButtonBorderBrush", 0xAD, 0xAD, 0xAD);
                AddBrush(dict, "ThemeClassicButtonForegroundBrush", 0x11, 0x11, 0x11);

                AddBrush(dict, "ThemeBottomBarBackgroundBrush", 0xF0, 0xF0, 0xF0);
                AddBrush(dict, "ThemeBottomBarBorderBrush", 0xB8, 0xB8, 0xB8);
                AddBrush(dict, "ThemeTabNavBorderBrush", 0xBD, 0xBD, 0xBD);
                AddBrush(dict, "ThemeTabNavForegroundBrush", 0x1A, 0x1A, 0x1A);
                AddBrush(dict, "ThemeTabNavHoverBackgroundBrush", 0xE2, 0xE2, 0xE2);
                AddBrush(dict, "ThemeTabNavHoverBorderBrush", 0xBD, 0xBD, 0xBD);
                AddBrush(dict, "ThemeTabNavPressedBackgroundBrush", 0xD0, 0xD0, 0xD0);
                AddBrush(dict, "ThemeTabNavPressedBorderBrush", 0x9E, 0x9E, 0x9E);
                AddBrush(dict, "ThemeTabNavDisabledForegroundBrush", 0xB5, 0xB5, 0xB5);

                AddBrush(dict, "ThemeTabInactiveBackgroundBrush", 0xE5, 0xE5, 0xE5);
                AddBrush(dict, "ThemeTabInactiveBorderBrush", 0xAE, 0xAE, 0xAE);
                AddBrush(dict, "ThemeTabInactiveForegroundBrush", 0x38, 0x38, 0x38);
                AddBrush(dict, "ThemeTabHoverBackgroundBrush", 0xF3, 0xF3, 0xF3);
                AddBrush(dict, "ThemeTabHoverForegroundBrush", 0x11, 0x11, 0x11);
                AddBrush(dict, "ThemeTabSelectedBackgroundBrush", 0xFF, 0xFF, 0xFF);
                AddBrush(dict, "ThemeTabSelectedBorderBrush", 0x8C, 0x8C, 0x8C);
                AddBrush(dict, "ThemeTabSelectedForegroundBrush", 0x11, 0x11, 0x11);

                AddBrush(dict, "ThemeSplitterBarBackgroundBrush", 0xD6, 0xD6, 0xD6);
                AddBrush(dict, "ThemeSplitterBarBorderBrush", 0x8E, 0x8E, 0x8E);
                AddBrush(dict, "ThemeSplitterBarHighlightBrush", 0xFF, 0xFF, 0xFF);
                AddBrush(dict, "ThemeSplitterBarHoverBackgroundBrush", 0xC8, 0xC8, 0xC8);
                AddBrush(dict, "ThemeSplitterBarHoverBorderBrush", 0x6E, 0x6E, 0x6E);

                AddBrush(dict, "ThemeScrollThumbBrush", 0x88, 0x88, 0x88);
                AddBrush(dict, "ThemeScrollThumbHoverBrush", 0x60, 0x60, 0x60);
                AddBrush(dict, "ThemeScrollThumbDragBrush", 0x40, 0x40, 0x40);
                AddBrush(dict, "ThemeScrollBarBorderBrush", 0xC4, 0xC4, 0xC4);
            }
            else
            {
                AddBrush(dict, "ThemeWindowBackgroundBrush", 0x20, 0x20, 0x20);
                AddBrush(dict, "ThemeToolbarBorderBrush", 0x33, 0x33, 0x33);
                AddBrush(dict, "ThemeToolbarTopHighlightBrush", 0x2A, 0x2A, 0x2A);
                AddBrush(dict, "ThemeToolbarSeparatorBrush", 0x40, 0x40, 0x40);
                AddBrush(dict, "ThemeViewportBackgroundBrush", 0x18, 0x18, 0x18);
                AddBrush(dict, "ThemePageBorderBrush", 0x44, 0x44, 0x44);

                AddBrush(dict, "ThemePrimaryTextBrush", 0xEC, 0xEC, 0xEC);
                AddBrush(dict, "ThemeHeadingTextBrush", 0xF0, 0xF0, 0xF0);
                AddBrush(dict, "ThemeSecondaryTextBrush", 0xB4, 0xB4, 0xB4);
                AddBrush(dict, "ThemeMutedTextBrush", 0x9C, 0xA3, 0xAF);
                AddBrush(dict, "ThemeSubtleTextBrush", 0x9A, 0x9A, 0x9A);
                AddBrush(dict, "ThemeDisabledTextBrush", 0x6B, 0x6B, 0x6B);

                AddBrush(dict, "ThemeAccentTextBrush", 0x68, 0xB8, 0xFF);
                AddBrush(dict, "ThemeAccentBackgroundBrush", 0x2B, 0x8A, 0xE2);
                AddBrush(dict, "ThemeSwitchOffTrackBrush", 0x52, 0x52, 0x52);

                AddBrush(dict, "ThemeHoverBackgroundBrush", 0x18, 0xFF, 0xFF, 0xFF);
                AddBrush(dict, "ThemeHoverBorderBrush", 0x22, 0xFF, 0xFF, 0xFF);
                AddBrush(dict, "ThemePressedBackgroundBrush", 0x26, 0xFF, 0xFF, 0xFF);
                AddBrush(dict, "ThemePressedBorderBrush", 0x34, 0xFF, 0xFF, 0xFF);

                AddBrush(dict, "ThemeToggleCheckedBackgroundBrush", 0x1E, 0x3A, 0x5F);
                AddBrush(dict, "ThemeToggleCheckedBorderBrush", 0x3B, 0x6E, 0xA5);
                AddBrush(dict, "ThemeToggleCheckedHoverBackgroundBrush", 0x26, 0x49, 0x75);
                AddBrush(dict, "ThemeToggleCheckedHoverBorderBrush", 0x4C, 0x82, 0xBC);
                AddBrush(dict, "ThemeTogglePressedBackgroundBrush", 0x2D, 0x55, 0x88);
                AddBrush(dict, "ThemeTogglePressedBorderBrush", 0x5A, 0x92, 0xCE);

                AddBrush(dict, "ThemePopupBackgroundBrush", 0x2B, 0x2B, 0x2B);
                AddBrush(dict, "ThemePopupBorderBrush", 0x45, 0x45, 0x45);
                AddBrush(dict, "ThemePopupSeparatorBrush", 0x3D, 0x3D, 0x3D);
                AddBrush(dict, "ThemePopupShadowOuterBrush", 0x28, 0x00, 0x00, 0x00);
                AddBrush(dict, "ThemePopupShadowInnerBrush", 0x3A, 0x00, 0x00, 0x00);
                AddBrush(dict, "ThemeDropdownHoverBrush", 0x38, 0x38, 0x38);
                AddBrush(dict, "ThemeDropdownPressedBrush", 0x44, 0x44, 0x44);

                AddBrush(dict, "ThemeSegmentTrackBrush", 0x1E, 0x1E, 0x1E);
                AddBrush(dict, "ThemeSegmentTrackBorderBrush", 0x3F, 0x3F, 0x3F);
                AddBrush(dict, "ThemeSegmentSelectedBrush", 0x3B, 0x3B, 0x3B);
                AddBrush(dict, "ThemeSegmentSelectedBorderBrush", 0x5C, 0x5C, 0x5C);

                AddBrush(dict, "ThemeSidebarBackgroundBrush", 0x24, 0x24, 0x24);
                AddBrush(dict, "ThemeSidebarBorderBrush", 0x38, 0x38, 0x38);
                AddBrush(dict, "ThemeCardBackgroundBrush", 0x2E, 0x2E, 0x2E);
                AddBrush(dict, "ThemeCardBorderBrush", 0x44, 0x44, 0x44);
                AddBrush(dict, "ThemeCardHoverBackgroundBrush", 0x22, 0x3A, 0x52);
                AddBrush(dict, "ThemeCardHoverBorderBrush", 0x4D, 0xA3, 0xFF);
                AddBrush(dict, "ThemeCardPressedBackgroundBrush", 0x2A, 0x47, 0x66);
                AddBrush(dict, "ThemeCardPressedBorderBrush", 0x6B, 0xB5, 0xFF);

                AddBrush(dict, "ThemeClassicButtonBackgroundBrush", 0x33, 0x33, 0x33);
                AddBrush(dict, "ThemeClassicButtonBorderBrush", 0x52, 0x52, 0x52);
                AddBrush(dict, "ThemeClassicButtonForegroundBrush", 0xF0, 0xF0, 0xF0);

                AddBrush(dict, "ThemeBottomBarBackgroundBrush", 0x25, 0x25, 0x25);
                AddBrush(dict, "ThemeBottomBarBorderBrush", 0x3A, 0x3A, 0x3A);
                AddBrush(dict, "ThemeTabNavBorderBrush", 0x3D, 0x3D, 0x3D);
                AddBrush(dict, "ThemeTabNavForegroundBrush", 0xDC, 0xDC, 0xDC);
                AddBrush(dict, "ThemeTabNavHoverBackgroundBrush", 0x36, 0x36, 0x36);
                AddBrush(dict, "ThemeTabNavHoverBorderBrush", 0x4D, 0x4D, 0x4D);
                AddBrush(dict, "ThemeTabNavPressedBackgroundBrush", 0x44, 0x44, 0x44);
                AddBrush(dict, "ThemeTabNavPressedBorderBrush", 0x5C, 0x5C, 0x5C);
                AddBrush(dict, "ThemeTabNavDisabledForegroundBrush", 0x55, 0x55, 0x55);

                AddBrush(dict, "ThemeTabInactiveBackgroundBrush", 0x2D, 0x2D, 0x2D);
                AddBrush(dict, "ThemeTabInactiveBorderBrush", 0x4A, 0x4A, 0x4A);
                AddBrush(dict, "ThemeTabInactiveForegroundBrush", 0xBD, 0xBD, 0xBD);
                AddBrush(dict, "ThemeTabHoverBackgroundBrush", 0x38, 0x38, 0x38);
                AddBrush(dict, "ThemeTabHoverForegroundBrush", 0xF5, 0xF5, 0xF5);
                AddBrush(dict, "ThemeTabSelectedBackgroundBrush", 0x3E, 0x3E, 0x3E);
                AddBrush(dict, "ThemeTabSelectedBorderBrush", 0x6E, 0x6E, 0x6E);
                AddBrush(dict, "ThemeTabSelectedForegroundBrush", 0xFF, 0xFF, 0xFF);

                AddBrush(dict, "ThemeSplitterBarBackgroundBrush", 0x3A, 0x3A, 0x3A);
                AddBrush(dict, "ThemeSplitterBarBorderBrush", 0x5A, 0x5A, 0x5A);
                AddBrush(dict, "ThemeSplitterBarHighlightBrush", 0x4D, 0x4D, 0x4D);
                AddBrush(dict, "ThemeSplitterBarHoverBackgroundBrush", 0x4A, 0x4A, 0x4A);
                AddBrush(dict, "ThemeSplitterBarHoverBorderBrush", 0x70, 0x70, 0x70);

                AddBrush(dict, "ThemeScrollThumbBrush", 0x66, 0x66, 0x66);
                AddBrush(dict, "ThemeScrollThumbHoverBrush", 0x88, 0x88, 0x88);
                AddBrush(dict, "ThemeScrollThumbDragBrush", 0xA8, 0xA8, 0xA8);
                AddBrush(dict, "ThemeScrollBarBorderBrush", 0x3A, 0x3A, 0x3A);
            }

            return dict;
        }

        private static void AddBrush(ResourceDictionary dict, string key, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            dict[key] = brush;
        }

        private static void AddBrush(ResourceDictionary dict, string key, byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            dict[key] = brush;
        }
    }
}
