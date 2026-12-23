using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using LogicControl.App.ViewModels;
using LogicControl.Core.Authoring;

namespace LogicControl.App.Views;

/// <summary>
/// The list of names under a box where logic is typed. A box that has one carries its Popup in Tag,
/// and the popup's DataContext is the <see cref="CompletionViewModel"/>.
/// </summary>
public partial class MainWindow
{
    /// <summary>The box the open list belongs to.</summary>
    private TextBox? _completing;

    /// <summary>A name was just put in: that change of the text is no reason to open the list again.</summary>
    private bool _completed;

    private static CompletionViewModel? CompletionOf(object? box) => ((box as TextBox)?.Tag as Popup)?.DataContext as CompletionViewModel;

    private void OnCompletionText(object sender, TextChangedEventArgs e)
    {
        // Once the caret has caught up with the text.
        if (sender is TextBox { IsKeyboardFocused: true } box)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_completed)
                {
                    _completed = false;
                }
                else if (box.IsKeyboardFocused)
                {
                    LookUnder(box, asked: false);
                }
            });
        }
    }

    private void LookUnder(TextBox box, bool asked)
    {
        if (CompletionOf(box) is not { } list || (!asked && box.DataContext is LadderTypingViewModel { IsTouched: false }))
        {
            return;
        }

        _completing = box;
        list.Look(box.Text, box.CaretIndex, asked);
        if (list.IsOpen && box.Tag is Popup popup)
        {
            Rect at = box.GetRectFromCharacterIndex(Math.Min(list.Start, box.Text.Length));
            if (!at.IsEmpty)
            {
                popup.PlacementRectangle = at;
            }
        }
    }

    private void OnCompletionKey(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || CompletionOf(box) is not { } list)
        {
            return;
        }

        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            LookUnder(box, asked: true);
            e.Handled = true;
            return;
        }

        if (!list.IsOpen)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down or Key.Up:
                list.Step(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;
            case Key.PageDown or Key.PageUp:
                list.Step(e.Key == Key.PageDown ? 8 : -8);
                e.Handled = true;
                break;
            case Key.Enter or Key.Tab when Keyboard.Modifiers == ModifierKeys.None:
                PutIn(box, list);
                e.Handled = true;
                break;
            case Key.Escape:
                list.Close();
                e.Handled = true;
                break;
            case Key.Left or Key.Right or Key.Home or Key.End or Key.Enter or Key.Tab:
                list.Close();
                break;
            default:
                break;
        }
    }

    private void OnCompletionLeft(object sender, RoutedEventArgs e) => CompletionOf(sender)?.Close();

    private void OnCompletionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: { } item } list)
        {
            list.ScrollIntoView(item);
        }
    }

    /// <summary>On the way down, and handled, so that the box keeps the keyboard.</summary>
    private void OnCompletionPick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox list && e.OriginalSource is DependencyObject at
            && ItemsControl.ContainerFromElement(list, at) is ListBoxItem { DataContext: CompletionItem item }
            && _completing is { } box && CompletionOf(box) is { } completion)
        {
            completion.Selected = item;
            PutIn(box, completion);
            e.Handled = true;
        }
    }

    private void PutIn(TextBox box, CompletionViewModel list)
    {
        list.Close();
        if (list.Selected is not { } item || list.Start + list.Length > box.Text.Length)
        {
            return;
        }

        // Through the selection rather than the text, so that Ctrl+Z takes it out again.
        string before = box.Text;
        box.Select(list.Start, list.Length);
        _completed = true;
        box.SelectedText = item.Text;
        box.Select(list.Start + item.Text.Length - item.CaretBack, 0);
        _completed = box.Text != before;
        if (item.IsWhole && box.DataContext is LadderTypingViewModel)
        {
            EditAround(box)?.FinishTyping(TypingEnd.Enter);
        }
    }

    // ------------------------------------------------------------------ replace a tag

    private void OnReplaceTag(object sender, RoutedEventArgs e) => ShowReplace(null);

    private void ShowReplace(string? operand)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        vm.OpenReplace(operand);
        if (vm.ReplaceTag.IsOpen)
        {
            TextBox box = vm.ReplaceTag.From.Length == 0 ? ReplaceFromBox : ReplaceToBox;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                box.Focus();
                box.SelectAll();
            });
        }
    }
}
