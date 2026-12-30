using System;
using System.Collections.Generic;

namespace EddxViewer.UI
{
    /// <summary>
    /// Pure horizontal scroll offset calculations for the bottom sheet-tab strip.
    /// </summary>
    internal static class SheetTabScrollHelper
    {
        public readonly struct TabSpan
        {
            public double Left { get; }
            public double Right { get; }

            public TabSpan(double left, double right)
            {
                Left = left;
                Right = right;
            }
        }

        public static double ComputeStepOffset(
            IReadOnlyList<TabSpan> tabs,
            double currentOffset,
            double viewportWidth,
            double scrollableWidth,
            int direction)
        {
            if (scrollableWidth <= 0.5 || viewportWidth <= 0.0)
                return 0.0;

            double cur = Clamp(currentOffset, 0.0, scrollableWidth);
            double fallbackStep = Math.Max(80.0, viewportWidth * 0.5);

            if (direction < 0)
            {
                int targetIdx = -1;
                if (tabs != null)
                {
                    for (int i = tabs.Count - 1; i >= 0; i--)
                    {
                        if (tabs[i].Left < cur - 1.0)
                        {
                            targetIdx = i;
                            break;
                        }
                    }
                }

                if (targetIdx < 0)
                    return Clamp(cur - fallbackStep, 0.0, scrollableWidth);

                TabSpan tab = tabs[targetIdx];
                double target = (tab.Right - tab.Left > viewportWidth)
                    ? Math.Max(cur - fallbackStep, tab.Left)
                    : tab.Left;
                if (cur - target < 16.0)
                {
                    if (targetIdx > 0)
                    {
                        TabSpan prevTab = tabs[targetIdx - 1];
                        target = (prevTab.Right - prevTab.Left > viewportWidth)
                            ? Math.Max(cur - fallbackStep, prevTab.Left)
                            : prevTab.Left;
                    }
                    else
                    {
                        target = cur - fallbackStep;
                    }
                }

                return Clamp(target, 0.0, scrollableWidth);
            }

            if (direction > 0)
            {
                double visibleRight = cur + viewportWidth;
                int targetIdx = -1;
                if (tabs != null)
                {
                    for (int i = 0; i < tabs.Count; i++)
                    {
                        if (tabs[i].Right > visibleRight + 1.0)
                        {
                            targetIdx = i;
                            break;
                        }
                    }
                }

                if (targetIdx < 0)
                    return Clamp(cur + fallbackStep, 0.0, scrollableWidth);

                TabSpan tab = tabs[targetIdx];
                double target = (tab.Right - tab.Left > viewportWidth)
                    ? Math.Max(cur + fallbackStep, tab.Left)
                    : (tab.Right - viewportWidth);

                if (target - cur < 16.0)
                {
                    if (targetIdx + 1 < tabs.Count)
                    {
                        TabSpan nextTab = tabs[targetIdx + 1];
                        target = (nextTab.Right - nextTab.Left > viewportWidth)
                            ? Math.Max(cur + fallbackStep, nextTab.Left)
                            : (nextTab.Right - viewportWidth);
                    }
                    else
                    {
                        target = cur + fallbackStep;
                    }
                }

                return Clamp(target, 0.0, scrollableWidth);
            }

            return cur;
        }

        public static double ComputeEnsureVisibleOffset(
            double tabLeft,
            double tabRight,
            double currentOffset,
            double viewportWidth,
            double scrollableWidth,
            double padding = 4.0)
        {
            if (scrollableWidth <= 0.5 || viewportWidth <= 0.0)
                return 0.0;

            double cur = Clamp(currentOffset, 0.0, scrollableWidth);

            if (tabLeft < cur + padding)
                return Clamp(tabLeft - padding, 0.0, scrollableWidth);

            if (tabRight > cur + viewportWidth - padding)
            {
                double target = (tabRight - tabLeft + padding * 2.0 > viewportWidth)
                    ? (tabLeft - padding)
                    : (tabRight - viewportWidth + padding);
                return Clamp(target, 0.0, scrollableWidth);
            }

            return cur;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min)
                return min;
            if (value > max)
                return max;
            return value;
        }
    }
}
