using System.Collections.ObjectModel;
using FastFind.App.Services;
using FastFind.Core.Api;

namespace FastFind.App.ViewModels;

/// <summary>One side of the window: a strip of tabs, one of which is showing.</summary>
public sealed class PaneViewModel : ObservableObject
{
    private readonly IIndexService _index;
    private readonly Stack<SmartFolder> _closed = new();
    private FileTabViewModel? _selectedTab;
    private bool _isActive;

    public MainViewModel Main { get; }
    public string Name { get; }
    public ObservableCollection<FileTabViewModel> Tabs { get; } = new();

    public RelayCommand NewTabCommand { get; }
    public RelayCommand CloseTabCommand { get; }

    public PaneViewModel(MainViewModel main, IIndexService index, string name)
    {
        Main = main;
        _index = index;
        Name = name;
        NewTabCommand = new RelayCommand(() => AddTab(SelectedTab?.Location ?? ""));
        CloseTabCommand = new RelayCommand(p => CloseTab(p as FileTabViewModel ?? SelectedTab));
    }

    public FileTabViewModel? SelectedTab
    {
        get => _selectedTab;
        set
        {
            var previous = _selectedTab;
            if (!Set(ref _selectedTab, value)) return;
            if (previous != null) previous.IsSelectedTab = false;
            if (value != null)
            {
                value.Start();
                value.IsSelectedTab = true;
            }
        }
    }

    /// <summary>True for the pane that keyboard commands and the sidebar act on.</summary>
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    public FileTabViewModel AddTab(string location = "", string query = "", bool recursive = false, bool select = true, string? selectName = null)
    {
        var tab = new FileTabViewModel(_index, location, query, recursive) { PendingSelectName = selectName };
        int at = SelectedTab != null ? Tabs.IndexOf(SelectedTab) + 1 : Tabs.Count;
        Tabs.Insert(Math.Clamp(at, 0, Tabs.Count), tab);
        if (select || SelectedTab == null) SelectedTab = tab;
        return tab;
    }

    public void CloseTab(FileTabViewModel? tab)
    {
        if (tab == null) return;
        int i = Tabs.IndexOf(tab);
        if (i < 0) return;
        _closed.Push(tab.CaptureSmartFolder(tab.Title));
        if (Tabs.Count == 1 && ReferenceEquals(this, Main.Right))
        {
            Main.IsDualPane = false;
            SelectedTab = null;
            Tabs.Remove(tab);
        }
        else Release(tab);
        tab.Dispose();
    }

    /// <summary>
    /// Takes a tab out of this pane without closing it, so it can be put in the other one. The tab next to it is shown
    /// in its place.
    /// </summary>
    internal void Release(FileTabViewModel tab)
    {
        int i = Tabs.IndexOf(tab);
        if (i < 0) return;
        // Never leave a pane without a tab: when the last one goes, the home folder takes its place.
        if (Tabs.Count == 1) AddTab(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), select: false);
        Tabs.Remove(tab);
        if (ReferenceEquals(SelectedTab, tab) || SelectedTab == null) SelectedTab = Tabs[Math.Clamp(i, 0, Tabs.Count - 1)];
    }

    /// <summary>Takes in a tab that has come from the other pane and shows it.</summary>
    /// <param name="index">Where in the strip it goes; null puts it at the end.</param>
    internal void Adopt(FileTabViewModel tab, int? index = null)
    {
        Tabs.Insert(Math.Clamp(index ?? Tabs.Count, 0, Tabs.Count), tab);
        SelectedTab = tab;
    }

    /// <summary>Moves a tab to another position in this pane's strip. Whichever tab was showing stays on show.</summary>
    public void MoveTab(FileTabViewModel tab, int index)
    {
        int from = Tabs.IndexOf(tab);
        if (from < 0) return;
        index = Math.Clamp(index, 0, Tabs.Count - 1);
        if (index == from) return;
        var showing = SelectedTab;
        Tabs.Move(from, index);
        SelectedTab = showing;
    }

    /// <summary>Brings back the most recently closed tab (Ctrl+Shift+T).</summary>
    public void ReopenClosedTab()
    {
        if (ReferenceEquals(this, Main.Left) && !Main.IsDualPane && Main.Right.Tabs.Count == 0 && Main.Right._closed.Count > 0)
        {
            Main.Right.ReopenClosedTab();
            return;
        }
        if (_closed.Count == 0) return;
        OpenSaved(_closed.Pop());
        if (ReferenceEquals(this, Main.Right)) Main.IsDualPane = true;
    }

    public void OpenSaved(SmartFolder saved)
    {
        var state = saved.Tab;
        var tab = AddTab(state.Location, state.Query, state.Recursive, select: false);
        tab.ApplySmartFolder(saved);
        tab.IsLocked = state.Locked;
        SelectedTab = tab;
    }

    public void SelectRelative(int delta)
    {
        if (Tabs.Count < 2 || SelectedTab == null) return;
        int i = Tabs.IndexOf(SelectedTab);
        SelectedTab = Tabs[((i + delta) % Tabs.Count + Tabs.Count) % Tabs.Count];
    }

    /// <summary>Switches to the tab that searches everywhere, creating it if this pane does not have one.</summary>
    public FileTabViewModel ShowEverywhere()
    {
        var tab = Tabs.FirstOrDefault(t => t.IsEverywhere);
        if (tab == null) return AddTab("");
        SelectedTab = tab;
        return tab;
    }

    public void Restore(IReadOnlyList<TabState> tabs, int selected, string fallbackLocation)
    {
        // Added directly (not via AddTab) so the saved order is kept and only the selected tab loads its folder.
        foreach (var t in tabs) Tabs.Add(new FileTabViewModel(_index, t.Location, t.Query, t.Recursive) { IsLocked = t.Locked, ShowTiles = t.Tiles, ThumbnailPixels = t.ThumbnailPixels });
        if (Tabs.Count == 0) Tabs.Add(new FileTabViewModel(_index, fallbackLocation));
        SelectedTab = Tabs[Math.Clamp(selected, 0, Tabs.Count - 1)];
    }
}
