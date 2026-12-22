using LogicControl.App.Composition;
using LogicControl.App.ViewModels.Develop;
using LogicControl.Core.Authoring;
using LogicControl.Core.Logic;

namespace LogicControl.App.ViewModels;

/// <summary>
/// One rung being changed where it is drawn on the Logic tab: its text and comment, the ladder as
/// typed, and what Studio 5000 would say about it. Nothing reaches the drafts until it is kept.
/// </summary>
public sealed class RungEditViewModel : ObservableObject
{
    private readonly Func<RungScope> _scope;
    private readonly string _originalText;
    private readonly string _originalComment;
    private string _text;
    private string _comment;
    private IReadOnlyList<string> _problems = [];

    /// <param name="index">The rung's place in the routine as shown, or where a new one goes.</param>
    public RungEditViewModel(
        int index, bool isNew, string text, string comment, Func<RungScope> scope, Func<string, InstructionShape?> shapes,
        Action keep, Action cancel)
    {
        Index = index;
        IsNew = isNew;
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _text = _originalText = text;
        _comment = _originalComment = comment;
        Shapes = shapes;
        KeepCommand = new RelayCommand(keep);
        CancelCommand = new RelayCommand(cancel);
        InsertSnippetCommand = new RelayParameterCommand(o => Text = RungListViewModel.SnippetInsert(Text, (string)o!), o => o is string);
        Check();
    }

    public int Index { get; }

    public bool IsNew { get; }

    public string OriginalText => _originalText;

    public string Title => IsNew ? $"New rung {Index}" : $"Editing rung {Index}";

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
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

    public IReadOnlyList<SnippetViewModel> Snippets => RungListViewModel.CommonSnippets;

    public RelayCommand KeepCommand { get; }

    public RelayCommand CancelCommand { get; }

    public RelayParameterCommand InsertSnippetCommand { get; }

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
        Problems = [.. DraftChecker.CheckRung(_text, _scope()).Select(i => (i.IsError ? "Error: " : "Warning: ") + i.Message)];
}
