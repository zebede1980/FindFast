using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FastFind.App.Services;
using FastFind.App.ViewModels;

namespace FastFind.App.Views;

/// <summary>One pane of the window: its tab strip and the tab on show.</summary>
public partial class PaneView : UserControl
{
    private PaneViewModel? Pane => DataContext as PaneViewModel;

    public PaneView()
    {
        InitializeComponent();
        Tabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == Tabs && Tabs.SelectedItem is { } selected && Tabs.ItemContainerGenerator.ContainerFromItem(selected) is TabItem header)
                FrostMotion.Reveal(header);
        };
        // Any click or keyboard focus inside a pane makes it the active one.
        PreviewMouseDown += (_, _) => Activate();
        GotKeyboardFocus += (_, _) => Activate();
        DragOver += OnDragOver;
        Drop += OnDrop;
        // A tab being dragged is dealt with on the way down, before the file list decides it is not a file.
        PreviewDragOver += OnTabDragOver;
        PreviewDragLeave += (_, e) => { if (IsTabDrag(e)) ShowTabDrop(null); };
        PreviewDrop += OnTabDrop;
        Tabs.PreviewMouseLeftButtonUp += (_, _) => _pressedTab = null;
        Loaded += (_, _) => PlaceNewTabButton();
        SizeChanged += (_, _) => PlaceNewTabButton();
    }

    private TabPanel? _tabStrip;

    /// <summary>
    /// The strip of tabs, once there is one. A pane that starts out hidden (the right-hand one, when the window opens
    /// with a single pane) has none until it is first shown, so this is looked for again each time it is needed.
    /// </summary>
    private TabPanel? TabStrip
    {
        get
        {
            if (_tabStrip == null && MainWindow.FindVisualChild<TabPanel>(Tabs) is { } strip)
            {
                _tabStrip = strip;
                // The strip grows and shrinks as tabs come and go; the new-tab button follows its end.
                strip.SizeChanged += (_, _) => PlaceNewTabButton();
            }
            return _tabStrip;
        }
    }

    /// <summary>Tells the tab strip how much room to leave on its right for the new-tab button laid over it.</summary>
    private void OnStripButtonsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Tabs.Tag = StripButtons.ActualWidth + 4;
        PlaceNewTabButton();
    }

    /// <summary>Puts the new-tab button just after the last tab, or at the right-hand end once the strip has filled the pane.</summary>
    private void PlaceNewTabButton()
    {
        const double edge = 8; // the strip's own margin inside the pane
        double afterTabs = edge + (TabStrip?.ActualWidth ?? 0);
        double furthest = Math.Max(edge, Tabs.ActualWidth - StripButtons.ActualWidth - edge);
        StripButtons.Margin = new Thickness(Math.Min(afterTabs, furthest), edge, 0, 0);
    }

    /// <summary>The file view of the selected tab (the tab control shows one view and swaps its data).</summary>
    public FilePaneView? CurrentView => MainWindow.FindVisualChild<FilePaneView>(Tabs);

    private void Activate()
    {
        if (Pane is { } pane && !pane.IsActive) pane.Main.ActivePane = pane;
    }

    private void OnTabsPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject d || MainWindow.FindVisualParent<TabItem>(d) is not { DataContext: FileTabViewModel tab }) return;
        var pane = Pane;
        if (pane == null) return;
        if (e.ChangedButton == MouseButton.Middle)
        {
            pane.CloseTab(tab);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            ShowTabMenu(pane, tab, MainWindow.FindVisualParent<TabItem>(d)!);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Left && MainWindow.FindVisualParent<ButtonBase>(d) == null)
        {
            // This press may turn into a drag. The tab is selected as usual either way.
            _pressedTab = tab;
            _pressPoint = e.GetPosition(this);
        }
    }

    private static void ShowTabMenu(PaneViewModel pane, FileTabViewModel tab, TabItem header)
    {
        var menu = new ContextMenu { PlacementTarget = header };
        void Add(string text, Action action, string? gesture = null, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            if (gesture != null) item.InputGestureText = gesture;
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Duplicate tab", () => pane.AddTab(tab.Location, tab.QueryText, tab.Recursive), "Ctrl+T");
        // A folder tab opens as a new tab on the other side (bringing up the second pane if need be); a search tab has no folder to send.
        Add("Open in other pane", () => pane.Main.OpenInOtherPane(pane, tab.Location, newTab: true), enabled: !tab.IsEverywhere);
        // The tab itself goes across (what dragging it there does), rather than a copy of its folder.
        Add("Move to other pane", () => pane.Main.MoveTab(tab, ReferenceEquals(pane, pane.Main.Right) ? pane.Main.Left : pane.Main.Right));
        if (!tab.IsEverywhere)
        {
            bool pinned = pane.Main.IsPinned(tab.Location);
            Add(pinned ? "Unpin from sidebar" : "Pin to sidebar", () => { if (pinned) pane.Main.Unpin(tab.Location); else pane.Main.Pin(tab.Location); });
        }
        Add(tab.IsLocked ? "Unlock tab" : "Lock tab (folders open in the other pane)", () => tab.IsLocked = !tab.IsLocked, "Ctrl+Shift+L");
        menu.Items.Add(new Separator());
        Add("Close tab", () => pane.CloseTab(tab), "Ctrl+W");
        Add("Close other tabs", () => { foreach (var t in pane.Tabs.Where(t => !ReferenceEquals(t, tab)).ToList()) pane.CloseTab(t); }, enabled: pane.Tabs.Count > 1);
        Add("Reopen closed tab", pane.ReopenClosedTab, "Ctrl+Shift+T");
        menu.IsOpen = true;
    }

    // Dropping a folder on the tab strip opens it in a new tab. (Drops on the file list are handled by the list itself.)
    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Handled) return;
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Handled || Pane == null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
        bool isFolder = Directory.Exists(paths[0]);
        string folder = isFolder ? paths[0] : Path.GetDirectoryName(paths[0]) ?? paths[0];
        Pane.AddTab(folder, selectName: isFolder ? null : Path.GetFileName(paths[0]));
        Pane.Main.ActivePane = Pane;
        e.Handled = true;
    }

    // ---- dragging a tab: along its strip, or across to the other pane ----

    private const string TabDragFormat = "FastFind.Tab";

    /// <summary>
    /// The tab being dragged. A tab never leaves this window, so the tab itself waits here and the drag carries only a
    /// marker that says one of ours is on the move.
    /// </summary>
    private static FileTabViewModel? s_draggedTab;

    private FileTabViewModel? _pressedTab;
    private Point _pressPoint;

    /// <summary>True while the thing being dragged over the window is one of its own tabs.</summary>
    internal static bool IsTabDrag(DragEventArgs e) => s_draggedTab != null && e.Data.GetDataPresent(TabDragFormat);

    private void OnTabsPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedTab is not { } tab) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _pressedTab = null; return; }
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(pos.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressedTab = null;
        if (Pane?.Tabs.Contains(tab) != true) return;
        s_draggedTab = tab;
        try { DragDrop.DoDragDrop(Tabs, new DataObject(TabDragFormat, "tab"), DragDropEffects.Move); }
        catch (Exception ex) { Logger.Warn($"Tab drag failed: {ex.Message}"); }
        finally
        {
            s_draggedTab = null;
            ShowTabDrop(null);
        }
    }

    /// <summary>What letting go of the dragged tab here would do.</summary>
    /// <param name="Target">The pane that receives the tab.</param>
    /// <param name="Index">Where in the target's strip the tab lands; null for the end.</param>
    /// <param name="Hint">Words for the pane to show, or "" when the bar between two tabs says it all.</param>
    /// <param name="RightHalf">The tab is about to open a second pane, so only the half where that will appear lights up.</param>
    /// <param name="Mark">Where to draw the bar between two tabs, if the drop is on the strip.</param>
    private sealed record TabDrop(PaneViewModel Target, int? Index, string Hint = "", bool RightHalf = false, Point? Mark = null);

    private TabDrop? PlanTabDrop(DragEventArgs e)
    {
        if (s_draggedTab is not { } tab || Pane is not { } here || here.Main.PaneOf(tab) is not { } source) return null;
        bool sameSide = ReferenceEquals(source, here);
        var pos = e.GetPosition(Sheet);

        // On the strip, the tab goes into the gap nearest the pointer.
        if (TabStrip is { } strip && pos.Y < strip.TranslatePoint(new Point(0, strip.ActualHeight), Sheet).Y)
        {
            var (at, mark) = GapAt(pos, strip);
            if (!sameSide) return new TabDrop(here, at, Mark: mark);
            // Taking the tab out of the strip first shifts everything after it down by one.
            int from = here.Tabs.IndexOf(tab);
            int to = from < at ? at - 1 : at;
            return new TabDrop(here, to, Mark: to == from ? null : mark);
        }

        if (!sameSide) return new TabDrop(here, null, "Move tab here");
        // With one pane, pulling a tab down off its strip is how you ask for the second pane.
        if (!here.Main.IsDualPane) return new TabDrop(here.Main.Right, null, "Open in a second pane", RightHalf: true);
        return null; // it is already in this pane
    }

    /// <summary>
    /// The gap between tabs nearest the pointer: the position a tab dropped there would take, and where to draw the bar
    /// that shows it. A crowded strip wraps onto several rows, and not in order (the row holding the selected tab is
    /// kept at the bottom), so this goes by where each tab is on screen rather than by its number.
    /// </summary>
    private (int Index, Point Mark) GapAt(Point pos, TabPanel strip)
    {
        double top = strip.TranslatePoint(new Point(0, 0), Sheet).Y;
        double y = Math.Clamp(pos.Y, top, top + Math.Max(0, strip.ActualHeight - 1));
        (int Index, Rect Box)? before = null, last = null;
        for (int i = 0; i < Tabs.Items.Count; i++)
        {
            if (Tabs.ItemContainerGenerator.ContainerFromIndex(i) is not TabItem item) continue;
            var box = new Rect(item.TranslatePoint(new Point(0, 0), Sheet), new Size(item.ActualWidth, item.ActualHeight));
            if (y < box.Top || y >= box.Bottom + item.Margin.Bottom) continue; // a different row
            if (pos.X < box.Left + box.Width / 2 && (before == null || box.Left < before.Value.Box.Left)) before = (i, box);
            if (last == null || box.Left > last.Value.Box.Left) last = (i, box);
        }
        // Tabs sit edge to edge (the strip lays them out without their margins), so the bar straddles the join.
        double half = TabInsertMark.Width / 2;
        if (before is { } b) return (b.Index, new Point(b.Box.Left - half, b.Box.Top + 3));
        if (last is { } l) return (l.Index + 1, new Point(l.Box.Right - half, l.Box.Top + 3));
        return (Tabs.Items.Count, new Point(8, top + 3));
    }

    private void ShowTabDrop(TabDrop? plan)
    {
        if (plan is { Hint.Length: > 0 })
        {
            TabDropHintText.Text = plan.Hint;
            TabDropHint.HorizontalAlignment = plan.RightHalf ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            // Half the pane, less half the gap that will separate the two.
            TabDropHint.Width = plan.RightHalf ? Math.Max(0, Sheet.ActualWidth / 2 - 4) : double.NaN;
            TabDropHint.Visibility = Visibility.Visible;
        }
        else TabDropHint.Visibility = Visibility.Collapsed;

        if (plan?.Mark is { } mark)
        {
            TabInsertMark.Margin = new Thickness(mark.X, mark.Y, 0, 0);
            TabInsertMark.Visibility = Visibility.Visible;
        }
        else TabInsertMark.Visibility = Visibility.Collapsed;
    }

    private void OnTabDragOver(object sender, DragEventArgs e)
    {
        if (!IsTabDrag(e)) return;
        var plan = PlanTabDrop(e);
        e.Effects = plan == null ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
        ShowTabDrop(plan);
    }

    private void OnTabDrop(object sender, DragEventArgs e)
    {
        if (!IsTabDrag(e)) return;
        var plan = PlanTabDrop(e);
        var tab = s_draggedTab;
        ShowTabDrop(null);
        e.Effects = plan == null ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
        if (plan == null || tab == null) return;
        // Once the drag has unwound: the strip the tab came from is still in the middle of handling it.
        Dispatcher.BeginInvoke(() =>
        {
            plan.Target.Main.MoveTab(tab, plan.Target, plan.Index);
            // The view takes up the tab's data when the tab is shown; put the keyboard in its list once that has happened.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => (Window.GetWindow(this) as MainWindow)?.ActiveView?.FocusGrid());
        });
    }
}
