using System.Globalization;
using LogicControl.App.Composition;
using LogicControl.Core.Authoring;
using LogicControl.Core.Logic;

namespace LogicControl.App.ViewModels;

/// <summary>
/// Ctrl+H on the Logic tab: one tag in the place of another, on a rung or all through the routine on
/// screen. Every rung it would change is listed as it will be, and can be left out.
/// </summary>
public sealed class ReplaceTagViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<(int Index, string Text)>> _rungs;
    private readonly Func<RungScope?> _scope;
    private readonly Func<int?> _here;
    private readonly Action<string, string, IReadOnlyList<ReplaceRowViewModel>> _replace;
    private bool _isOpen;
    private bool _wholeRoutine = true;
    private string _from = string.Empty;
    private string _to = string.Empty;

    /// <param name="rungs">The rungs on screen that can be changed, by their place in the draft.</param>
    /// <param name="scope">What they can see, or null when they cannot be changed.</param>
    /// <param name="here">The selected rung's place.</param>
    /// <param name="complete">What fits in either box.</param>
    /// <param name="replace">Makes the change.</param>
    public ReplaceTagViewModel(
        Func<IReadOnlyList<(int Index, string Text)>> rungs, Func<RungScope?> scope, Func<int?> here,
        Func<string, int, CompletionList> complete, Action<string, string, IReadOnlyList<ReplaceRowViewModel>> replace)
    {
        _rungs = rungs;
        _scope = scope;
        _here = here;
        _replace = replace;
        FromCompletion = new CompletionViewModel(complete);
        ToCompletion = new CompletionViewModel(complete);
        ReplaceCommand = new RelayCommand(Replace, () => Rows.Any(r => r.IsIncluded));
        CloseCommand = new RelayCommand(Close);
    }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public string From
    {
        get => _from;
        set
        {
            if (SetProperty(ref _from, value ?? string.Empty))
            {
                Look();
            }
        }
    }

    public string To
    {
        get => _to;
        set
        {
            if (SetProperty(ref _to, value ?? string.Empty))
            {
                Look();
            }
        }
    }

    public CompletionViewModel FromCompletion { get; }

    public CompletionViewModel ToCompletion { get; }

    /// <summary>All of the routine on screen, or only the selected rung.</summary>
    public bool WholeRoutine
    {
        get => _wholeRoutine;
        set
        {
            if (SetProperty(ref _wholeRoutine, value))
            {
                OnPropertyChanged(nameof(ThisRung));
                Look();
            }
        }
    }

    public bool ThisRung
    {
        get => !_wholeRoutine;
        set => WholeRoutine = !value;
    }

    public string RungText => _here() is { } at ? $"Rung {at.ToString(CultureInfo.InvariantCulture)} only" : "Selected rung only";

    public bool HasRung => _here() is not null;

    public IReadOnlyList<ReplaceRowViewModel> Rows { get; private set; } = [];

    /// <summary>How much would change, or what is still missing.</summary>
    public string Summary { get; private set; } = string.Empty;

    /// <summary>Something to know first: the new tag is not declared.</summary>
    public string? Warning { get; private set; }

    public bool HasWarning => Warning is not null;

    public RelayCommand ReplaceCommand { get; }

    public RelayCommand CloseCommand { get; }

    /// <param name="operand">The tag to replace, when it was asked for from a rung.</param>
    public void Open(string? operand)
    {
        if (_scope() is null)
        {
            return;
        }

        if (operand is not null)
        {
            _from = _to = operand;
            OnPropertyChanged(nameof(From));
            OnPropertyChanged(nameof(To));
        }

        if (!HasRung)
        {
            _wholeRoutine = true;
            OnPropertyChanged(nameof(WholeRoutine));
            OnPropertyChanged(nameof(ThisRung));
        }

        OnPropertyChanged(nameof(RungText));
        OnPropertyChanged(nameof(HasRung));
        IsOpen = true;
        Look();
    }

    public void Close()
    {
        FromCompletion.Close();
        ToCompletion.Close();
        IsOpen = false;
    }

    /// <summary>The routine on screen changed under it.</summary>
    internal void Refresh()
    {
        if (_isOpen)
        {
            if (_scope() is null)
            {
                Close();
            }
            else
            {
                Look();
            }
        }
    }

    private void Look()
    {
        if (!_isOpen)
        {
            return;
        }

        string from = _from.Trim();
        string to = _to.Trim();
        bool ready = TagReplace.IsTag(from) && TagReplace.IsTag(to) && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        int uses = 0;
        var rows = new List<ReplaceRowViewModel>();

        // Before there is a new name, the list is of the rungs that have the old one.
        int? here = _wholeRoutine ? null : _here();
        foreach ((int index, string text) in _rungs().Where(r => _wholeRoutine || r.Index == here))
        {
            (string after, int count) = TagReplace.In(text, from, ready ? to : from);
            if (count > 0)
            {
                uses += count;
                rows.Add(new ReplaceRowViewModel(index, text, after, ready, ReplaceCommand.NotifyCanExecuteChanged));
            }
        }

        Rows = rows;
        string where = _wholeRoutine ? "this routine" : "this rung";
        Summary = !TagReplace.IsTag(from) ? "Type the tag to replace: a tag, a member, an element or a bit."
            : uses == 0 ? $"{from} is not used in {where}."
            : $"{Count(uses, "use")} on {Count(rows.Count, "rung")}{(ready ? string.Empty : ". Type what goes in its place.")}";
        Warning = ready && _scope() is { } scope && Undeclared(to, scope) is { } name ? $"{name} is not declared {scope.Where}." : null;
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Warning));
        OnPropertyChanged(nameof(HasWarning));
        ReplaceCommand.NotifyCanExecuteChanged();
    }

    private static string? Undeclared(string tag, RungScope scope) =>
        TagReference.BaseNames(tag).FirstOrDefault(n => !n.Contains(':', StringComparison.Ordinal) && !scope.TryFindTag(n, out _));

    private static string Count(int n, string what) => $"{n.ToString(CultureInfo.InvariantCulture)} {what}{(n == 1 ? string.Empty : "s")}";

    private void Replace()
    {
        List<ReplaceRowViewModel> chosen = [.. Rows.Where(r => r.IsIncluded)];
        if (chosen.Count > 0)
        {
            Close();
            _replace(_from.Trim(), _to.Trim(), chosen);
        }
    }
}

/// <summary>One rung a replacement would change.</summary>
public sealed class ReplaceRowViewModel(int index, string before, string after, bool isReady, Action changed) : ObservableObject
{
    private bool _isIncluded = isReady;

    public int Index { get; } = index;

    public string Before { get; } = before;

    public string After { get; } = after;

    /// <summary>There is a new name, so it can be ticked.</summary>
    public bool IsReady { get; } = isReady;

    public bool IsIncluded
    {
        get => _isIncluded;
        set
        {
            if (SetProperty(ref _isIncluded, value))
            {
                changed();
            }
        }
    }
}
