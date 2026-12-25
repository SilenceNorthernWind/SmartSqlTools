using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SmartSqlTools.Tools3000.Search
{
    /// <summary>
    /// 支持把搜索词高亮出来的 TextBlock（大小写不敏感，只做直接包含匹配）。
    /// </summary>
    public sealed class HighlightTextBlock : TextBlock
    {
        public static readonly DependencyProperty DisplayTextProperty = DependencyProperty.Register(
            "DisplayText", typeof(string), typeof(HighlightTextBlock),
            new FrameworkPropertyMetadata(string.Empty, OnContentChanged));

        public static readonly DependencyProperty QueryProperty = DependencyProperty.Register(
            "Query", typeof(string), typeof(HighlightTextBlock),
            new FrameworkPropertyMetadata(string.Empty, OnContentChanged));

        public static readonly DependencyProperty HighlightBrushProperty = DependencyProperty.Register(
            "HighlightBrush", typeof(Brush), typeof(HighlightTextBlock),
            new FrameworkPropertyMetadata(Brushes.DodgerBlue, OnContentChanged));

        public static readonly DependencyProperty HighlightBackgroundProperty = DependencyProperty.Register(
            "HighlightBackground", typeof(Brush), typeof(HighlightTextBlock),
            new FrameworkPropertyMetadata(Brushes.Transparent, OnContentChanged));

        public string DisplayText
        {
            get { return (string)GetValue(DisplayTextProperty); }
            set { SetValue(DisplayTextProperty, value); }
        }

        public string Query
        {
            get { return (string)GetValue(QueryProperty); }
            set { SetValue(QueryProperty, value); }
        }

        public Brush HighlightBrush
        {
            get { return (Brush)GetValue(HighlightBrushProperty); }
            set { SetValue(HighlightBrushProperty, value); }
        }

        public Brush HighlightBackground
        {
            get { return (Brush)GetValue(HighlightBackgroundProperty); }
            set { SetValue(HighlightBackgroundProperty, value); }
        }

        private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((HighlightTextBlock)d).Rebuild();
        }

        private void Rebuild()
        {
            Inlines.Clear();
            var text = DisplayText ?? string.Empty;
            var query = (Query ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                return;
            }
            if (query.Length == 0)
            {
                Inlines.Add(new Run(text));
                return;
            }

            var index = 0;
            while (index < text.Length)
            {
                var hit = text.IndexOf(query, index, StringComparison.CurrentCultureIgnoreCase);
                if (hit < 0)
                {
                    Inlines.Add(new Run(text.Substring(index)));
                    break;
                }
                if (hit > index)
                {
                    Inlines.Add(new Run(text.Substring(index, hit - index)));
                }
                Inlines.Add(new Run(text.Substring(hit, query.Length))
                {
                    Foreground = HighlightBrush,
                    Background = HighlightBackground,
                    FontWeight = FontWeights.SemiBold
                });
                index = hit + query.Length;
            }
        }
    }
}
