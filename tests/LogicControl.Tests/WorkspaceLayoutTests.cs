using LogicControl.App.ViewModels;
using LogicControl.App.ViewModels.Assistant;
using Xunit;

namespace LogicControl.Tests;

/// <summary>Maximizing one pane of the workspace, and getting the layout back.</summary>
public class WorkspaceLayoutTests
{
    // The API back end, so opening the panel does not go looking for Claude Code.
    private static MainViewModel Main() => new(backend: AssistantBackend.ApiKey);

    [Fact]
    public void APaneMaximizesAndTheSameToggleRestores()
    {
        MainViewModel main = Main();
        Assert.False(main.IsPaneMaximized);

        main.ToggleMaximized(WorkspacePane.Tabs);
        Assert.Equal(WorkspacePane.Tabs, main.MaximizedPane);
        Assert.True(main.IsPaneMaximized);

        main.ToggleMaximized(WorkspacePane.Tabs);
        Assert.Equal(WorkspacePane.None, main.MaximizedPane);
        Assert.False(main.IsPaneMaximized);
    }

    [Fact]
    public void MaximizingAnotherPaneMovesTheMaximize()
    {
        MainViewModel main = Main();
        main.Assistant.IsOpen = true;
        main.ToggleMaximized(WorkspacePane.Tabs);

        main.ToggleMaximized(WorkspacePane.Assistant);

        Assert.Equal(WorkspacePane.Assistant, main.MaximizedPane);
    }

    [Fact]
    public void MaximizingAHiddenPaneShowsItFirst()
    {
        MainViewModel main = Main();
        main.ShowNavigator = false;
        Assert.False(main.Assistant.IsOpen);

        main.ToggleMaximized(WorkspacePane.Organizer);
        Assert.True(main.ShowNavigator);
        Assert.Equal(WorkspacePane.Organizer, main.MaximizedPane);

        main.ToggleMaximized(WorkspacePane.Assistant);
        Assert.True(main.Assistant.IsOpen);
        Assert.Equal(WorkspacePane.Assistant, main.MaximizedPane);
    }

    [Fact]
    public void ShowingOrHidingAPaneRestoresTheLayout()
    {
        MainViewModel main = Main();

        // Ctrl+Shift+A with the tabs maximized: the user wants to see the chat.
        main.ToggleMaximized(WorkspacePane.Tabs);
        main.Assistant.IsOpen = true;
        Assert.Equal(WorkspacePane.None, main.MaximizedPane);

        // Closing the maximized chat leaves nothing maximized.
        main.ToggleMaximized(WorkspacePane.Assistant);
        main.Assistant.IsOpen = false;
        Assert.Equal(WorkspacePane.None, main.MaximizedPane);

        // Hiding the organizer while the tabs fill the window would otherwise change nothing visible.
        main.ToggleMaximized(WorkspacePane.Tabs);
        main.ShowNavigator = false;
        Assert.Equal(WorkspacePane.None, main.MaximizedPane);
    }

    [Fact]
    public void IsPaneMaximizedIsAnnounced()
    {
        MainViewModel main = Main();
        var changed = new List<string?>();
        main.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        main.ToggleMaximized(WorkspacePane.Tabs);

        Assert.Contains(nameof(MainViewModel.MaximizedPane), changed);
        Assert.Contains(nameof(MainViewModel.IsPaneMaximized), changed);
    }
}
