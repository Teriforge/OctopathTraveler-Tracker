using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace OctopathTraveler
{
    /// <summary>
    /// Tab header panel like the default TabPanel (rows stretched to the full width) but the rows never move:
    /// the default panel brings the selected tab's row to the bottom, so the tabs jump on every click.
    /// The layout also ignores the margin the theme gives the selected tab, so nothing shifts by a few pixels.
    /// </summary>
    class StableTabPanel : Panel
    {
        // size of a tab without its margin (the selected tab gets a negative one to look bigger)
        private static Size Natural(UIElement child)
        {
            var size = child.DesiredSize;
            if (child is FrameworkElement fe)
            {
                var m = fe.Margin;
                size = new Size(Math.Max(0, size.Width - m.Left - m.Right), Math.Max(0, size.Height - m.Top - m.Bottom));
            }
            return size;
        }

        // as many rows as needed, with the tabs spread evenly over them (like the default panel)
        private List<List<UIElement>> Rows(double width)
        {
            var rows = Wrap(width);
            if (rows.Count <= 1 || double.IsInfinity(width)) return rows;
            // the narrowest width that still needs no more rows
            double lo = 0, hi = width;
            foreach (UIElement child in InternalChildren) lo = Math.Max(lo, Natural(child).Width);
            for (int i = 0; i < 30 && hi - lo > 0.5; i++)
            {
                double mid = (lo + hi) / 2;
                if (Wrap(mid).Count <= rows.Count) hi = mid; else lo = mid;
            }
            return Wrap(hi);
        }

        private List<List<UIElement>> Wrap(double width)
        {
            var rows = new List<List<UIElement>>();
            var row = new List<UIElement>();
            double x = 0;
            foreach (UIElement child in InternalChildren)
            {
                if (child.Visibility == Visibility.Collapsed) continue;
                double w = Natural(child).Width;
                if (row.Count > 0 && x + w > width)
                {
                    rows.Add(row);
                    row = new List<UIElement>();
                    x = 0;
                }
                row.Add(child);
                x += w;
            }
            if (row.Count > 0) rows.Add(row);
            return rows;
        }

        private static double RowHeight(List<UIElement> row)
        {
            double h = 0;
            foreach (var child in row) h = Math.Max(h, Natural(child).Height);
            return h;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (UIElement child in InternalChildren)
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

            var rows = Rows(availableSize.Width);
            double height = 0, width = 0;
            foreach (var row in rows)
            {
                height += RowHeight(row);
                double w = 0;
                foreach (var child in row) w += Natural(child).Width;
                width = Math.Max(width, w);
            }
            if (rows.Count > 1 && !double.IsInfinity(availableSize.Width)) width = availableSize.Width;
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var rows = Rows(finalSize.Width);
            double y = 0;
            foreach (var row in rows)
            {
                double h = RowHeight(row), used = 0;
                foreach (var child in row) used += Natural(child).Width;
                // several rows: stretch each one to the full width, like the default panel
                double extra = rows.Count > 1 ? Math.Max(0, finalSize.Width - used) / row.Count : 0;
                double x = 0;
                foreach (var child in row)
                {
                    double w = Natural(child).Width + extra;
                    child.Arrange(new Rect(x, y, w, h));
                    x += w;
                }
                y += h;
            }
            return finalSize;
        }
    }
}
