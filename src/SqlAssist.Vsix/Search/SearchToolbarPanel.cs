using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SqlAssist.Search
{
    /// <summary>Lays out the Search toolbar: one row while everything fits, else the search box on the first row and the
    /// filters sharing a second one. The search box always gets its space before the filters do.</summary>
    internal sealed class SearchToolbarPanel : Panel
    {
        private const double Gap = 6;
        private const double MinSearchWidth = 160;

        private readonly DropDownButton _options;
        private readonly UIElement _search;
        private readonly DropDownButton[] _filters;
        private readonly UIElement _refresh;

        public SearchToolbarPanel(DropDownButton options, UIElement search, DropDownButton[] filters, UIElement refresh)
        {
            _options = options;
            _search = search;
            _filters = filters;
            _refresh = refresh;
            // Also the Tab key order.
            Children.Add(options);
            Children.Add(search);
            foreach (var filter in filters) Children.Add(filter);
            Children.Add(refresh);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _refresh.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            double width = double.IsInfinity(availableSize.Width) ? OneRowWidth : availableSize.Width;
            double height = 0;
            Place(width, (element, x, w, row) =>
            {
                if (element != _refresh) element.Measure(new Size(w, availableSize.Height));
                height = Math.Max(height, element.DesiredSize.Height);
            });
            return new Size(width, width >= OneRowWidth ? height : 2 * height + Gap);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double height = finalSize.Width >= OneRowWidth ? finalSize.Height : Math.Max(0, (finalSize.Height - Gap) / 2);
            Place(finalSize.Width, (element, x, w, row) => element.Arrange(new Rect(x, row * (height + Gap), w, height)));
            return finalSize;
        }

        /// <summary>The narrowest width that holds everything in one row. Needs the Refresh button measured.</summary>
        private double OneRowWidth => _options.PreferredWidth + Gap + MinSearchWidth
            + _filters.Sum(f => Gap + f.PreferredWidth) + Gap + _refresh.DesiredSize.Width;

        /// <summary>Calls <paramref name="place"/> with each element's left edge, width and row.</summary>
        private void Place(double width, Action<UIElement, double, double, int> place)
        {
            bool oneRow = width >= OneRowWidth;
            double left = _options.PreferredWidth + Gap;
            double right = Math.Max(left, width - _refresh.DesiredSize.Width);
            place(_options, 0, _options.PreferredWidth, 0);
            place(_refresh, right, _refresh.DesiredSize.Width, 0);

            if (oneRow)
            {
                for (int i = _filters.Length - 1; i >= 0; i--)
                {
                    right -= Gap + _filters[i].PreferredWidth;
                    place(_filters[i], right, _filters[i].PreferredWidth, 0);
                }
            }
            else
            {
                double each = Math.Max(0, (width - Gap * (_filters.Length - 1)) / _filters.Length);
                for (int i = 0; i < _filters.Length; i++) place(_filters[i], i * (each + Gap), each, 1);
            }
            place(_search, left, Math.Max(0, right - Gap - left), 0);
        }
    }
}
