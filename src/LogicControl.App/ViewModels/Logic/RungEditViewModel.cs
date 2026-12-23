using LogicControl.App.Composition;
using LogicControl.Core.Authoring;
using LogicControl.Core.Logic;

namespace LogicControl.App.ViewModels;

/// <summary>
/// One rung being changed where it is drawn on the Logic tab: its ladder and comment, the text
/// behind them, and what Studio 5000 would say about it. Nothing reaches the drafts until it is kept.
/// The Develop tab uses the same for the rung selected there, live: every change is the draft's at once.
/// </summary>
public sealed partial class RungEditViewModel : ObservableObject
{
    private readonly Func<RungScope> _scope;
    private readonly Func<string, int, CompletionList> _complete;
    private readonly string _originalText;
    private readonly string _originalComment;
    private string _text;
    private string _comment;
    private IReadOnlyList<string> _problems = [];

    /// <param name="index">The rung's place in the routine as shown, or where a new one goes.</param>
    public RungEditViewModel(
        int index, bool isNew, string text, string comment, Func<RungScope> scope, Func<string, InstructionShape?> shapes,
        Action keep, Action cancel, Func<string, int, CompletionList>? complete = null, bool isLive = false)
    {
        Index = index;
        IsNew = isNew;
        IsLive = isLive;
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _text = _originalText = text;
        _comment = _originalComment = comment;
        Shapes = shapes;
        _complete = complete ?? ((typed, caret) => RungCompletion.At(typed, caret, scope()));
        Completion = new CompletionViewModel(_complete);
        KeepCommand = new RelayCommand(keep, () => !isLive);
        CancelCommand = new RelayCommand(cancel, () => !isLive);
        BuildLadder();
        Check();
    }

    /// <summary>The names that fit where the caret is in <see cref="Text"/>.</summary>
    public CompletionViewModel Completion { get; }

    public int Index { get; }

    public bool IsNew { get; }

    /// <summary>Part of the Develop tab's list, which has its own comment and problems, and no Keep or Cancel.</summary>
    public bool IsLive { get; }

    public bool IsOnItsOwn => !IsLive;

    /// <summary>What an operand is, for the tooltips.</summary>
    public Func<string, string?>? Describe { get; init; }

    private Func<string, string?>? _descriptions;

    /// <summary>What to write beside the operands, or null.</summary>
    public Func<string, string?>? Descriptions { get => _descriptions; set => SetProperty(ref _descriptions, value); }

    public string OriginalText => _originalText;

    public string Title => IsLive ? string.Empty : IsNew ? $"New rung {Index}" : $"Editing rung {Index}";

    public string Text
    {
        get => _text;
        set
        {
            string before = _text;
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                OnTextChanged(before);
                Check();
            }
        }
    }

    public string Comment
    {
        get => _comment;
        set => SetProperty(ref _comment, value ?? string.Empty);
    }

    /// <summary>Something would be lost by dropping it.</summary>
    public bool IsDirty => _text != _originalText || _comment != _originalComment;

    public IReadOnlyList<string> Problems
    {
        get => _problems;
        private set
        {
            if (SetProperty(ref _problems, value))
            {
                OnPropertyChanged(nameof(HasProblems));
            }
        }
    }

    public bool HasProblems => _problems.Count > 0;

    public Func<string, InstructionShape?> Shapes { get; }

    public RelayCommand KeepCommand { get; }

    public RelayCommand CancelCommand { get; }

    public RungDraft ToDraft()
    {
        string text = _text.Trim();
        if (text.Length > 0 && !text.EndsWith(';'))
        {
            text += ";";
        }

        return new RungDraft(text, string.IsNullOrWhiteSpace(_comment) ? null : _comment);
    }

    private void Check() =>
        Problems = IsLive ? [] : [.. DraftChecker.CheckRung(_text, _scope()).Select(i => (i.IsError ? "Error: " : "Warning: ") + i.Message)];
}
