using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace AdminCore.Desktop;

internal static class Atelier
{
    public static T Id<T>(T control, string id) where T : Control
    {
        AutomationProperties.SetAutomationId(control, id);
        return control;
    }

    public static TextBlock Text(string value, double size = 14, string? style = null,
        FontWeight? weight = null)
    {
        var text = new TextBlock
        {
            Text = value,
            FontSize = size,
            FontWeight = weight ?? FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (style is not null)
            text.Classes.Add(style);
        return text;
    }

    public static TextBlock Section(string title) => Text(title, 18, weight: FontWeight.SemiBold);
    public static TextBlock Caption(string title)
    {
        var caption = new TextBlock { Text = title.ToUpperInvariant() };
        caption.Classes.Add("caption");
        return caption;
    }

    public static StackPanel Stack(double space, params Control[] children)
    {
        var panel = new StackPanel { Spacing = space };
        foreach (var child in children)
            panel.Children.Add(child);
        return panel;
    }

    public static StackPanel Row(double space, params Control[] children)
    {
        var panel = Stack(space, children);
        panel.Orientation = Orientation.Horizontal;
        panel.VerticalAlignment = VerticalAlignment.Center;
        return panel;
    }

    public static WrapPanel Actions(params Control[] children)
    {
        var panel = new WrapPanel();
        foreach (var child in children)
        {
            child.Margin = new Thickness(0, 0, 6, 4);
            panel.Children.Add(child);
        }
        return panel;
    }

    public static Control PairedActions(Button first, Button second)
    {
        foreach (var button in new[] { first, second })
            button.Classes.Add("paired-action");
        return new AdaptivePair(first, second, breakpoint: 320, gap: 8)
        {
            MaxWidth = 400, HorizontalAlignment = HorizontalAlignment.Left
        };
    }

    public static Control WithHelp(Control label, string title, string description, string id, string? identifier = null)
    {
        var trigger = Button("Довідка · " + title, id, style: "help");
        trigger.Content = new Glyph("info", 16);
        AutomationProperties.SetHelpText(trigger, description);
        Control Body(string suffix)
        {
            var copy = Stack(4, Text(title, 13, weight: FontWeight.SemiBold), Id(Text(description, 13), id + suffix));
            copy.MaxWidth = 286;
            if (identifier is not null) copy.Children.Add(Text(identifier, 11, "muted"));
            return copy;
        }
        var hover = Body("-hover");
        ToolTip.SetTip(trigger, hover);
        ToolTip.SetPlacement(trigger, PlacementMode.BottomEdgeAlignedLeft);
        var flyout = new Flyout { Content = Body("-explanation"), Placement = PlacementMode.BottomEdgeAlignedLeft };
        flyout.FlyoutPresenterClasses.Add("context-help");
        flyout.Opening += (_, _) =>
        {
            ToolTip.SetIsOpen(trigger, false);
            ToolTip.SetTip(trigger, null);
        };
        flyout.Closed += (_, _) => ToolTip.SetTip(trigger, hover);
        trigger.Flyout = flyout;
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 5, HorizontalAlignment = HorizontalAlignment.Left };
        Cell(row, label, 0);
        Cell(row, trigger, 1);
        return row;
    }

    public static Border Card(Control content, double padding = 18)
    {
        var card = new Border { Child = content, Padding = new Thickness(padding) };
        card.Classes.Add("card");
        return card;
    }

    public static Border Rule()
    {
        var line = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Height = 1 };
        line.Classes.Add("rule");
        return line;
    }

    public static Border Badge(string text, bool good = false)
    {
        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = Text(text, 12, good ? "good" : "muted", FontWeight.Medium)
        };
        badge.Classes.Add("badge");
        if (good)
            badge.Classes.Add("good");
        return badge;
    }

    public static StackPanel Field(string label, Control input)
    {
        var title = Text(label, 12, weight: FontWeight.SemiBold);
        AutomationProperties.SetLabeledBy(input, title);
        return Stack(5, title, input);
    }

    public static TextBox Input(string id, string? value = null, int max = 256)
        => Id(new TextBox { Text = value, MaxLength = max }, id);

    public static TextBlock Feedback(string id)
    {
        var text = Id(Text("", 13, "muted"), id);
        text.IsVisible = false;
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        return text;
    }

    public static void Report(TextBlock feedback, string message, bool error = false)
    {
        feedback.Classes.Set("good", false);
        feedback.Classes.Set("danger", error);
        feedback.Classes.Set("muted", !error);
        feedback.Text = message;
        feedback.IsVisible = message.Length > 0;
    }

    public static void Success(TextBlock feedback, string message)
    {
        Report(feedback, message);
        feedback.Classes.Set("muted", false);
        feedback.Classes.Set("good", true);
    }

    public static Border StatusBadge(string caption, string state)
    {
        var badge = Badge(caption, state == "good");
        badge.Classes.Set(state, true);
        if (badge.Child is TextBlock text) { text.Classes.Set("muted", false); text.Classes.Set(state, true); }
        return badge;
    }

    public static Button Button(string title, string id, string glyph = "", string? style = null, bool iconOnly = false)
    {
        var button = Id(new Button(), id);
        if (style is not null)
            button.Classes.Add(style);
        if (glyph.Length == 0)
            button.Content = title;
        else if (iconOnly)
        {
            button.Content = new Glyph(glyph, 18);
            button.Padding = new Thickness(8);
            ToolTip.SetTip(button, title);
        }
        else
            button.Content = Row(8, new Glyph(glyph, 17), Text(title, 13, weight: FontWeight.Medium));
        AutomationProperties.SetName(button, title);
        return button;
    }

    public static Control IconBox(string name, int size = 34)
    {
        var box = new Border { Width = size, Height = size, Child = new Glyph(name, 18) };
        box.Classes.Add("iconbox");
        return box;
    }

    public static Control Mark(int size = 32)
    {
        var symbol = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M2,18 L9,2 L13,2 L6,18 Z M11,13 L14,6 L20,18 L16,18 L14,13 Z"),
            Fill = Brushes.White,
            Stretch = Stretch.Uniform,
            Width = size * .60,
            Height = size * .60,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * .24),
            Background = Brush.Parse("#852441"),
            Child = symbol
        };
    }

    public static string Initials(string displayName, string username)
    {
        var words = (string.IsNullOrWhiteSpace(displayName) ? username : displayName).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(words.Take(2).Select(s => s[..1])).ToUpperInvariant();
    }

    public static Border Avatar(string initials, int size = 32)
    {
        var text = Text(initials, size * .36, "accent", FontWeight.SemiBold);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        var box = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2.0), Child = text };
        box.Classes.Add("tint");
        return box;
    }

    public static Border GroupDot(string color, int size = 11) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2.0),
        Background = new SolidColorBrush(Color.TryParse(color, out var c) ? c : Colors.Gray),
        VerticalAlignment = VerticalAlignment.Center
    };

    public static Control GroupBadges(IEnumerable<GroupTag> groups)
    {
        var tags = new WrapPanel();
        foreach (var group in groups)
        {
            var dot = GroupDot(group.Color);
            var color = ((SolidColorBrush)dot.Background!).Color;
            var label = Text(group.Name, 12, weight: FontWeight.Medium);
            label.MaxWidth = 240;
            var chip = new Border
            {
                Child = Row(6, dot, label),
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(130, color.R, color.G, color.B)),
                BorderThickness = new Thickness(1), Padding = new Thickness(9, 3),
                Margin = new Thickness(0, 0, 5, 3)
            };
            tags.Children.Add(chip);
        }
        return tags.Children.Count == 0 ? Text("Груп не призначено", 12, "muted") : tags;
    }

    public static void Cell(Grid parent, Control child, int col, int row = 0)
    {
        Grid.SetColumn(child, col);
        Grid.SetRow(child, row);
        parent.Children.Add(child);
    }
}

internal sealed class Glyph : TemplatedControl
{
    static Glyph()
    {
        AffectsRender<Glyph>(ForegroundProperty);
    }
    private static readonly Dictionary<string, string> Shapes = new()
    {
        ["bell"] = "M4,17 C6,15 6,14 6,10 A6,6 0 0 1 18,10 C18,14 18,15 20,17 Z M10,20 Q12,23 14,20",
        ["activity"] = "M2,12 H7 L10,4 L14,20 L17,12 H22",
        ["history"] = "M3,11 A9,9 0 1 1 5,18 M3,5 V11 H9 M12,7 V12 L16,15",
        ["home"] = "M3,10 L12,3 L21,10 V20 H14 V14 H10 V20 H3 Z",
        ["module"] = "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z",
        ["notebook"] = "M6,3 H19 V21 H6 Q4,21 4,19 V5 Q4,3 6,3 M8,3 V21 M11,8 H16 M11,12 H16",
        ["tickets"] = "M4,5 H20 V10 Q16,12 20,14 V19 H4 V14 Q8,12 4,10 Z M14,7 V9 M14,11 V13 M14,15 V17",
        ["printer"] = "M7,8 V3 H17 V8 M7,17 H4 V9 H20 V17 H17 M7,14 H17 V21 H7 Z M16,11 H18",
        ["server"] = "M3,4 H21 V10 H3 Z M3,14 H21 V20 H3 Z M6,7 H8 M6,17 H8 M17,7 H18 M17,17 H18",
        ["user"] = "M12,12 A4,4 0 1 1 12.01,12 M4,21 Q4,15 12,15 Q20,15 20,21",
        ["users"] = "M9,12 A3.7,3.7 0 1 1 9.01,12 M2,20 Q2,15 9,15 Q16,15 16,20 M16,5 Q21,5 20,10 Q19,12 17,12 M18,15 Q22,16 22,20",
        ["settings"] = "M3,7 H12 M16,7 H21 M3,17 H6 M10,17 H21 M14,10 A3,3 0 1 1 14.01,10 M8,20 A3,3 0 1 1 8.01,20",
        ["shield"] = "M12,2 L20,5 V11 Q20,17 12,22 Q4,17 4,11 V5 Z M8,11 L11,14 L16,9",
        ["lock"] = "M6,10 H18 V21 H6 Z M8,10 V7 A4,4 0 0 1 16,7 V10 M12,14 V17",
        ["sun"] = "M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12 M12,2 V5 M12,19 V22 M2,12 H5 M19,12 H22 M5,5 L7,7 M17,17 L19,19 M19,5 L17,7 M7,17 L5,19",
        ["theme"] = "M12,3 A9,9 0 1 0 21,12 A7,7 0 0 1 12,3 Z",
        ["logout"] = "M10,4 H4 V20 H10 M9,12 H21 M16,7 L21,12 L16,17",
        ["refresh"] = "M20,9 A8,8 0 0 0 5,7 L3,10 M3,5 V10 H8 M4,15 A8,8 0 0 0 19,17 L21,14 M21,19 V14 H16",
        ["plus"] = "M12,4 V20 M4,12 H20",
        ["minimize"] = "M5,12 H19",
        ["info"] = "M12,3 A9,9 0 1 0 12,21 A9,9 0 1 0 12,3 M12,10.5 V16 M12,7.4 V7.6",
        ["warning"] = "M12,3 L22,20 H2 Z M12,9 V14 M12,16.5 V17",
        ["down"] = "M6,9 L12,15 L18,9",
        ["close"] = "M5,5 L19,19 M19,5 L5,19",
        ["right"] = "M9,5 L16,12 L9,19",
        ["upload"] = "M12,16 V3 M7,8 L12,3 L17,8 M4,16 V21 H20 V16",
        ["arrow"] = "M4,12 H20 M14,6 L20,12 L14,18",
        ["link"] = "M4,12 H20 M6,9 V15 M18,9 V15",
        ["trash"] = "M4,6 H20 M9,6 V3 H15 V6 M6,6 L7,21 H17 L18,6 M10,10 V17 M14,10 V17",
        ["power"] = "M12,2 V12 M7,5 A8,8 0 1 0 17,5",
        ["check"] = "M3,12 L9,18 L21,5",
        ["edit"] = "M4,17 L15,6 L18,9 L7,20 L3,21 Z M17,4 L19,2 L22,5 L20,7",
        ["search"] = "M10,17 A7,7 0 1 1 10.01,17 M15,15 L21,21"
    };
    private static readonly Dictionary<string, Geometry> Paths = Shapes.ToDictionary(s => s.Key, s => Geometry.Parse(s.Value));
    private readonly Geometry shape;
    public Glyph(string? name, double size)
    {
        shape = Paths.GetValueOrDefault(name ?? "", Paths["module"]);
        Width = Height = size;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
    }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        using (context.PushTransform(Matrix.CreateScale(Bounds.Width / 24, Bounds.Height / 24)))
            context.DrawGeometry(null, new Pen(Foreground, 1.65, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), shape);
    }
}

/// <summary>Two related fields or panels share a row until their usable width requires stacking.</summary>
internal sealed class AdaptivePair : Panel
{
    private readonly double breakpoint, gap, leftFraction;
    public AdaptivePair(Control left, Control right, double breakpoint = 480, double gap = 14, double leftFraction = .5)
    {
        this.breakpoint = breakpoint;
        this.gap = gap;
        this.leftFraction = leftFraction;
        Children.Add(left);
        Children.Add(right);
    }
    protected override Size MeasureOverride(Size available)
    {
        bool beside = available.Width >= breakpoint && double.IsFinite(available.Width);
        double width = beside ? (available.Width - gap) * leftFraction : available.Width;
        Children[0].Measure(new Size(width, available.Height));
        Children[1].Measure(new Size(beside ? available.Width - width - gap : width, available.Height));
        var a = Children[0].DesiredSize;
        var b = Children[1].DesiredSize;
        return beside ? new Size(available.Width, Math.Max(a.Height, b.Height)) :
            new Size(Math.Max(a.Width, b.Width), a.Height + gap + b.Height);
    }
    protected override Size ArrangeOverride(Size size)
    {
        if (size.Width >= breakpoint)
        {
            double w = (size.Width - gap) * leftFraction;
            Children[0].Arrange(new Rect(0, 0, w, size.Height));
            Children[1].Arrange(new Rect(w + gap, 0, size.Width - w - gap, size.Height));
        }
        else
        {
            double h = Children[0].DesiredSize.Height;
            Children[0].Arrange(new Rect(0, 0, size.Width, h));
            Children[1].Arrange(new Rect(0, h + gap, size.Width, Math.Max(0, size.Height - h - gap)));
        }
        return size;
    }
}
