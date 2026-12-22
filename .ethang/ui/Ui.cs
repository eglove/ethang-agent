using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Lucide.Avalonia;

/// <summary>The pieces every page draws with: the card frame, the page frame, the two button
///     shapes and the text line.</summary>
internal static class Ui
{
  internal static readonly IBrush Fill = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128));
  internal static readonly IBrush Edge = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

  internal static TextBlock Line(string text, double opacity = 1, double size = 12) =>
      new() { Text = text, Opacity = opacity, FontSize = size, TextWrapping = TextWrapping.Wrap };

  /// <summary>A row that names something and opens it when clicked.</summary>
  internal static Button RowButton(string text, Func<Task> onClick)
  {
    Button button = new()
    {
      Content = Line(text, 0.85),
      Padding = new Thickness(0),
      Background = Brushes.Transparent,
      BorderThickness = new Thickness(0),
      HorizontalAlignment = HorizontalAlignment.Stretch,
      HorizontalContentAlignment = HorizontalAlignment.Left,
    };
    button.Click += async (_, _) => await onClick();
    return button;
  }

  /// <summary>A small button with an icon and a label.</summary>
  internal static Button ActionButton(string text, LucideIconKind icon, Func<Task> onClick)
  {
    Button button = new()
    {
      Padding = new Thickness(8, 2, 8, 2),
      FontSize = 11,
      Content = new StackPanel
      {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Children =
        {
          new LucideIcon { Kind = icon, Size = 12 },
          new TextBlock { Text = text },
        },
      },
    };
    button.Click += async (_, _) => await onClick();
    return button;
  }

  /// <summary>One card in the workspace grid.</summary>
  internal static Border Card(LucideIconKind icon, string title, params Control[] body)
  {
    StackPanel heading = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    heading.Children.Add(new LucideIcon { Kind = icon, Size = 15 });
    heading.Children.Add(new TextBlock
    {
      Text = title,
      FontWeight = FontWeight.SemiBold,
      FontSize = 13,
      VerticalAlignment = VerticalAlignment.Center,
    });

    StackPanel panel = new() { Spacing = 6 };
    panel.Children.Add(heading);
    foreach (Control line in body)
    {
      panel.Children.Add(line);
    }

    return new Border
    {
      Width = 360,
      Margin = new Thickness(0, 0, 14, 14),
      Padding = new Thickness(14),
      CornerRadius = new CornerRadius(8),
      BorderThickness = new Thickness(1),
      BorderBrush = Edge,
      Background = Fill,
      Child = panel,
    };
  }

  /// <summary>The frame a page's content sits in.</summary>
  internal static Border Pane(Control content) => new()
  {
    Margin = new Thickness(16, 8, 16, 8),
    Padding = new Thickness(14),
    CornerRadius = new CornerRadius(8),
    BorderThickness = new Thickness(1),
    BorderBrush = Edge,
    Background = Fill,
    Child = new ScrollViewer { Content = content },
  };

  /// <summary>The first eight characters of a commit sha.</summary>
  internal static string Short(string sha) => sha.Length > 8 ? sha.Substring(0, 8) : sha;
}
