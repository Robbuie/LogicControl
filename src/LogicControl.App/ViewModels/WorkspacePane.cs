namespace LogicControl.App.ViewModels;

/// <summary>
/// The three cards of the workspace. One of them can be maximized to the whole workspace
/// (<see cref="MainViewModel.MaximizedPane"/>); <see cref="None"/> is the normal layout.
/// </summary>
public enum WorkspacePane
{
    None,
    Organizer,
    Tabs,
    Assistant,
}
