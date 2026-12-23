using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LogicControl.App.ViewModels;
using LogicControl.App.ViewModels.Develop;
using LogicControl.Core.Logic;

namespace LogicControl.App.Views;

/// <summary>
/// Editing a rung on its drawing: what clicks and keys on the ladder ask of the
/// <see cref="RungEditViewModel"/>, and the box that opens over the operand being typed.
/// </summary>
public partial class MainWindow
{
    private static RungEditViewModel? EditOf(object sender) => (sender as FrameworkElement)?.DataContext as RungEditViewModel;

    private void OnRungLadderLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is LadderRungView ladder && EditOf(ladder) is { CanEditLadder: true })
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                (VisualParentOf<Border>(ladder) ?? (FrameworkElement)ladder).BringIntoView();

                // Not away from an operand that is already being typed, nor from the comment that was clicked in the Develop tab.
                if (EditOf(ladder) is { Typing: null } edit && !(edit.IsLive && Keyboard.FocusedElement is TextBox))
                {
                    ladder.Focus();
                }
            });
        }
    }

    private void OnRungLadderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not LadderRungView ladder || EditOf(ladder) is not { } edit)
        {
            return;
        }

        // What was being typed goes in first and may move everything, so the click is read after it.
        edit.FinishTypingOrDrop();
        ladder.Focus();
        ladder.UpdateLayout();
        e.Handled = true;
        if (ladder.Pick(e.GetPosition(ladder)) is not { } picked)
        {
            return;
        }

        bool inside = picked.Start >= edit.Selection.Start && picked.End <= edit.Selection.End;
        if (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            edit.SelectTo(picked);
        }
        else if (e.ChangedButton == MouseButton.Left || !inside)
        {
            // A right-click on several that are picked is about all of them.
            edit.Select(picked);
        }

        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            edit.Type();
        }
    }

    private void OnRungLadderKey(object sender, KeyEventArgs e)
    {
        if (sender is not LadderRungView ladder || EditOf(ladder) is not { } edit)
        {
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;
        bool plain = modifiers == ModifierKeys.None;
        bool shift = modifiers == ModifierKeys.Shift;
        Action? run = e.Key switch
        {
            Key.Left when plain || shift => () => edit.Move(ladder.Diagram, LadderStep.Left, shift),
            Key.Right when plain || shift => () => edit.Move(ladder.Diagram, LadderStep.Right, shift),
            Key.Up when plain => () => edit.Move(ladder.Diagram, LadderStep.Up, extend: false),
            Key.Down when plain => () => edit.Move(ladder.Diagram, LadderStep.Down, extend: false),
            Key.Delete when plain => () => edit.Delete(back: false),
            Key.Back when plain => () => edit.Delete(back: true),
            Key.Enter or Key.F2 when plain => () => edit.Type(),
            Key.Insert when plain => () => edit.TypeInstruction(),
            Key.B when modifiers == ModifierKeys.Control => () => RunIfAble(edit.BranchCommand),
            Key.Z when modifiers == ModifierKeys.Control => () => RunIfAble(edit.UndoCommand),
            Key.Y when modifiers == ModifierKeys.Control => () => RunIfAble(edit.RedoCommand),
            Key.C when modifiers == ModifierKeys.Control => () => CopyPicked(edit),
            Key.X when modifiers == ModifierKeys.Control => () => CutPicked(edit),
            Key.V when modifiers == ModifierKeys.Control => () => edit.Paste(Pasted()),
            _ => null,
        };

        if (run is not null)
        {
            run();
            e.Handled = true;
        }
    }

    /// <summary>A name started on the ladder: over the operand that is picked, or a new instruction in the gap.</summary>
    private void OnRungLadderTyped(object sender, TextCompositionEventArgs e)
    {
        if (EditOf(sender) is { } edit && e.Text is { Length: > 0 } typed && !char.IsControl(typed[0]) && !char.IsWhiteSpace(typed[0]))
        {
            edit.Type(typed);
            e.Handled = true;
        }
    }

    private static void CopyPicked(RungEditViewModel edit)
    {
        if (edit.Copy() is { } logic)
        {
            Copy(logic);
        }
    }

    private static void CutPicked(RungEditViewModel edit)
    {
        if (edit.Copy() is { } logic)
        {
            Copy(logic);
            edit.Delete(back: false);
        }
    }

    private void OnRungLadderRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not LadderRungView ladder || EditOf(ladder) is not { } edit)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = ladder };
        if (edit.Picked is { } instruction)
        {
            if (instruction.Operands.Count > 0)
            {
                Add(menu, "Change the tag", () => edit.Type(), "Enter");
            }

            foreach (string other in RungEdit.Alternatives(instruction.Mnemonic))
            {
                Add(menu, $"Change {instruction.Mnemonic} to {other}", () => edit.ChangeTo(other));
            }

            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }
        }

        Add(menu, "Add an instruction here...", () => edit.TypeInstruction(), "Ins");
        Add(menu, edit.Selection.IsSpot ? "Add a branch" : "Branch around it", () => RunIfAble(edit.BranchCommand), "Ctrl+B");
        Add(menu, "Add a leg to the branch", () => RunIfAble(edit.AddLegCommand), null, edit.AddLegCommand.CanExecute(null));
        menu.Items.Add(new Separator());
        Add(menu, "Cut", () => CutPicked(edit), "Ctrl+X", !edit.Selection.IsSpot);
        Add(menu, "Copy", () => CopyPicked(edit), "Ctrl+C", !edit.Selection.IsSpot);
        Add(menu, "Paste", () => edit.Paste(Pasted()), "Ctrl+V", Pasted().Contains('(', StringComparison.Ordinal));
        Add(menu, "Delete", () => edit.Delete(back: false), "Del");
        menu.IsOpen = true;
        e.Handled = true;
    }

    // ------------------------------------------------------------------ the box over an operand

    /// <summary>The ladder a typing box lies over: they share a grid.</summary>
    private static LadderRungView? LadderUnder(TextBox box) =>
        ((box.Parent as Canvas)?.Parent as Grid)?.Children.OfType<LadderRungView>().FirstOrDefault();

    /// <summary>The rung a typing box is on, on whichever tab.</summary>
    private static RungEditViewModel? EditAround(TextBox box) => LadderUnder(box)?.DataContext as RungEditViewModel;

    /// <summary>A click on a rung that is not selected yet selects it, with what was clicked picked on it.</summary>
    private void OnDraftRungMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is LadderRungView { DataContext: RungEditorViewModel rung } ladder && VisualParentOf<ListBox>(ladder)?.DataContext is RungListViewModel list)
        {
            LadderSelection? picked = ladder.Pick(e.GetPosition(ladder));
            list.Selected = rung;
            if (picked is { } at)
            {
                rung.Edit?.Select(at);
            }
        }
    }

    /// <summary>Another operand is being typed, or none: the box goes there with the keyboard, or gives it back to the ladder.</summary>
    private void OnTypingChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        if (e.NewValue is not LadderTypingViewModel typing)
        {
            // Nowhere in particular counts too: the ladder's keys must work after a name is picked with the mouse.
            bool had = box.IsKeyboardFocusWithin || Keyboard.FocusedElement is null or Window;
            box.Visibility = Visibility.Collapsed;
            if (had)
            {
                LadderUnder(box)?.Focus();
            }

            return;
        }

        // Once the ladder has been laid out with the change that led here.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!ReferenceEquals(box.DataContext, typing) || LadderUnder(box) is not { } ladder)
            {
                return;
            }

            ladder.UpdateLayout();
            Rect at = ladder.TypingRect(typing.At);
            box.Width = Math.Max(200, at.Width + 40);
            Canvas.SetLeft(box, Math.Clamp(at.X + at.Width / 2 - box.Width / 2, 0, Math.Max(0, ladder.ActualWidth - box.Width)));
            Canvas.SetTop(box, Math.Max(0, at.Y + (at.Height - box.Height) / 2));
            box.Visibility = Visibility.Visible;
            box.UpdateLayout();
            box.BringIntoView();
            box.Focus();
            if (typing.IsTouched)
            {
                box.CaretIndex = box.Text.Length;
                LookUnder(box, asked: false);
            }
            else
            {
                box.SelectAll();
                if (typing.IsInstruction)
                {
                    LookUnder(box, asked: true);
                }
            }
        });
    }

    private void OnTypingKey(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || EditAround(box) is not { Typing: not null } edit)
        {
            return;
        }

        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            // Not kept with a mistake dropped from it: the message says what is wrong.
            if (edit.FinishTyping(TypingEnd.Stay) && edit.KeepCommand.CanExecute(null))
            {
                edit.KeepCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        OnCompletionKey(sender, e);
        if (e.Handled)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                edit.FinishTyping(TypingEnd.Enter);
                e.Handled = true;
                break;
            case Key.Tab:
                edit.FinishTyping(Keyboard.Modifiers == ModifierKeys.Shift ? TypingEnd.Previous : TypingEnd.Next);
                e.Handled = true;
                break;
            case Key.Delete or Key.Back when Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat:
                e.Handled = edit.DeleteTyped(back: e.Key == Key.Back);
                break;
            case Key.Escape:
                edit.CancelTyping();
                e.Handled = true;
                break;
            default:
                break;
        }
    }

    /// <summary>Going elsewhere in the window keeps what was typed. Another program, or the box's own menu, leaves it open.</summary>
    private void OnTypingLeft(object sender, KeyboardFocusChangedEventArgs e)
    {
        CompletionOf(sender)?.Close();
        if (e.NewFocus is not (null or System.Windows.Controls.ContextMenu or MenuItem) && sender is TextBox { DataContext: LadderTypingViewModel typing }
            && EditAround((TextBox)sender) is { } edit && ReferenceEquals(edit.Typing, typing))
        {
            edit.FinishTypingOrDrop();
        }
    }

    // ------------------------------------------------------------------ the text

    /// <summary>The text opens with the caret on what is picked on the ladder.</summary>
    private void OnRungTextShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox { IsLoaded: true } box && EditOf(box) is { } edit)
        {
            LadderSelection picked = edit.Selection;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                box.Focus();
                int start = Math.Min(picked.Start, box.Text.Length);
                box.Select(start, Math.Clamp(picked.End - start, 0, box.Text.Length - start));
            });
        }
    }

    /// <summary>The buttons act where the caret is.</summary>
    private void OnRungTextCaret(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { IsKeyboardFocused: true, SelectionLength: 0 } box && EditOf(box) is { } edit && box.Text == edit.Text)
        {
            edit.SelectAtCaret(box.CaretIndex);
        }
    }
}
