using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUi.ACL;
using Lucide.Avalonia;

// The answers panel: what was asked of this folder's documents, what the answer was, and
// the file it came from. Clicking a citation opens that file in the desktop's Files tab.

public sealed class WorkspaceUi : IWorkspaceUiEntry
{
  public Control Create(IWorkspaceUiContext context) => new AnswersPanel(context);
}

internal sealed class AnswersPanel : UserControl
{
  private static readonly IBrush Fill = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128));
  private static readonly IBrush Edge = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

  private readonly IWorkspaceUiContext _context;
  private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.6 };
  private readonly StackPanel _body = new() { Spacing = 12 };

  public AnswersPanel(IWorkspaceUiContext context)
  {
    _context = context;

    StackPanel title = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    title.Children.Add(new LucideIcon { Kind = LucideIconKind.FileText, Size = 16 });
    title.Children.Add(new TextBlock
    {
      Text = "Answers",
      FontWeight = FontWeight.SemiBold,
      FontSize = 14,
      VerticalAlignment = VerticalAlignment.Center,
    });
    title.Children.Add(new TextBlock
    {
      Text = context.WorkspaceRoot,
      Opacity = 0.5,
      FontSize = 12,
      VerticalAlignment = VerticalAlignment.Center,
    });

    DockPanel header = new() { Margin = new Thickness(16, 12, 16, 6) };
    header.Children.Add(title);
    _status.Margin = new Thickness(16, 2, 16, 10);

    DockPanel root = new();
    DockPanel.SetDock(header, Dock.Top);
    root.Children.Add(header);
    DockPanel.SetDock(_status, Dock.Bottom);
    root.Children.Add(_status);
    root.Children.Add(new ScrollViewer
    {
      Content = _body,
      Padding = new Thickness(16, 4, 16, 8),
    });
    Content = root;

    _ = LoadAsync();
  }

  /// <summary>Reads the questions file and rebuilds the panel.</summary>
  private async Task LoadAsync()
  {
    _body.Children.Clear();
    CancellationToken ct = CancellationToken.None;

    string path = System.IO.Path.Combine(_context.WorkspaceRoot, "questions.md");
    Result<byte[]> read = await _context.Files.ReadBytesAsync(path, ct);
    if (!read.IsSuccess)
    {
      _status.Text = read.Error!.Message;
      return;
    }

    string text = System.Text.Encoding.UTF8.GetString(read.Value!);
    List<Entry> entries = Parse(text);
    foreach (Entry entry in entries)
    {
      _body.Children.Add(Card(entry));
    }

    _status.Text = entries.Count.ToString(CultureInfo.InvariantCulture) + " answers"
        + "  -  read at " + DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
  }

  /// <summary>One question, its answer and the file the answer cites.</summary>
  private Control Card(Entry entry)
  {
    StackPanel panel = new() { Spacing = 6 };
    panel.Children.Add(new TextBlock
    {
      Text = entry.Question,
      FontSize = 13,
      FontWeight = FontWeight.SemiBold,
      TextWrapping = TextWrapping.Wrap,
    });
    panel.Children.Add(new TextBlock
    {
      Text = entry.Answer,
      FontSize = 12,
      Opacity = 0.8,
      TextWrapping = TextWrapping.Wrap,
    });

    if (entry.Source is { Length: > 0 } source)
    {
      Button open = new()
      {
        Content = new StackPanel
        {
          Orientation = Orientation.Horizontal,
          Spacing = 6,
          Children =
          {
            new LucideIcon { Kind = LucideIconKind.FileSearch, Size = 12 },
            new TextBlock
            {
              Text = source,
              FontSize = 12,
              VerticalAlignment = VerticalAlignment.Center,
            },
          },
        },
        Padding = new Thickness(8, 3, 10, 3),
        FontSize = 12,
      };
      open.Click += async (_, _) =>
          await _context.Navigation.OpenFileAsync(
              System.IO.Path.Combine(_context.WorkspaceRoot, source));
      panel.Children.Add(open);
    }

    return new Border
    {
      Padding = new Thickness(14, 12, 14, 12),
      CornerRadius = new CornerRadius(8),
      BorderThickness = new Thickness(1),
      BorderBrush = Edge,
      Background = Fill,
      Child = panel,
    };
  }

  /// <summary>Reads the questions file: a `## ` line opens an entry, a `Source: ` line names
  ///     the file it cites, and the lines between are the answer.</summary>
  private static List<Entry> Parse(string text)
  {
    List<Entry> entries = [];
    string question = string.Empty;
    string source = string.Empty;
    List<string> answer = [];

    void Flush()
    {
      if (question.Length > 0)
      {
        entries.Add(new Entry(question, string.Join(' ', answer).Trim(), source));
      }

      answer = [];
      source = string.Empty;
    }

    foreach (string raw in text.Split('\n'))
    {
      string line = raw.Trim();
      if (line.StartsWith("## ", StringComparison.Ordinal))
      {
        Flush();
        question = line[3..].Trim();
      }
      else if (line.StartsWith("Source: ", StringComparison.Ordinal))
      {
        source = line[8..].Trim();
      }
      else if (line.Length > 0)
      {
        answer.Add(line);
      }
    }

    Flush();
    return entries;
  }

  /// <summary>One question, its answer and the file it cites.</summary>
  private sealed record Entry(string Question, string Answer, string Source);
}
