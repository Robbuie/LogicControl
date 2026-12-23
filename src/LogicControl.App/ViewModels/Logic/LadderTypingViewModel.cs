using LogicControl.App.Composition;
using LogicControl.Core.Authoring;
using LogicControl.Core.Logic;

namespace LogicControl.App.ViewModels;

/// <summary>What is being typed on the ladder itself: one operand, or a new instruction for a gap. A new one for each.</summary>
public sealed class LadderTypingViewModel : ObservableObject
{
    private string _text;

    /// <param name="at">The operand, or the gap a new instruction goes in.</param>
    /// <param name="was">What the operand says now.</param>
    /// <param name="typed">What the first key press already gave, in the place of it.</param>
    public LadderTypingViewModel(LadderSelection at, bool isInstruction, string was, string? typed, Func<string, int, CompletionList> find)
    {
        At = at;
        IsInstruction = isInstruction;
        _text = typed ?? was;
        IsTouched = typed is not null;
        Completion = new CompletionViewModel(find);
    }

    public LadderSelection At { get; }

    public bool IsInstruction { get; }

    /// <summary>Something was typed: until then the list of names stays out of the way.</summary>
    public bool IsTouched { get; private set; }

    public CompletionViewModel Completion { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                IsTouched = true;
            }
        }
    }

    public string ToolTip => IsInstruction
        ? "An instruction, alone or with its operands: XIC Start. Enter puts it in, Esc leaves the rung as it was."
        : "Enter keeps it, Tab goes on to the next operand, Esc leaves it as it was.";
}
