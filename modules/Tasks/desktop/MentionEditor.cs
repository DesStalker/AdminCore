using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tasks.Desktop;

internal sealed class MentionEditor : TextBox
{
    private sealed record State(MentionDocument Document, int Anchor, int Focus);
    private readonly List<State> undo = [], redo = [];
    private MentionPresenter? presenter;
    private bool applying;
    public MentionDocument Document { get; private set; }
    public event Action? Changed;
    public event Action<InlineReference>? SearchReopened;
    protected override Type StyleKeyOverride => typeof(TextBox);

    public MentionEditor(MentionDocument document, Func<InlineReference, Button> createChip)
    {
        Document = document;
        AcceptsReturn = true;
        TextWrapping = TextWrapping.Wrap;
        VerticalContentAlignment = VerticalAlignment.Top;
        MinHeight = 88;
        MaxHeight = 192;
        MaxLength = 8000;
        IsUndoEnabled = false; // A history entry includes the identity spans, even when its text is unchanged.
        Text = document.Text;
        Template = new FuncControlTemplate<MentionEditor>((_, names) =>
        {
            presenter = new MentionPresenter(this, createChip) { Name = "PART_TextPresenter" };
            names.Register(presenter.Name, presenter);
            presenter.Bind(TextPresenter.TextProperty, this.GetObservable(TextProperty));
            presenter.Bind(TextPresenter.CaretIndexProperty, this.GetObservable(CaretIndexProperty));
            presenter.Bind(TextPresenter.SelectionStartProperty, this.GetObservable(SelectionStartProperty));
            presenter.Bind(TextPresenter.SelectionEndProperty, this.GetObservable(SelectionEndProperty));
            presenter.Bind(TextPresenter.TextWrappingProperty, this.GetObservable(TextWrappingProperty));
            presenter.Bind(TextPresenter.CaretBrushProperty, this.GetObservable(CaretBrushProperty));
            presenter.Bind(TextPresenter.SelectionBrushProperty, this.GetObservable(SelectionBrushProperty));
            presenter.Bind(TextPresenter.SelectionForegroundBrushProperty, this.GetObservable(SelectionForegroundBrushProperty));
            presenter.UpdateRuns();
            var scroller = new ScrollViewer { Name = "PART_ScrollViewer", Content = presenter,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            names.Register(scroller.Name, scroller);
            var border = new Border { Name = "PART_BorderElement", Child = scroller };
            names.Register(border.Name, border);
            border.Bind(Border.BackgroundProperty, this.GetObservable(BackgroundProperty), BindingPriority.Template);
            border.Bind(Border.BorderBrushProperty, this.GetObservable(BorderBrushProperty), BindingPriority.Template);
            border.Bind(Border.BorderThicknessProperty, this.GetObservable(BorderThicknessProperty), BindingPriority.Template);
            border.Bind(Border.CornerRadiusProperty, this.GetObservable(CornerRadiusProperty), BindingPriority.Template);
            border.Bind(Border.PaddingProperty, this.GetObservable(PaddingProperty), BindingPriority.Template);
            return border;
        });
        PastingFromClipboard += async (_, e) =>
        {
            e.Handled = true;
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            try { if (await clipboard.TryGetTextAsync() is { Length: > 0 } text) ReplaceSelection(text); }
            catch (System.Runtime.InteropServices.COMException) { } // Clipboard can be temporarily owned by another process.
        };
    }

    private State Current() => new(Document, SelectionStart, SelectionEnd);
    private void Remember()
    {
        undo.Add(Current());
        if (undo.Count > 128) undo.RemoveAt(0);
        redo.Clear();
    }

    private void Restore(State state)
    {
        applying = true;
        try
        {
            Document = state.Document;
            SetCurrentValue(TextProperty, Document.Text);
            presenter?.UpdateRuns();
            CaretIndex = state.Focus;
            SelectionStart = state.Anchor;
            SelectionEnd = state.Focus;
        }
        finally { applying = false; }
        Changed?.Invoke();
    }

    public bool Replace(int start, int end, string value, Tasks.Contracts.TicketReference? token = null)
    {
        if (Document.Text.Length - (end - start) + value.Length > MaxLength) return false;
        Remember();
        var after = start + value.Length;
        Restore(new(Document.Replace(start, end, value, token), after, after));
        return true;
    }

    private void ReplaceSelection(string value)
    {
        var (start, end) = Document.AtomicRange(SelectionStart, SelectionEnd);
        int room = MaxLength - (Document.Text.Length - end + start);
        if (room <= 0 && value.Length > 0) return;
        if (value.Length > room)
        {
            if (room > 0 && char.IsHighSurrogate(value[room - 1])) room--;
            value = value[..room];
        }
        Replace(start, end, value);
    }

    public void Reopen(InlineReference span)
    {
        if (!Document.Runs.Contains(span)) return;
        Replace(span.Start, span.End, span.Label);
        Focus();
        SearchReopened?.Invoke(span);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text)) { base.OnTextInput(e); return; }
        ReplaceSelection(e.Text);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (control && (e.Key == Key.Z || e.Key == Key.Y))
        {
            bool forward = e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var from = forward ? redo : undo;
            if (from.Count > 0)
            {
                (forward ? undo : redo).Add(Current());
                var last = from[^1];
                from.RemoveAt(from.Count - 1);
                Restore(last);
            }
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Back or Key.Delete)
        {
            if (SelectionStart != SelectionEnd) { ReplaceSelection(""); e.Handled = true; return; }
            var run = Document.Runs.FirstOrDefault(r => e.Key == Key.Back ? r.End == CaretIndex : r.Start == CaretIndex);
            if (run is not null)
            {
                if (e.Key == Key.Back && !control) Reopen(run);
                else Replace(run.Start, run.End, "");
                e.Handled = true;
                return;
            }
        }
        if (e.Key is Key.Back or Key.Delete)
        {
            // The base editor handles grapheme clusters, CRLF and word deletion.
            deleteForward = e.Key == Key.Delete;
            try { base.OnKeyDown(e); }
            finally { deleteForward = false; }
            return;
        }
        base.OnKeyDown(e);
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.Up or Key.Down)
        {
            if (SelectionStart != SelectionEnd)
            {
                var (start, end) = Document.AtomicRange(SelectionStart, SelectionEnd);
                bool reversed = SelectionStart > SelectionEnd;
                SelectionStart = reversed ? end : start;
                SelectionEnd = reversed ? start : end;
            }
            else if (Document.Runs.FirstOrDefault(r => r.Start < CaretIndex && r.End > CaretIndex) is { } run)
                CaretIndex = e.Key is Key.Left or Key.Home or Key.Up ? run.Start : run.End;
        }
    }

    private bool deleteForward;

    // Native cut, IME, newline and ordinary deletion also enter via the TextBox property.
    // Use the selection/caret to disambiguate edits beside repeated, identical labels.
    protected override string? CoerceText(string? value)
    {
        var result = base.CoerceText(value);
        var next = result ?? "";
        if (applying || Document is null || Document.Text == next) return result;
        var old = Document.Text;
        var (start, end) = Document.AtomicRange(SelectionStart, SelectionEnd);
        int delta = next.Length - old.Length;
        bool Fits(int a, int b) => a >= 0 && b >= a && b <= old.Length && b + delta >= a &&
            next.AsSpan().StartsWith(old.AsSpan(0, a)) && next.AsSpan(b + delta).SequenceEqual(old.AsSpan(b));
        if (!Fits(start, end))
        {
            if (deleteForward && delta < 0 && Fits(CaretIndex, CaretIndex - delta)) (start, end) = (CaretIndex, CaretIndex - delta);
            else if (delta < 0 && Fits(CaretIndex + delta, CaretIndex)) (start, end) = (CaretIndex + delta, CaretIndex);
            else if (delta < 0 && Fits(CaretIndex, CaretIndex - delta)) (start, end) = (CaretIndex, CaretIndex - delta);
            else { start = 0; end = old.Length; }
        }
        Remember();
        Document = Document.Replace(start, end, next[start..(end + delta)]);
        presenter?.UpdateRuns();
        Changed?.Invoke();
        return result;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new EditorPeer(this);

    private sealed class EditorPeer(MentionEditor owner) : TextBoxAutomationPeer(owner), IValueProvider
    {
        void IValueProvider.SetValue(string? value)
            => owner.Replace(0, owner.Document.Text.Length, value ?? "");
    }
}
