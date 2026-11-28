using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Tasks.Desktop;

/// <summary>An embedded run reserves one unsplittable box for a real Avalonia button.
/// Selection, hit testing, wrapping and the IME all share the editor's text coordinate system.</summary>
internal sealed class MentionPresenter(MentionEditor editor, Func<InlineReference, Button> createChip) : TextPresenter
{
    private readonly List<(InlineReference Span, Button Chip)> chips = [];
    private double availableWidth = double.PositiveInfinity;

    public void UpdateRuns()
    {
        if (chips.Select(c => c.Span).SequenceEqual(editor.Document.Runs))
        {
            InvalidateTextLayout();
            return;
        }
        foreach (var (_, chip) in chips) { VisualChildren.Remove(chip); LogicalChildren.Remove(chip); }
        chips.Clear();
        foreach (var run in editor.Document.Runs)
        {
            var chip = createChip(run);
            chip.Measure(new Size(availableWidth, double.PositiveInfinity));
            chip.Click += (_, _) => editor.Reopen(run);
            chips.Add((run, chip));
            LogicalChildren.Add(chip);
            VisualChildren.Add(chip);
        }
        InvalidateTextLayout();
    }

    private bool HasChips => chips.Count > 0 && Text == editor.Document.Text && string.IsNullOrEmpty(PreeditText);

    protected override Size MeasureOverride(Size availableSize)
    {
        availableWidth = availableSize.Width;
        foreach (var (_, chip) in chips) chip.Measure(new Size(availableWidth, double.PositiveInfinity));
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        availableWidth = Math.Max(1, finalSize.Width);
        var size = base.ArrangeOverride(finalSize);
        foreach (var (run, chip) in chips)
        {
            var bounds = HasChips ? TextLayout.HitTestTextRange(run.Start, run.End - run.Start).FirstOrDefault() : default;
            chip.Arrange(bounds);
            var start = Math.Min(SelectionStart, SelectionEnd);
            var end = Math.Max(SelectionStart, SelectionEnd);
            chip.Opacity = start < run.End && end > run.Start ? .65 : 1;
        }
        return size;
    }

    protected override TextLayout CreateTextLayout()
    {
        if (!HasChips) return base.CreateTextLayout();
        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var normal = new GenericTextRunProperties(typeface, FontSize, foregroundBrush: Foreground);
        var selected = new GenericTextRunProperties(typeface, FontSize, foregroundBrush: SelectionForegroundBrush ?? Foreground);
        int start = Math.Min(SelectionStart, SelectionEnd), end = Math.Max(SelectionStart, SelectionEnd);
        var source = new Source(editor.Document.Text, chips, normal, selected, start, end);
        var paragraph = new GenericTextParagraphProperties(FlowDirection, TextAlignment, true, false, normal, TextWrapping, LineHeight, 0, LetterSpacing);
        return new TextLayout(source, paragraph, maxWidth: Math.Max(1, availableWidth));
    }

    private sealed class Source(string text, List<(InlineReference Span, Button Chip)> chips,
        TextRunProperties normal, TextRunProperties selected, int selectionStart, int selectionEnd) : ITextSource
    {
        public TextRun? GetTextRun(int index)
        {
            // A drawable has only a rectangle. With no following run, Avalonia 11.3
            // resolves its terminal text position to that rectangle's leading edge.
            // End the paragraph explicitly so the layout owns a trailing caret stop.
            if (index == text.Length && chips[^1].Span.End == index) return new TextEndOfParagraph();
            if (index >= text.Length) return null;
            int end = text.Length;
            foreach (var (run, chip) in chips)
            {
                if (run.Start == index) return new EmbeddedChip(run.End - run.Start, chip.DesiredSize, normal);
                if (run.Start > index) { end = run.Start; break; }
            }
            if (selectionStart > index) end = Math.Min(end, selectionStart);
            if (selectionEnd > index) end = Math.Min(end, selectionEnd);
            return new TextCharacters(text.AsMemory(index, end - index), index >= selectionStart && index < selectionEnd ? selected : normal);
        }
    }

    private sealed class EmbeddedChip(int length, Size size, TextRunProperties properties) : DrawableTextRun
    {
        public override int Length => length;
        public override Size Size => size;
        public override TextRunProperties Properties => properties;
        public override double Baseline => size.Height * .72;
        public override void Draw(DrawingContext drawingContext, Point origin) { } // Its child button draws itself.
    }
}
