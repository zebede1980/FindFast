using System.Windows;
using FastFind.App.Services;
using FastFind.App.ViewModels;
using FastFind.App.Views;

namespace FastFind.App;

public partial class MainWindow
{
    internal void SaveCollections()
    {
        App.Settings.Save();
        ViewModel.RefreshSidebar();
    }

    internal void EditCollection(FileCollection? existing = null, IEnumerable<string>? paths = null)
    {
        var collections = App.Settings.Collections;
        var prompt = new PromptWindow(existing == null ? "New collection" : "Rename collection", "Collection name",
            existing?.Name ?? "", "Save", text => text.Length == 0 ? "Enter a name." :
            collections.Any(c => c != existing && c.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) ?
            "That collection already exists." : null) { Owner = this };
        if (prompt.ShowDialog() != true) return;
        var collection = existing ?? new FileCollection();
        collection.Name = prompt.Value;
        if (paths != null) collection.Add(paths);
        if (existing == null) collections.Add(collection);
        SaveCollections();
    }

    private void ShowPalette()
    {
        var commands = new List<JumpWindow.Target>();
        void Add(string name, string detail, Action run) => commands.Add(new("\uE756", name, detail, run));
        Add("Quick Look", "Space · Preview selected item", () => ActiveView?.QuickLook());
        Add("Jump to folder", "Ctrl+P", ShowJump);
        Add("New tab", "Ctrl+T", () => ViewModel.ActivePane.NewTabCommand.Execute(null));
        Add("Reopen closed tab", "Ctrl+Shift+T", () => ViewModel.ActivePane.ReopenClosedTab());
        Add("Toggle second pane", @"Ctrl+\", () => ViewModel.IsDualPane = !ViewModel.IsDualPane);
        Add("Toggle preview pane", "Alt+P", () => ViewModel.PreviewVisible = !ViewModel.PreviewVisible);
        Add("Toggle sidebar", "Ctrl+B", () => ViewModel.SidebarVisible = !ViewModel.SidebarVisible);
        Add("Settings and index status", "Preferences", ShowSettings);
        Add("Help and shortcuts", "F1", ShowHelp);
        if (ViewModel.ActiveTab is { } tab)
        {
            Add("Toggle thumbnails", "View", () => tab.ShowTiles = !tab.ShowTiles);
            foreach (int px in new[] { 72, 112, 160, 224 })
                Add($"Thumbnail size · {px} px", "View", () => ActiveView?.SetThumbnailSize(px));
            if (!tab.IsEverywhere)
            {
                Add("Disk usage and history", "Ctrl+U", () => UsageWindow.ShowFor(tab.Location));
                Add("Find duplicate files", "Ctrl+Shift+D", () => DuplicatesWindow.ShowFor(tab.Location));
                Add("Open in Terminal", tab.Location, () => ShellOps.OpenTerminal(tab.Location));
            }
        }
        if (ActiveView?.SelectedRows() is { Count: > 0 } rows)
        {
            if (rows.All(r => !r.IsDirectory))
                Add("Calculate SHA-256", "Selected files", () => AnalysisWindow.HashFiles(this, rows.Select(r => r.FullPath).ToArray()));
            var targets = rows.Select(r => new CustomActions.Target(r.FullPath, r.IsDirectory)).ToArray();
            foreach (var action in CustomActions.For(App.Settings.CustomActions, targets))
                Add(action.Name, action.RunAsAdmin ? "Custom action · Administrator" : "Custom action",
                    () => ActiveView?.RunCustomAction(action, targets));
            Add("New collection from selection", "Collections", () => EditCollection(paths: rows.Select(r => r.FullPath)));
        }
        foreach (var pane in new[] { ViewModel.Left, ViewModel.Right })
            foreach (var open in pane.Tabs)
                Add("Switch to " + open.Title, pane.Name + " · " + open.Location, () =>
                {
                    if (!pane.Tabs.Contains(open)) return;
                    if (pane == ViewModel.Right) ViewModel.IsDualPane = true;
                    ViewModel.ActivePane = pane;
                    pane.SelectedTab = open;
                });
        foreach (var location in HistoryTracking.Planned(App.Settings, App.Index.Volumes))
            Add("Stop daily history", location.Root, () =>
            {
                if (MessageBox.Show(this, $"Stop tracking {location.Root}? Existing snapshots will remain.", "Daily history",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                HistoryTracking.SetDaily(App.Settings, App.Index.Volumes, location.Root, location.Identity, null);
                App.Settings.Save();
            });
        foreach (var group in ViewModel.Sidebar)
            foreach (var item in group.Items.Where(i => i.Kind != SidebarKind.Commands))
                commands.Add(new(item.Glyph, item.Title, group.Title + "  " + item.Detail, () => GoToSidebarItem(item, false)));
        OpenJump(commands);
    }
}
