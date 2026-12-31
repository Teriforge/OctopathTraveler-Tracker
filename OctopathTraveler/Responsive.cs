using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace OctopathTraveler
{
    /// <summary>
    /// Attached properties that adapt the pages to the size of the window:
    /// <list type="bullet">
    /// <item><c>FillColumns</c> on a ListView: its columns always take the whole width. The width written in the XAML is the
    /// ideal one; what is left over goes to the columns with <c>Grow</c>, and what is missing is taken from the ones with
    /// <c>Min</c> (only below all the minimums does the horizontal scroll bar appear). <c>HideBelow</c>: list width under
    /// which a column of little use is left out.</item>
    /// <item><c>StackBelow</c> on a Grid of columns: below that width the columns become rows (<c>StackRows</c> = their heights);
    /// with <c>StackOnlyTall</c>, not in a window that is also short, where there is no room for one above the other.</item>
    /// <item><c>MaxShare</c>: the element takes at most that part of its parent's height.</item>
    /// <item><c>HideBelowHeight</c>: the element disappears when its parent is shorter than that.</item>
    /// </list>
    /// </summary>
    static class Responsive
    {
        // ---- columns of a ListView ----

        public static readonly DependencyProperty FillColumnsProperty = DependencyProperty.RegisterAttached(
            "FillColumns", typeof(bool), typeof(Responsive), new PropertyMetadata(false, OnFillColumns));
        public static bool GetFillColumns(DependencyObject d) => (bool)d.GetValue(FillColumnsProperty);
        public static void SetFillColumns(DependencyObject d, bool value) => d.SetValue(FillColumnsProperty, value);

        public static readonly DependencyProperty GrowProperty = DependencyProperty.RegisterAttached(
            "Grow", typeof(double), typeof(Responsive), new PropertyMetadata(0d));
        public static double GetGrow(DependencyObject d) => (double)d.GetValue(GrowProperty);
        public static void SetGrow(DependencyObject d, double value) => d.SetValue(GrowProperty, value);

        public static readonly DependencyProperty MinProperty = DependencyProperty.RegisterAttached(
            "Min", typeof(double), typeof(Responsive), new PropertyMetadata(double.NaN));
        public static double GetMin(DependencyObject d) => (double)d.GetValue(MinProperty);
        public static void SetMin(DependencyObject d, double value) => d.SetValue(MinProperty, value);

        public static readonly DependencyProperty HideBelowProperty = DependencyProperty.RegisterAttached(
            "HideBelow", typeof(double), typeof(Responsive), new PropertyMetadata(0d));
        public static double GetHideBelow(DependencyObject d) => (double)d.GetValue(HideBelowProperty);
        public static void SetHideBelow(DependencyObject d, double value) => d.SetValue(HideBelowProperty, value);

        private sealed class Column
        {
            public GridViewColumn View = null!;
            public double Ideal, Min, Grow, HideBelow;
        }

        private sealed class Filler
        {
            private readonly ListView _list;
            private List<Column>? _columns;
            private double _applied = -1;
            private bool _applying;

            public Filler(ListView list)
            {
                _list = list;
                VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel); // a wrapped row can be taller than a small window
                list.Loaded += (_, _) => Update();
                list.SizeChanged += (_, e) => { if (e.WidthChanged) Update(); };
                list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => { if (e.ViewportWidthChange != 0) Update(); }));
            }

            private void Update()
            {
                if (_list.View is not GridView view) return;
                if (_columns == null)
                {
                    _columns = view.Columns.Select(Prepare).ToList();
                    foreach (var column in _columns)
                        ((INotifyPropertyChanged)column.View).PropertyChanged += (_, e) =>
                        {
                            // the user dragged the edge of a column: that is its width from now on
                            if (_applying || e.PropertyName != nameof(GridViewColumn.Width)) return;
                            column.Ideal = column.Min = double.IsNaN(column.View.Width) ? column.View.ActualWidth : column.View.Width;
                            column.Grow = column.HideBelow = 0;
                            _applied = -1;
                        };
                }

                double width = (Find<ScrollViewer>(_list)?.ViewportWidth ?? 0) - 10; // the borders and margins of a row
                if (width <= 0 || Math.Abs(width - _applied) < 1) return;
                _applied = width;

                var shown = _columns.Where(c => width >= c.HideBelow).ToList();
                double spare = width - shown.Sum(c => c.Ideal);
                double grow = shown.Sum(c => c.Grow), slack = shown.Sum(c => c.Ideal - c.Min);
                _applying = true;
                for (int i = 0; i < _columns.Count; i++)
                {
                    var c = _columns[i];
                    // left out = removed: with a width of 0 its text would still wrap, one letter per line, and stretch the row
                    if (!shown.Contains(c)) { view.Columns.Remove(c.View); continue; }
                    if (!view.Columns.Contains(c.View)) view.Columns.Insert(Math.Min(i, view.Columns.Count), c.View);
                    double w = c.Ideal;
                    if (spare > 0 && grow > 0) w += spare * c.Grow / grow;
                    else if (spare < 0 && slack > 0) w -= Math.Min(1, -spare / slack) * (c.Ideal - c.Min);
                    c.View.Width = Math.Floor(w);
                }
                _applying = false;
            }

            private static Column Prepare(GridViewColumn view)
            {
                double ideal = double.IsNaN(view.Width) ? view.ActualWidth : view.Width, min = GetMin(view);
                // plain text columns: wrap instead of cutting the text
                if (view.DisplayMemberBinding is Binding binding)
                {
                    var text = new FrameworkElementFactory(typeof(TextBlock));
                    text.SetBinding(TextBlock.TextProperty, binding);
                    text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
                    view.DisplayMemberBinding = null;
                    view.CellTemplate = new DataTemplate { VisualTree = text };
                }
                // a header that no longer fits ends in "…" and keeps its whole text in the tooltip
                if (view.Header is string { Length: > 1 } header)
                    view.Header = new TextBlock { Text = header, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = header };
                return new Column { View = view, Ideal = ideal, Min = double.IsNaN(min) ? ideal : Math.Min(min, ideal), Grow = GetGrow(view), HideBelow = GetHideBelow(view) };
            }
        }

        private static void OnFillColumns(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ListView list && (bool)e.NewValue) _ = new Filler(list); // kept alive by the handlers
        }

        private static T? Find<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found || (found = Find<T>(child)!) != null) return found;
            }
            return null;
        }

        // ---- columns that become rows ----

        public static readonly DependencyProperty StackRowsProperty = DependencyProperty.RegisterAttached(
            "StackRows", typeof(string), typeof(Responsive), new PropertyMetadata(null));
        public static string? GetStackRows(DependencyObject d) => (string?)d.GetValue(StackRowsProperty);
        public static void SetStackRows(DependencyObject d, string? value) => d.SetValue(StackRowsProperty, value);

        public static readonly DependencyProperty StackOnlyTallProperty = DependencyProperty.RegisterAttached(
            "StackOnlyTall", typeof(bool), typeof(Responsive), new PropertyMetadata(false));
        public static bool GetStackOnlyTall(DependencyObject d) => (bool)d.GetValue(StackOnlyTallProperty);
        public static void SetStackOnlyTall(DependencyObject d, bool value) => d.SetValue(StackOnlyTallProperty, value);

        public static readonly DependencyProperty StackBelowProperty = DependencyProperty.RegisterAttached(
            "StackBelow", typeof(double), typeof(Responsive), new PropertyMetadata(0d, OnStackBelow));
        public static double GetStackBelow(DependencyObject d) => (double)d.GetValue(StackBelowProperty);
        public static void SetStackBelow(DependencyObject d, double value) => d.SetValue(StackBelowProperty, value);

        private static void OnStackBelow(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Grid grid || e.OldValue is double old && old > 0) return;
            List<ColumnDefinition>? columns = null;
            List<RowDefinition>? rows = null;
            grid.SizeChanged += (_, _) =>
            {
                bool stack = grid.ActualWidth < GetStackBelow(grid) && (!GetStackOnlyTall(grid) || grid.ActualHeight > grid.ActualWidth * 0.75), stacked = columns != null;
                if (stack == stacked) return;
                if (stack)
                {
                    var converter = new GridLengthConverter();
                    rows ??= (GetStackRows(grid) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(h => new RowDefinition { Height = (GridLength)converter.ConvertFromInvariantString(h.Trim())! }).ToList();
                    columns = grid.ColumnDefinitions.ToList(); // kept: a width chosen with the splitter comes back
                    grid.ColumnDefinitions.Clear();
                    foreach (var row in rows) grid.RowDefinitions.Add(row);
                    foreach (UIElement child in grid.Children) { Grid.SetRow(child, Grid.GetColumn(child)); Grid.SetColumn(child, 0); }
                }
                else
                {
                    grid.RowDefinitions.Clear();
                    foreach (var column in columns!) grid.ColumnDefinitions.Add(column);
                    foreach (UIElement child in grid.Children) { Grid.SetColumn(child, Grid.GetRow(child)); Grid.SetRow(child, 0); }
                    columns = null;
                }
            };
        }

        // ---- headers and tips in a short window ----

        public static readonly DependencyProperty MaxShareProperty = DependencyProperty.RegisterAttached(
            "MaxShare", typeof(double), typeof(Responsive), new PropertyMetadata(0d, OnParentHeight));
        public static double GetMaxShare(DependencyObject d) => (double)d.GetValue(MaxShareProperty);
        public static void SetMaxShare(DependencyObject d, double value) => d.SetValue(MaxShareProperty, value);

        public static readonly DependencyProperty HideBelowHeightProperty = DependencyProperty.RegisterAttached(
            "HideBelowHeight", typeof(double), typeof(Responsive), new PropertyMetadata(0d, OnParentHeight));
        public static double GetHideBelowHeight(DependencyObject d) => (double)d.GetValue(HideBelowHeightProperty);
        public static void SetHideBelowHeight(DependencyObject d, double value) => d.SetValue(HideBelowHeightProperty, value);

        private static void OnParentHeight(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element) return;
            FrameworkElement? parent = null;
            void Apply()
            {
                if (parent == null || parent.ActualHeight <= 0) return;
                if (GetMaxShare(element) is > 0 and var share) element.MaxHeight = Math.Max(40, parent.ActualHeight * share);
                if (GetHideBelowHeight(element) is > 0 and var limit)
                    element.Visibility = parent.ActualHeight < limit ? Visibility.Collapsed : Visibility.Visible;
            }
            element.Loaded += (_, _) =>
            {
                if (parent == null && element.Parent is FrameworkElement found)
                {
                    parent = found;
                    parent.SizeChanged += (_, _) => Apply();
                }
                Apply();
            };
        }

        /// <summary>The window opens as tall as its content (up to its MaxHeight); from then on the user can give it any size.</summary>
        public static void FreeSizeOnceShown(Window window) => window.ContentRendered += (_, _) =>
        {
            double height = window.ActualHeight;
            window.SizeToContent = SizeToContent.Manual;
            window.Height = height;
            window.MaxHeight = double.PositiveInfinity;
        };

        /// <summary>A window never opens bigger than the screen it is on.</summary>
        public static void FitToScreen(Window window)
        {
            var area = SystemParameters.WorkArea;
            if (window.Width > area.Width) window.Width = Math.Max(window.MinWidth, area.Width);
            if (window.Height > area.Height) window.Height = Math.Max(window.MinHeight, area.Height);
        }
    }
}