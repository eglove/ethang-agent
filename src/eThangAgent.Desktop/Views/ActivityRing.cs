using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace eThangAgent.Desktop.Views;

/// <summary>One arc of the ring: where it starts, how far it runs, and which kind of work it
///     stands for.</summary>
/// <param name="StartDegrees">Where the arc begins, clockwise from twelve o'clock.</param>
/// <param name="SweepDegrees">How far it runs.</param>
/// <param name="IsAgent">True for the agents' arc, false for the workflows'.</param>
internal readonly record struct ActivityArc(double StartDegrees, double SweepDegrees, bool IsAgent);

/// <summary>The rail's progress ring: a dim ring at rest, and one colored arc per kind of work
///     running in this workspace.
///     <para>THE ARCS ARE THE READING. A single hue would say only that something runs; one arc
///     per kind says what, and the ring stays one indicator however many kinds are active.
///     </para>
///     <para>THE ROTATION IS THE WINDOW'S STYLE, not drawn here: the control renders the same
///     arcs whatever the angle, and the running class turns the whole ring.</para></summary>
internal sealed class ActivityRing : Control
{
  /// <summary>Whether any agent is working: draws the agents' arc.</summary>
  public static readonly StyledProperty<bool> AgentsActiveProperty =
      AvaloniaProperty.Register<ActivityRing, bool>(nameof(AgentsActive));

  /// <summary>Whether any workflow run is being driven: draws the workflows' arc.</summary>
  public static readonly StyledProperty<bool> WorkflowsActiveProperty =
      AvaloniaProperty.Register<ActivityRing, bool>(nameof(WorkflowsActive));

  /// <summary>How far the arcs are turned, in degrees clockwise from twelve o'clock: the
  ///     window's animation moves this, and the ring draws the arcs where it says.</summary>
  public static readonly StyledProperty<double> AngleProperty =
      AvaloniaProperty.Register<ActivityRing, double>(nameof(Angle));

  private static readonly IBrush RestBrush = new SolidColorBrush(Color.Parse("#3A3A4E"));
  private static readonly IBrush AgentBrush = new SolidColorBrush(Color.Parse("#6F8FC9"));
  private static readonly IBrush WorkflowBrush = new SolidColorBrush(Color.Parse("#FF8A65"));

  /// <summary>Whether any agent is working.</summary>
  public bool AgentsActive
  {
    get => GetValue(AgentsActiveProperty);
    set => SetValue(AgentsActiveProperty, value);
  }

  /// <summary>Whether any workflow run is being driven.</summary>
  public bool WorkflowsActive
  {
    get => GetValue(WorkflowsActiveProperty);
    set => SetValue(WorkflowsActiveProperty, value);
  }

  /// <summary>How far the arcs are turned, in degrees clockwise from twelve o'clock.</summary>
  public double Angle
  {
    get => GetValue(AngleProperty);
    set => SetValue(AngleProperty, value);
  }

  /// <summary>The arcs a state draws, clockwise from twelve o'clock: none at rest, one per kind
  ///     of work running.</summary>
  /// <param name="agents">Whether any agent is working.</param>
  /// <param name="workflows">Whether any workflow run is being driven.</param>
  internal static IReadOnlyList<ActivityArc> Arcs(bool agents, bool workflows) =>
      (agents, workflows) switch
      {
        (false, false) => [],
        (true, false) => [new ActivityArc(0, 270, true)],
        (false, true) => [new ActivityArc(0, 270, false)],
        (true, true) => [new ActivityArc(0, 150, true), new ActivityArc(180, 150, false)],
      };

  /// <inheritdoc />
  protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
  {
    base.OnPropertyChanged(change);
    if (change.Property == AgentsActiveProperty || change.Property == WorkflowsActiveProperty
        || change.Property == AngleProperty)
    {
      InvalidateVisual();
    }
  }

  /// <inheritdoc />
  public override void Render(DrawingContext context)
  {
    ArgumentNullException.ThrowIfNull(context);
    base.Render(context);
    double size = Math.Min(Bounds.Width, Bounds.Height);
    if (size <= 0)
    {
      return;
    }

    double thickness = Math.Max(2, size * 0.14);
    double radius = (size - thickness) / 2;
    Point center = new(Bounds.Width / 2, Bounds.Height / 2);
    IReadOnlyList<ActivityArc> arcs = Arcs(AgentsActive, WorkflowsActive);
    if (arcs.Count == 0)
    {
      context.DrawEllipse(null, new Pen(RestBrush, thickness), center, radius, radius);
      return;
    }

    foreach (ActivityArc arc in arcs)
    {
      Pen pen = new(arc.IsAgent ? AgentBrush : WorkflowBrush, thickness, lineCap: PenLineCap.Round);
      context.DrawGeometry(null, pen, ArcGeometry(center, radius, arc with
      {
        StartDegrees = arc.StartDegrees + Angle,
      }));
    }
  }

  /// <summary>The stroke path of one arc.</summary>
  /// <param name="center">The ring's center.</param>
  /// <param name="radius">The ring's radius.</param>
  /// <param name="arc">The arc to draw.</param>
  private static StreamGeometry ArcGeometry(Point center, double radius, ActivityArc arc)
  {
    StreamGeometry geometry = new();
    using (StreamGeometryContext path = geometry.Open())
    {
      path.BeginFigure(PointOn(center, radius, arc.StartDegrees), isFilled: false);
      path.ArcTo(PointOn(center, radius, arc.StartDegrees + arc.SweepDegrees),
          new Size(radius, radius), 0, arc.SweepDegrees > 180, SweepDirection.Clockwise);
    }

    return geometry;
  }

  /// <summary>The point on the ring at an angle, measured clockwise from twelve o'clock.</summary>
  /// <param name="center">The ring's center.</param>
  /// <param name="radius">The ring's radius.</param>
  /// <param name="degrees">The angle.</param>
  private static Point PointOn(Point center, double radius, double degrees)
  {
    double radians = degrees * Math.PI / 180;
    return new Point(center.X + (radius * Math.Sin(radians)), center.Y - (radius * Math.Cos(radians)));
  }
}
