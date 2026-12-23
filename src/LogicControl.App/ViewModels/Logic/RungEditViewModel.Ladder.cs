using LogicControl.App.Composition;
using LogicControl.App.ViewModels.Develop;
using LogicControl.Core.Authoring;
using LogicControl.Core.Logic;

namespace LogicControl.App.ViewModels;

/// <summary>Where to go once what was typed on the ladder is in.</summary>
public enum TypingEnd
{
    /// <summary>Enter: to the instruction's next operand that is still a '?'.</summary>
    Enter,

    /// <summary>Tab.</summary>
    Next,

    /// <summary>Shift+Tab.</summary>
    Previous,

    /// <summary>Nowhere: the pointer or another command is already taking over.</summary>
    Stay,
}

// Changing the rung on its drawing. The text is still what is kept; everything here is a change to
// it by LadderEdit, so the two can be used side by side.
public sealed partial class RungEditViewModel
{
    private readonly record struct Step(string Text, LadderSelection Selection, bool Typed);

    private readonly Stack<Step> _undo = new();
    private readonly Stack<Step> _redo = new();
    private LadderRung _rung = LadderParser.Parse(null);
    private LadderSelection _selection;
    private LadderSelection _anchor;
    private LadderTypingViewModel? _typing;
    private string? _message;
    private bool _isTextShown;
    private bool _changing;
    private int _caret;

    /// <summary>What is picked: the next button or key acts on it.</summary>
    public LadderSelection Selection
    {
        get => _selection;
        private set
        {
            if (SetProperty(ref _selection, value))
            {
                NotifyLadderCommands();
            }
        }
    }

    /// <summary>The operand or instruction being typed on the ladder, or null.</summary>
    public LadderTypingViewModel? Typing
    {
        get => _typing;
        private set => SetProperty(ref _typing, value);
    }

    /// <summary>Why the last thing asked for was not done.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => _message is not null;

    /// <summary>The text can be read, so the drawing is all of the rung and can be changed. Otherwise only the text can.</summary>
    public bool CanEditLadder => _rung.IsValid;

    /// <summary>The neutral text under the ladder. Shown when asked for, and when it cannot be drawn.</summary>
    public bool IsTextShown
    {
        get => _isTextShown;
        set => SetProperty(ref _isTextShown, value);
    }

    /// <summary>Shows or hides the text, as asked - and not only because the rung could not be drawn.</summary>
    public RelayCommand ToggleTextCommand { get; private set; } = null!;

    /// <summary>The text was asked for or put away: what the next rung starts with.</summary>
    public event EventHandler? TextToggled;

    /// <summary>The instruction buttons. Branches have their own, which go around what is picked.</summary>
    public IReadOnlyList<SnippetViewModel> Snippets => RungListViewModel.CommonSnippets;

    /// <summary>Puts an instruction at what is picked and starts on its first unknown operand.</summary>
    public RelayParameterCommand InsertSnippetCommand { get; private set; } = null!;

    /// <summary>Any instruction, by typing its name.</summary>
    public RelayCommand OtherCommand { get; private set; } = null!;

    public RelayCommand BranchCommand { get; private set; } = null!;

    public RelayCommand AddLegCommand { get; private set; } = null!;

    public RelayCommand DeleteCommand { get; private set; } = null!;

    public RelayCommand UndoCommand { get; private set; } = null!;

    public RelayCommand RedoCommand { get; private set; } = null!;

    private void BuildLadder()
    {
        InsertSnippetCommand = new RelayParameterCommand(o => Insert((string)o!), o => o is string);
        OtherCommand = new RelayCommand(() => TypeInstruction(), () => CanEditLadder);
        BranchCommand = new RelayCommand(() => Change(LadderEdit.Branch), () => CanEditLadder);
        AddLegCommand = new RelayCommand(() => Change(LadderEdit.AddLeg), () => CanEditLadder && LadderEdit.AddLeg(Text, _selection) is not null);
        DeleteCommand = new RelayCommand(() => Delete(back: false), () => CanEditLadder);
        UndoCommand = new RelayCommand(() => Take(_undo, _redo), () => _undo.Count > 0);
        RedoCommand = new RelayCommand(() => Take(_redo, _undo), () => _redo.Count > 0);
        _rung = LadderParser.Parse(_text);
        ToggleTextCommand = new RelayCommand(() =>
        {
            IsTextShown = !IsTextShown;
            TextToggled?.Invoke(this, EventArgs.Empty);
        });
        _selection = _anchor = LadderPlaces.FirstUnknown(_rung) ?? LadderPlaces.BeforeOutputs(_rung, Shapes);
        _isTextShown = !CanEditLadder;
    }

    private void NotifyLadderCommands()
    {
        foreach (RelayCommand c in new[] { OtherCommand, BranchCommand, AddLegCommand, DeleteCommand, UndoCommand, RedoCommand })
        {
            c.NotifyCanExecuteChanged();
        }
    }

    /// <summary>The text is now something else, whoever changed it.</summary>
    private void OnTextChanged(string before)
    {
        if (!_changing)
        {
            // Typing in the text is one step however many letters it takes.
            if (_undo.Count == 0 || !_undo.Peek().Typed)
            {
                _undo.Push(new Step(before, _selection, Typed: true));
            }

            _redo.Clear();
            Typing = null;
        }

        Message = null;
        _rung = LadderParser.Parse(Text);
        if (!_changing && !LadderPlaces.IsOn(_rung, _selection))
        {
            Selection = _anchor = LadderPlaces.BeforeOutputs(_rung, Shapes);
        }

        // Stays once shown, or the box would go from under the caret as the rung comes right.
        IsTextShown |= !CanEditLadder;
        OnPropertyChanged(nameof(CanEditLadder));
        NotifyLadderCommands();
    }

    private void Put(string text, LadderSelection selection)
    {
        _changing = true;
        Text = text;
        _changing = false;
        Selection = _anchor = selection;
        NotifyLadderCommands();
    }

    private bool Change(Func<string, LadderSelection, LadderChange?> edit)
    {
        FinishTypingOrDrop();
        if (!CanEditLadder || edit(Text, _selection) is not { } change)
        {
            return false;
        }

        if (change.Text != Text)
        {
            _undo.Push(new Step(Text, _selection, Typed: false));
            _redo.Clear();
        }

        Put(change.Text, change.Selection);
        return true;
    }

    private void Take(Stack<Step> from, Stack<Step> to)
    {
        Typing = null;
        if (from.TryPop(out Step step))
        {
            to.Push(new Step(Text, _selection, Typed: false));
            Put(step.Text, step.Selection);
        }
    }

    // ------------------------------------------------------------------ picking

    public void Select(LadderSelection selection)
    {
        Message = null;
        if (LadderPlaces.IsOn(_rung, selection))
        {
            Selection = _anchor = selection;
        }
    }

    /// <summary>Everything from what was picked first to here, for Shift.</summary>
    public void SelectTo(LadderSelection to) => Selection = LadderPlaces.Between(_rung, _anchor, to);

    /// <summary>The caret moved in the text: the buttons act there.</summary>
    public void SelectAtCaret(int caret)
    {
        _caret = caret;
        if (CanEditLadder)
        {
            Selection = _anchor = LadderPlaces.AtCaret(_rung, Text, caret);
        }
    }

    public void Move(LadderDiagram diagram, LadderStep step, bool extend)
    {
        Message = null;
        if (extend && step is (LadderStep.Left or LadderStep.Right))
        {
            Selection = LadderPlaces.Extend(_rung, _anchor, _selection, right: step == LadderStep.Right);
        }
        else if (!extend && LadderPlaces.Step(_rung, diagram, _selection, step) is { } to)
        {
            Selection = _anchor = to;
        }
    }

    // ------------------------------------------------------------------ putting in and taking out

    private void Insert(string logic)
    {
        FinishTypingOrDrop();
        if (!CanEditLadder)
        {
            int at = Math.Clamp(_caret, 0, Text.Length);
            Text = Text[..at] + logic + Text[at..];
            _caret = at + logic.Length;
            return;
        }

        PutIn(logic);
    }

    private bool PutIn(string logic)
    {
        // A condition asked for with an output picked goes in front of it: after it, it would do nothing for it.
        bool before = LadderPlaces.Nodes(_rung, _selection) is { Count: > 0 } picked && LadderPlaces.IsOutput(picked[^1], Shapes)
            && LadderParser.Parse(logic).Root.Items.Any(n => !LadderPlaces.IsOutput(n, Shapes));
        if (!Change((text, at) => LadderEdit.Insert(text, at, logic, before)))
        {
            return false;
        }

        TypeUnknown(0);
        return true;
    }

    /// <summary>Delete or Backspace: what is picked, or what is that side of the gap. A whole branch is picked first, so one key never takes it.</summary>
    public void Delete(bool back)
    {
        FinishTypingOrDrop();
        if (Change(LadderEdit.Delete) || LadderPlaces.Beside(_rung, _selection, after: !back) is not { } beside)
        {
            return;
        }

        Select(LadderSelection.Of(beside));
        if (beside is LadderInstruction)
        {
            Change(LadderEdit.Delete);
        }
    }

    /// <summary>
    /// Delete or Backspace in the box over an operand. A new instruction opens that box by itself, so
    /// while its '?' is untouched the key means the instruction; and once the box is empty, so does
    /// Delete - not Backspace, which a person erasing a name may press once too often. False when
    /// the key is only about the letters.
    /// </summary>
    public bool DeleteTyped(bool back)
    {
        if (_typing is not { IsInstruction: false } typing
            || !(typing is { IsTouched: false, Text: "?", At.Operand: 0 } || (!back && typing.Text.Length == 0)))
        {
            return false;
        }

        CancelTyping();
        Selection = _anchor = typing.At;
        return Change(LadderEdit.Delete);
    }

    /// <summary>The picked logic as text, for the clipboard; null for a gap.</summary>
    public string? Copy() => CanEditLadder && !_selection.IsSpot ? Text[_selection.Start.._selection.End] : null;

    public void Paste(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Change((t, at) => LadderEdit.Insert(t, at, text)))
        {
            Message = "What was copied is not logic that can go on a rung.";
        }
    }

    /// <summary>Another instruction with the same operands: XIO for XIC.</summary>
    public void ChangeTo(string mnemonic) => Change((text, at) =>
        LadderPlaces.Instruction(_rung, at) is { Instruction: var i } && RungEdit.WithMnemonic(text, i, mnemonic) is { } changed
            ? new LadderChange(changed, at with { End = at.End + mnemonic.Length - i.Mnemonic.Length })
            : null);

    /// <summary>The one instruction picked, or null.</summary>
    public Instruction? Picked => LadderPlaces.Instruction(_rung, _selection)?.Instruction;

    // ------------------------------------------------------------------ typing on the ladder

    /// <summary>
    /// Starts typing where the selection is: over the picked operand, or a new instruction in a gap.
    /// <paramref name="typed"/> is the key that started it.
    /// </summary>
    public void Type(string? typed = null)
    {
        if (_selection.IsSpot)
        {
            TypeInstruction(typed);
        }
        else if (Picked is { Operands.Count: > 0 })
        {
            TypeOperand(Math.Max(0, _selection.Operand), typed);
        }
    }

    private void TypeOperand(int operand, string? typed = null)
    {
        LadderSelection at = _selection with { Operand = operand };
        if (LadderEdit.OperandAt(Text, at) is not { } range)
        {
            return;
        }

        Message = null;
        Selection = _anchor = at;
        string text = Text;
        Typing = new LadderTypingViewModel(at, isInstruction: false, text[range.Start..range.End], typed, (word, caret) =>
        {
            CompletionList list = _complete(text[..range.Start] + word + text[range.End..], range.Start + caret);
            return Within(list, range.Start, word.Length);
        });
    }

    /// <summary>A new instruction in the picked gap, or after what is picked.</summary>
    public void TypeInstruction(string? typed = null)
    {
        FinishTypingOrDrop();
        if (!CanEditLadder)
        {
            return;
        }

        Message = null;
        if (!_selection.IsSpot)
        {
            Selection = _anchor = LadderPlaces.After(_rung, _selection);
        }

        string text = Text;
        int start = _selection.Start;
        Typing = new LadderTypingViewModel(_selection, isInstruction: true, string.Empty, typed, (word, caret) =>
            Within(_complete(text[..start] + AsCall(word) + " " + text[start..], start + caret), start, word.Length));
    }

    /// <summary>The list for the whole rung, as places in the part of it that is being typed.</summary>
    private static CompletionList Within(CompletionList list, int start, int length) =>
        list.Items.Count == 0 || list.Start < start ? CompletionList.None
            : list with { Start = list.Start - start, Length = Math.Min(list.Length, length - (list.Start - start)) };

    public void CancelTyping()
    {
        Typing = null;
        Message = null;
    }

    /// <summary>Puts what was typed on the rung. False, with a <see cref="Message"/>, when it cannot be, and the typing stays open.</summary>
    public bool FinishTyping(TypingEnd then)
    {
        if (_typing is not { } typing)
        {
            return true;
        }

        if (typing.IsInstruction)
        {
            if (string.IsNullOrWhiteSpace(typing.Text))
            {
                Typing = null;
                return true;
            }

            if (Build(typing.Text) is not { } logic)
            {
                return false;
            }

            Typing = null;
            Selection = _anchor = typing.At;
            bool done = PutIn(logic);
            if (then == TypingEnd.Stay)
            {
                Typing = null;
            }

            return done;
        }

        if (LadderEdit.SetOperand(Text, typing.At, typing.Text) is null)
        {
            Message = $"\"{typing.Text}\" is not one operand.";
            return false;
        }

        Typing = null;
        Selection = typing.At;
        Change((text, at) => LadderEdit.SetOperand(text, at, typing.Text));
        int count = Picked?.Operands.Count ?? 0;
        int next = typing.At.Operand + (then == TypingEnd.Previous ? -1 : 1);
        if (then == TypingEnd.Enter)
        {
            TypeUnknown(next);
        }
        else if (then != TypingEnd.Stay && next >= 0 && next < count)
        {
            TypeOperand(next);
        }

        return true;
    }

    /// <summary>Something else was asked for: what was typed goes in if it can, and is dropped if not.</summary>
    public void FinishTypingOrDrop()
    {
        if (!FinishTyping(TypingEnd.Stay))
        {
            CancelTyping();
        }
    }

    private void TypeUnknown(int from)
    {
        if (Picked is { } instruction && instruction.Operands.Skip(from).ToList().IndexOf("?") is >= 0 and int at)
        {
            TypeOperand(from + at);
        }
    }

    /// <summary>"TON Timer 500 0" as TON(Timer,500,0 - each letter in the same place, so that names are found under the caret.</summary>
    private string AsCall(string typed)
    {
        int end = 0;
        while (end < typed.Length && (char.IsAsciiLetterOrDigit(typed[end]) || typed[end] == '_'))
        {
            end++;
        }

        if (end == 0 || end >= typed.Length || typed[end] != ' ' || typed[end..].TrimStart().StartsWith('(')
            || Shapes(typed[..end]) is not { OperandNames.Count: > 0 } shape)
        {
            return typed;
        }

        // The last operand takes the rest, so an expression can have spaces in it.
        char[] call = typed.ToCharArray();
        call[end] = '(';
        int commas = shape.OperandNames.Count - 1;
        for (int i = end + 1; i < call.Length && commas > 0; i++)
        {
            if (call[i] == ' ' && call[i - 1] is not (' ' or '(' or ','))
            {
                call[i] = ',';
                commas--;
            }
        }

        return new string(call);
    }

    /// <summary>What was typed as neutral text, with a '?' for each operand left out; null, with a message, when it is no instruction.</summary>
    private string? Build(string typed)
    {
        string call = AsCall(typed.Trim());
        if (!call.Contains('(', StringComparison.Ordinal))
        {
            call += "()";
        }
        else if (LadderParser.Parse(call + ")") is { IsValid: true, Root.Items: [LadderInstruction one] } && one.End == call.Length + 1)
        {
            call += ")";
        }

        LadderRung rung = LadderParser.Parse(call);
        if (!rung.IsValid || rung.Root.Items.Count == 0)
        {
            Message = $"\"{typed.Trim()}\" is not an instruction.";
            return null;
        }

        if (rung.Instructions.FirstOrDefault(i => Shapes(i.Mnemonic) is null && !InstructionCatalog.IsKnown(i.Mnemonic)) is { } unknown)
        {
            Message = $"There is no instruction or Add-On called {unknown.Mnemonic}.";
            return null;
        }

        if (rung.Root.Items is not [LadderInstruction { Instruction: var single }] || Shapes(single.Mnemonic) is not { } shape)
        {
            return call;
        }

        if (single.Operands.Count == 0 && RungListViewModel.CommonSnippets.FirstOrDefault(s => s.Text.StartsWith(shape.Mnemonic + "(", StringComparison.Ordinal)) is { } usual)
        {
            return usual.Text;
        }

        IEnumerable<string> operands = single.Operands.Select(o => o.Length == 0 ? "?" : o);
        return $"{shape.Mnemonic}({string.Join(',', operands.Concat(Enumerable.Repeat("?", Math.Max(0, shape.OperandNames.Count - single.Operands.Count))))})";
    }
}
