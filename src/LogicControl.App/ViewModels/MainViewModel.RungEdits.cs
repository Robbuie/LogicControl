using System.Globalization;
using LogicControl.App.Composition;
using LogicControl.App.ViewModels.Develop;
using LogicControl.Core.Authoring;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.App.ViewModels;

// Changing rungs where they are drawn. Every change is a revision of the same draft the Develop
// tab edits, so the checks, the history, the exports and the undo there all apply to it.
public sealed partial class MainViewModel
{
    private RungEditViewModel? _rungEdit;

    /// <summary>The rung being typed on the Logic tab, or null. One at a time.</summary>
    public RungEditViewModel? RungEdit
    {
        get => _rungEdit;
        private set => SetProperty(ref _rungEdit, value);
    }

    /// <summary>Opens a rung for editing in place - the parameter's, or the selected one.</summary>
    public RelayParameterCommand EditHereCommand { get; private set; } = null!;

    public RelayParameterCommand InsertAboveCommand { get; private set; } = null!;

    public RelayParameterCommand InsertBelowCommand { get; private set; } = null!;

    public RelayParameterCommand DeleteRungCommand { get; private set; } = null!;

    /// <summary>Holds a rung false with an AFI, or takes the AFI off.</summary>
    public RelayParameterCommand ToggleHeldFalseCommand { get; private set; } = null!;

    /// <summary>Puts one rung back as the project has it.</summary>
    public RelayParameterCommand RestoreRungCommand { get; private set; } = null!;

    /// <summary>Ctrl+H: one tag in the place of another.</summary>
    public ReplaceTagViewModel ReplaceTag { get; private set; } = null!;

    /// <summary>Opens the replace box, with what was typed on a rung kept first so that it is looked through too.</summary>
    public void OpenReplace(string? operand)
    {
        KeepRungEdit();
        if (!CanEditHere)
        {
            LogicMessage = _routine is null ? null
                : _routine.IsLadder ? "This version cannot be changed. Untick Show original to replace a tag." : "Only ladder rungs can be changed here.";
            return;
        }

        ReplaceTag.Open(operand ?? (References.Operand is { Length: > 0 } followed ? followed : null));
    }

    private void Replace(string from, string to, IReadOnlyList<ReplaceRowViewModel> rows)
    {
        if (!CanEditHere || _routine is not { Routine: var routine })
        {
            return;
        }

        int done = 0;
        string what = rows.Count == 1 ? $"rung {Text(rows[0].Index)}" : $"{Text(rows.Count)} rungs";
        Develop.EditRungs(routine, $"Replaced {from} with {to} on {what} of {routine.QualifiedName}", rungs =>
        {
            // Only a rung that still says what was shown.
            foreach (ReplaceRowViewModel row in rows.Where(r => r.Index < rungs.Count && rungs[r.Index].Text == r.Before))
            {
                rungs[row.Index].Text = row.After;
                done++;
            }
        });
        ShowDraftRung(rows[0].Index);
        LogicMessage = $"Replaced {from} with {to} on {Text(done)} rung{(done == 1 ? string.Empty : "s")}. It is one step in Develop > History, where it can be taken back.";
    }

    private void BuildRungEditCommands()
    {
        ReplaceTag = new ReplaceTagViewModel(
            () => _routine is { } shown && CanEditHere ? [.. shown.Lines.Select((l, i) => (Line: l, Row: i)).Where(l => l.Line is { IsRemoved: false, RungText: not null })
                .Select(l => (shown.IsEdited ? l.Line.Location : l.Row, l.Line.RungText!))] : [],
            () => CanEditHere ? Develop.ScopeOf(_routine!.Routine) : null,
            () => SelectedLine is { IsRemoved: false } line ? IndexOf(line) : null,
            (typed, caret) => _routine is { Routine: var routine } ? RungCompletion.ForTag(typed, caret, Develop.ScopeOf(routine), _logic?.Points, DescriptionOf) : CompletionList.None,
            Replace);
        EditHereCommand = new RelayParameterCommand(o => EditHere(LineOf(o)), o => CanChange(LineOf(o)));
        InsertAboveCommand = new RelayParameterCommand(o => InsertHere(LineOf(o), 0), o => CanChange(LineOf(o)));
        InsertBelowCommand = new RelayParameterCommand(o => InsertHere(LineOf(o), 1), o => CanChange(LineOf(o)));
        DeleteRungCommand = new RelayParameterCommand(o => DeleteRung(LineOf(o)), o => CanChange(LineOf(o)));
        ToggleHeldFalseCommand = new RelayParameterCommand(o => ToggleHeldFalse(LineOf(o)), o => CanChange(LineOf(o)));
        RestoreRungCommand = new RelayParameterCommand(o => RestoreRung(LineOf(o)), o => CanEditHere && LineOf(o) is { Change.Length: > 0 });
    }

    private void NotifyRungEditCommands()
    {
        foreach (RelayParameterCommand c in new[] { EditHereCommand, InsertAboveCommand, InsertBelowCommand, DeleteRungCommand, ToggleHeldFalseCommand, RestoreRungCommand })
        {
            c.NotifyCanExecuteChanged();
        }
    }

    private LogicLineViewModel? LineOf(object? o) => o as LogicLineViewModel ?? SelectedLine;

    /// <summary>
    /// The routine on screen can be changed rung by rung: ladder with its source, in a program or an
    /// AOI's Logic - and the version shown is the one an edit would change.
    /// </summary>
    public bool CanEditHere =>
        _routine is { IsLadder: true } rv
        && (!rv.Routine.OwnerIsAoi || Same(rv.Routine.Name, "Logic"))
        && (rv.IsEdited || Develop.EditOf(rv.Routine) is null);

    public bool CanChange(LogicLineViewModel? line) => CanEditHere && line is { IsRemoved: false };

    /// <summary>
    /// A rung's place in the draft. While a routine is not being edited that is its row, not its
    /// number: a rung selection exported on its own starts at the number it had.
    /// </summary>
    private int IndexOf(LogicLineViewModel line) =>
        _routine!.IsEdited ? line.Location : _routine.Lines.ToList().IndexOf(line);

    private void EditHere(LogicLineViewModel? line)
    {
        if (line is not null && CanChange(line) && line.Edit is null)
        {
            Begin(line, IndexOf(line), isNew: false, line.RungText ?? string.Empty, line.Comment);
        }
    }

    private void InsertHere(LogicLineViewModel? line, int after)
    {
        if (line is not null && CanChange(line))
        {
            Begin(line, IndexOf(line) + after, isNew: true, string.Empty, string.Empty);
        }
    }

    /// <summary>Opens the Logic tab's paste: a new rung with <paramref name="text"/> already in it, to look at before it is kept.</summary>
    public void PasteBelow(LogicLineViewModel line, string text)
    {
        if (CanChange(line) && !string.IsNullOrWhiteSpace(text))
        {
            InsertHere(line, 1);
            if (_rungEdit is { } edit)
            {
                edit.Text = text.Trim();
            }
        }
    }

    private void Begin(LogicLineViewModel line, int index, bool isNew, string text, string comment)
    {
        _rungEdit?.FinishTypingOrDrop();
        if (_rungEdit is { IsDirty: true })
        {
            // Keeping the one that is open redraws the routine, so the line has to be found again.
            int moved = _rungEdit is { IsNew: true } open && open.Index <= IndexOf(line) ? 1 : 0;
            int at = IndexOf(line) + moved;
            KeepRungEdit();
            index += moved;
            if (_routine?.Lines.FirstOrDefault(l => !l.IsRemoved && IndexOf(l) == at) is not { } again)
            {
                return;
            }

            line = again;
        }
        else
        {
            CancelRungEdit();
        }

        SelectLine(line);
        RoutineInfo routine = _routine!.Routine;
        var edit = new RungEditViewModel(index, isNew, text, comment, () => Develop.ScopeOf(routine), Develop.Shapes, KeepRungEditAndShow, CancelRungEdit,
            (typed, caret) => RungCompletion.At(typed, caret, Develop.ScopeOf(routine), _logic?.Points, DescriptionOf))
        {
            Describe = DescribeOperand,
            Descriptions = Descriptions,
        };
        Develop.TextLikeLastTime(edit);
        RungEdit = edit;
        _editRoutine = routine;
        _editAnchor = IndexOf(line);
        line.Edit = edit;
    }

    private RoutineInfo? _editRoutine;
    private int _editAnchor;

    public void CancelRungEdit()
    {
        foreach (LogicLineViewModel line in _routine?.Lines ?? [])
        {
            line.Edit = null;
        }

        RungEdit = null;
        _editRoutine = null;
    }

    /// <summary>
    /// Keeps what was typed, as a draft. Also what happens when the person goes somewhere else with
    /// a rung half typed: it is a revision that can be undone, where dropping it could not.
    /// </summary>
    public void KeepRungEdit() => Keep();

    private void KeepRungEditAndShow()
    {
        if (Keep() is { } index)
        {
            ShowDraftRung(index);
        }
    }

    private int? Keep()
    {
        if (_rungEdit is not { } edit || _editRoutine is not { } routine)
        {
            return null;
        }

        edit.FinishTypingOrDrop();
        CancelRungEdit();
        if (!edit.IsDirty)
        {
            return edit.IsNew ? null : edit.Index;
        }

        int index = edit.Index;
        RungDraft kept = edit.ToDraft();
        Develop.EditRungs(routine, $"{(edit.IsNew ? "Added" : "Edited")} rung {Text(index)} of {routine.QualifiedName}", rungs =>
        {
            index = Math.Clamp(index, 0, rungs.Count);
            if (!edit.IsNew)
            {
                // Claude or the Develop tab may have changed the routine meanwhile. The rung is
                // found by what it said; when it is gone, what was typed goes in as a new rung
                // rather than over one it was never about.
                int at = index < rungs.Count && rungs[index].Text == edit.OriginalText ? index : rungs.FindIndex(r => r.Text == edit.OriginalText);
                if (at >= 0)
                {
                    rungs[index = at] = kept;
                    return;
                }
            }

            rungs.Insert(index, kept);
        });
        return index;
    }

    /// <summary>The routine was drawn again under an open edit: put the edit back on its rung.</summary>
    private void ReattachRungEdit()
    {
        if (_rungEdit is { } edit && _routine is { } shown && ReferenceEquals(_editRoutine, shown.Routine))
        {
            // By what the rung says first: something put in above it has moved it.
            List<LogicLineViewModel> lines = [.. shown.Lines.Where(l => !l.IsRemoved)];
            LogicLineViewModel? line = (edit.IsNew ? null : lines
                    .Where(l => l.RungText == edit.OriginalText)
                    .MinBy(l => Math.Abs(IndexOf(l) - _editAnchor)))
                ?? lines.FirstOrDefault(l => IndexOf(l) == _editAnchor)
                ?? lines.LastOrDefault();
            if (line is not null)
            {
                line.Edit = edit;
            }
        }
    }

    private void DeleteRung(LogicLineViewModel? line)
    {
        if (line is not null && CanChange(line))
        {
            Change(line, "Deleted", (rungs, i) => rungs.RemoveAt(i));
        }
    }

    private void ToggleHeldFalse(LogicLineViewModel? line)
    {
        if (line is { RungText: { } text } && CanChange(line))
        {
            Change(line, Core.Logic.RungEdit.IsHeldFalse(text) ? "Took the AFI off" : "Held false (AFI)",
                (rungs, i) => rungs[i].Text = Core.Logic.RungEdit.ToggleHeldFalse(rungs[i].Text));
        }
    }

    /// <summary>Swaps an instruction for another that takes the same operand - XIC for XIO.</summary>
    public void ChangeInstruction(LogicLineViewModel line, Instruction instruction, string mnemonic)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        if (line is { RungText: { } text } && CanChange(line) && Core.Logic.RungEdit.WithMnemonic(text, instruction, mnemonic) is { } changed)
        {
            Change(line, $"{instruction.Mnemonic} to {mnemonic}", (rungs, i) => rungs[i].Text = changed);
        }
    }

    private void RestoreRung(LogicLineViewModel? line)
    {
        if (line is not { Change.Length: > 0 } || !CanEditHere)
        {
            return;
        }

        KeepRungEdit();
        RoutineViewModel shown = _routine!;
        if (!shown.Lines.Contains(line) || shown.Routine.Rungs.ElementAtOrDefault(line.ProjectLocation) is not { } original && line.ProjectLocation >= 0)
        {
            return;
        }

        RungInfo? was = line.ProjectLocation >= 0 ? shown.Routine.Rungs[line.ProjectLocation] : null;
        int row = shown.Lines.ToList().IndexOf(line);
        int next = shown.Lines.Skip(row).FirstOrDefault(l => !l.IsRemoved)?.Location ?? int.MaxValue;
        int index = line.IsRemoved ? next : line.Location;
        Develop.EditRungs(shown.Routine, $"Put back rung {Text(was?.Number ?? index)} of {shown.Title}", rungs =>
        {
            index = Math.Clamp(index, 0, rungs.Count);
            if (was is null)
            {
                rungs.RemoveAt(index);
            }
            else if (line.IsRemoved)
            {
                rungs.Insert(index, new RungDraft(was.Text, was.Comment));
            }
            else
            {
                rungs[index] = new RungDraft(was.Text, was.Comment);
            }
        });
        ShowDraftRung(index);
    }

    private void Change(LogicLineViewModel line, string what, Action<List<RungDraft>, int> change)
    {
        // An open edit is kept first; when that moved the rungs, this one is found by its text.
        string? text = line.RungText;
        int index = IndexOf(line);
        KeepRungEdit();
        RoutineInfo routine = _routine!.Routine;
        Develop.EditRungs(routine, $"{what}: rung {Text(index)} of {routine.QualifiedName}", rungs =>
        {
            if (index >= rungs.Count || rungs[index].Text != text)
            {
                index = rungs.FindIndex(r => r.Text == text);
            }

            if (index >= 0)
            {
                change(rungs, index);
            }
        });
        ShowDraftRung(Math.Max(index, 0));
        LogicMessage = $"{what}: rung {Text(index)}. Right-click the rung to put it back, or see Develop > History.";
    }

    /// <summary>Marks and scrolls to a rung of the draft on screen, by its place there.</summary>
    private void ShowDraftRung(int index)
    {
        if (_routine is not { } shown || shown.Lines.Count == 0)
        {
            return;
        }

        LogicLineViewModel line = shown.Lines.FirstOrDefault(l => !l.IsRemoved && IndexOf(l) == index) ?? shown.Lines[^1];
        SelectLine(line);
        LineFocusRequested?.Invoke(this, shown.Lines.ToList().IndexOf(line));
    }

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
}
