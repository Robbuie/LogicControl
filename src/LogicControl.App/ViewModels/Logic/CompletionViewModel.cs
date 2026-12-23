using LogicControl.App.Composition;
using LogicControl.Core.Authoring;

namespace LogicControl.App.ViewModels;

/// <summary>
/// The list of names under a box where logic is typed. The window tells it where the caret is and
/// puts in what is picked; what fits is <see cref="RungCompletion"/>'s to say.
/// </summary>
public sealed class CompletionViewModel : ObservableObject
{
    private readonly Func<string, int, CompletionList> _find;
    private CompletionList _list = CompletionList.None;
    private CompletionItem? _selected;
    private bool _isOpen;

    /// <param name="find">What fits in a text at a caret.</param>
    public CompletionViewModel(Func<string, int, CompletionList> find)
    {
        _find = find ?? throw new ArgumentNullException(nameof(find));
    }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public IReadOnlyList<CompletionItem> Items => _list.Items;

    /// <summary>The operand being typed: "TON: Preset".</summary>
    public string Hint => _list.Hint;

    public bool HasHint => Hint.Length > 0;

    /// <summary>Where in the text the picked name goes.</summary>
    public int Start => _list.Start;

    public int Length => _list.Length;

    public CompletionItem? Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    /// <summary>
    /// Looks again. By itself the list opens once a name has been started or a dot typed;
    /// <paramref name="asked"/> (Ctrl+Space) opens it anywhere.
    /// </summary>
    public void Look(string text, int caret, bool asked = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        caret = Math.Clamp(caret, 0, text.Length);
        char before = caret > 0 ? text[caret - 1] : ' ';
        if (!asked && !(char.IsAsciiLetterOrDigit(before) || before is '_' or '.' or ':'))
        {
            Close();
            return;
        }

        CompletionList list = _find(text, caret);

        // Nothing to add to a name that is already whole.
        bool whole = list.Items.Count == 1 && text.AsSpan(list.Start, list.Length).Equals(list.Items[0].Text, StringComparison.OrdinalIgnoreCase);
        if (list.Items.Count == 0 || whole)
        {
            Close();
            return;
        }

        _list = list;
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(HasHint));
        Selected = list.Items[0];
        IsOpen = true;
    }

    public void Close() => IsOpen = false;

    public void Step(int by)
    {
        if (Items.Count > 0)
        {
            int at = _selected is null ? -1 : Items.ToList().IndexOf(_selected);
            Selected = Items[Math.Clamp(at + by, 0, Items.Count - 1)];
        }
    }
}
