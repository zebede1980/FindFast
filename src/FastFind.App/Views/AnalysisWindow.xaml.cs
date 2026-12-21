using System.Collections.ObjectModel;
using System.IO;
using TextSearch = FastFind.App.Services.TextSearch;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using FastFind.App.Controls;
using FastFind.App.Services;
using FastFind.App.ViewModels;
using FastFind.Core.Search;
using FastFind.Core.Usage;

namespace FastFind.App.Views;

public partial class AnalysisWindow : Window
{
    private CancellationTokenSource? _job;
    public AnalysisWindow(Window? owner, string title, string scope)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        Scope.Text = scope;
        Stop.Click += (_, _) => _job?.Cancel();
        Closed += (_, _) => _job?.Cancel();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement(Grid, source) is not DataGridRow row) return;
            var path = row.Item switch
            {
                ComparisonRow c => c.Path,
                TextHit h => h.Path,
                ActivityRow a => a.Path,
                FileChange c => c.Path,
                FolderHeat h => h.Path,
                Digest d when d.Status != "Missing" => d.Path,
                Collected c => c.Path,
                _ => null
            };
            if (path != null && owner is MainWindow main)
            {
                if (row.Item is FolderHeat) main.ViewModel.Open(path, true);
                else main.ViewModel.Open(Path.GetDirectoryName(path)!, true, Path.GetFileName(path));
                WindowState = WindowState.Minimized;
                main.Activate();
            }
        };
    }

    private void Column(string title, string field, int width = 0, string? format = null)
        => Grid.Columns.Add(new DataGridTextColumn { Header = title, Binding = new Binding(field) { StringFormat = format },
            Width = width == 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(width) });

    private CheckBox Choice(string label, bool initial = false)
    {
        var box = new CheckBox { Content = label, IsChecked = initial, Margin = new Thickness(0,0,16,0), VerticalAlignment = VerticalAlignment.Center };
        Options.Children.Add(box);
        return box;
    }

    private async Task Execute(Func<CancellationToken, Task> work, bool clear = true)
    {
        if (_job != null) return;
        using var job = _job = new CancellationTokenSource();
        foreach (UIElement child in Options.Children) child.IsEnabled = false;
        Stop.IsEnabled = Busy.IsIndeterminate = true;
        Busy.Visibility = Visibility.Visible;
        if (clear) Grid.ItemsSource = null;
        Summary.Text = "Working…";
        try { await work(job.Token); }
        catch (OperationCanceledException) { Summary.Text = "Cancelled"; }
        catch (Exception ex) { Summary.Text = ex.Message; Logger.Warn($"{Title}: {ex.Message}"); }
        finally
        {
            Busy.Visibility = Visibility.Hidden;
            Stop.IsEnabled = Busy.IsIndeterminate = false;
            foreach (UIElement child in Options.Children) child.IsEnabled = child != Stop;
            _job = null;
        }
    }

    public static void Compare(MainWindow owner, string left, string right)
    {
        var w = new AnalysisWindow(owner, "Compare panes", $"Left    {left}\nRight  {right}\nRead-only comparison of both folders. Pane filters are ignored. Double-click to locate an item.");
        var recursive = w.Choice("Include subfolders");
        var verify = w.Choice("Verify with SHA-256");
        var differences = w.Choice("Differences only", true);
        w.Column("Relative path", "Relative");
        w.Column("Status", "Status", 180);
        w.Column("Left bytes", "LeftBytes", 140, "N0");
        w.Column("Right bytes", "RightBytes", 140, "N0");
        bool verified = false;
        void Filter()
        {
            if (w.Grid.ItemsSource is not List<ComparisonRow> rows) return;
            var view = CollectionViewSource.GetDefaultView(rows);
            view.Filter = differences.IsChecked == true ? o => ((ComparisonRow)o).Status is not ("Same metadata" or "Identical" or "Both folders") : null;
            w.Summary.Text = $"Showing {w.Grid.Items.Count:N0} of {rows.Count:N0} items · {(verified ? "SHA-256" : "Size and date only")} · Refresh after changing scan options";
        }
        void Start() => _ = w.Execute(async ct =>
        {
            bool recurse = recursive.IsChecked == true, hash = verify.IsChecked == true;
            var rows = await Task.Run(() => FolderComparison.Compare(left, right, recurse, hash, ct).ToList(), ct);
            verified = hash;
            w.Grid.ItemsSource = rows;
            Filter();
        });
        differences.Click += (_, _) => Filter();
        w.Run.Click += (_, _) => Start();
        w.Loaded += (_, _) => Start();
        w.Show();
    }

    public static void Contents(MainWindow owner, FileTabViewModel tab)
    {
        var request = tab.BuildRequest();
        string root = tab.Location;
        bool recursive = tab.Recursive;
        var w = new AnalysisWindow(owner, "Search inside files",
            $"{(root.Length == 0 ? "Everywhere" : root)}{(recursive ? " and subfolders" : "")}   {request.Text}\nUses the tab’s filters at opening. First matching line per local text or code file. Double-click to locate.");
        var input = new TextBox { Width = 310, MaxLength = 1024, Margin = new Thickness(0,0,12,0) };
        w.Options.Children.Insert(0, input);
        var sensitive = w.Choice("Match case");
        w.Run.Content = "Search";
        w.Column("File", "Path");
        w.Column("Line", "Line", 76);
        w.Grid.Columns.Add(new DataGridTemplateColumn { Header = "First match", CellTemplate = (DataTemplate)w.Resources["Match"],
            Width = new DataGridLength(1.3, DataGridLengthUnitType.Star) });
        w.Loaded += (_, _) => input.Focus();
        w.Run.Click += async (_, _) =>
        {
            string term = input.Text;
            if (term.Length == 0) { input.Focus(); return; }
            bool exact = sensitive.IsChecked == true;
            w.Tag = new Highlighter([new TextTerm(System.Text.RegularExpressions.Regex.Escape(term), TextMatchMode.Regex, exact, false)]);
            await w.Execute(async ct =>
            {
                var hits = new ObservableCollection<TextHit>();
                w.Grid.ItemsSource = hits;
                int scanned = 0, errors = 0;
                await Task.Run(async () =>
                {
                    using var set = await TextSearch.Candidates(App.Index, request, root, recursive, ct);
                    if (set.Error != null) throw new IOException(set.Error);
                    var batch = new List<TextHit>();
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    for (int start = 0; start < set.Count; start += 512)
                    {
                        ct.ThrowIfCancellationRequested();
                        var page = set.GetRows(start, 512);
                        if (page.All(file => file.IsDeleted)) throw new IOException("These results are no longer available. Run the search again.");
                        foreach (var file in page)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (file.IsDeleted) { errors++; continue; }
                            if (!TextSearch.Eligible(file)) continue;
                            scanned++;
                            try
                            {
                                if (TextSearch.First(file.FullPath, term, exact, ct) is { } hit) batch.Add(hit);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors++; }
                            if (timer.ElapsedMilliseconds < 200 && batch.Count < 256) continue;
                            await w.Dispatcher.InvokeAsync(() =>
                            {
                                foreach (var h in batch) hits.Add(h);
                                w.Summary.Text = $"{scanned:N0} files searched · {hits.Count:N0} matches · {errors:N0} unreadable";
                            });
                            batch.Clear();
                            timer.Restart();
                        }
                    }
                    await w.Dispatcher.InvokeAsync(() => { foreach (var h in batch) hits.Add(h); });
                }, ct);
                w.Summary.Text = $"{scanned:N0} files searched · {hits.Count:N0} matches · {errors:N0} unreadable";
            });
        };
        w.Show();
    }

    public static void History(UsageWindow owner, SizeTree tree, DateTime measured)
        => HistoryView(owner, tree.RootPath, tree, measured, false);

    public static void Changes(MainWindow owner, string root)
        => HistoryView(owner, root, null, DateTime.Now, true);

    private static void HistoryView(Window owner, string root, SizeTree? tree, DateTime measured, bool showFiles)
    {
        var w = new AnalysisWindow(owner, "Disk history", $"{root}\nCompare with a daily baseline. File history stores paths, sizes and dates. Missing access can look like removals.");
        var days = new ComboBox { Width = 150, Margin = new Thickness(0,0,12,0) };
        w.Options.Children.Insert(0, days);
        var until = new ComboBox { Width = 140, Margin = new Thickness(8,0,12,0), ToolTip = "Compare to" };
        w.Options.Children.Insert(1, new TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center });
        w.Options.Children.Insert(2, until);
        var files = w.Choice("What changed?", showFiles);
        var tracked = HistoryTracking.Planned(App.Settings, App.Index.Volumes).FirstOrDefault(l => l.IsAt(root));
        var daily = w.Choice("Record daily", tracked != null);
        bool drive = HistoryLocation.IsWholeDrive(root);
        var keep = new ComboBox { ItemsSource = new[] { 7, 30, 90, 180, 365 }, SelectedItem = tracked?.Days ?? (drive ? HistoryTracking.DriveDays : 30),
            Width = 90, ToolTip = "Days of history to keep while recording daily." + (drive ? " A whole drive's file lists are kept for a week at most, because they are large." : "") };
        w.Options.Children.Add(keep);
        w.Options.Children.Add(new TextBlock { Text = "  days", VerticalAlignment = VerticalAlignment.Center });
        string? baseline = null;
        w.Run.Content = "Compare";
        void Start() => _ = w.Execute(async ct =>
        {
            bool detail = files.IsChecked == true, automatic = daily.IsChecked == true;
            int retention = (int)keep.SelectedItem;
            var current = tree ?? await Task.Run(() => HistoryTracking.Measure(App.Index, root, ct), ct);
            var date = tree == null ? DateTime.Now : measured;
            if (automatic && current.RootIdentity.Length == 0) throw new IOException("Cannot verify this folder for daily tracking.");
            if (tracked is { Identity.Length: > 0 } && tracked.Identity != current.RootIdentity && automatic)
                throw new IOException("This location was replaced. Disable daily tracking first.");
            if (automatic ? tracked?.Days != retention : tracked != null)
            {
                tracked = HistoryTracking.SetDaily(App.Settings, App.Index.Volumes, root, current.RootIdentity, automatic ? retention : null);
                App.Settings.Save();
            }
            var history = new DiskHistory(DiskHistory.Storage, current);
            bool first = false;
            var paths = await Task.Run(() =>
            {
                // Only daily recording clears out old days: looking at a location that is no longer recorded must not delete its history.
                int limit = tracked?.Days ?? 365, fileLimit = tracked?.FileDays ?? 365;
                first = !(detail ? history.HasFiles(date) : history.HasFolders(date));
                var folders = history.Record(date, ct, limit);
                var individual = detail || automatic ? history.RecordFiles(date, ct, fileLimit) : [];
                return detail ? individual : folders;
            }, ct);
            var dates = paths.Select(Path.GetFileNameWithoutExtension).ToArray();
            baseline = days.SelectedItem as string ?? baseline;
            days.ItemsSource = dates;
            days.SelectedIndex = baseline != null && dates.Contains(baseline) ? Array.IndexOf(dates, baseline) : Math.Min(1, paths.Length - 1);
            string file = paths[days.SelectedIndex];
            string? endpoint = until.SelectedItem as string;
            until.ItemsSource = new[] { "Current" }.Concat(dates).ToArray();
            int endpointIndex = Array.IndexOf(dates, endpoint);
            until.SelectedIndex = endpointIndex + 1;
            string? end = endpointIndex < 0 ? null : paths[endpointIndex];
            w.Grid.Columns.Clear();
            w.Column(detail ? "File" : "Folder", "Path");
            w.Column("Change", "State", 130);
            w.Column("Before (bytes)", "Before", 125, "N0");
            w.Column("Now (bytes)", "Now", 125, "N0");
            w.Column("Delta (bytes)", "Delta", 130, "+#,0;-#,0;0");
            string summary;
            int found;
            if (detail)
            {
                w.Column("Previous path", "Previous");
                var changes = await Task.Run(() => history.Changes(file, ct, end), ct);
                w.Grid.ItemsSource = changes;
                found = changes.Count;
                summary = string.Join(" · ", changes.GroupBy(c => c.State).Select(g => $"{g.Key} {g.Count():N0}"));
                summary += $" · Net {changes.Sum(c => c.Delta):+#,0;-#,0;0} bytes · Possible moves match size and date only";
            }
            else
            {
                w.Column("Δ files", "FileChange", 85, "+#,0;-#,0;0");
                var changes = await Task.Run(() => history.Compare(file, ct, end), ct);
                w.Grid.ItemsSource = changes;
                found = changes.Count;
                summary = $"{changes.Count:N0} changed folders · Parent totals include descendants";
            }
            // One snapshot and no changes says nothing about earlier days, so it must not read like "nothing was deleted".
            string outcome = paths.Length == 1 && found == 0
                ? OnlySnapshot(first, File.GetLastWriteTime(file), fromMap: tree != null)
                : $"{days.SelectedItem} → {until.SelectedItem} · {summary}";
            w.Summary.Text = outcome + "\n" +
                (automatic ? "Recorded daily while FastFind runs" : "Not recorded daily. Tick Record daily to have a \"before\" ready next time") + " · Press Compare to apply settings";
        });
        files.Click += (_, _) => Start();
        daily.Click += (_, _) => Start();
        w.Loaded += (_, _) => Start();
        w.Run.Click += (_, _) => Start();
        if (tree == null) w.Show(); else w.ShowDialog();
    }

    /// <summary>What to say when the only snapshot there is matches the disk: that there is no "before" yet, not that nothing ever changed.</summary>
    internal static string OnlySnapshot(bool justSaved, DateTime saved, bool fromMap)
        => justSaved
            ? "First snapshot saved just now, so there is nothing earlier to compare with. Anything deleted before this cannot be shown."
            : $"Nothing has changed since the only snapshot, saved {saved:d MMM} at {saved:HH:mm}. Anything deleted before that cannot be shown."
              + (fromMap ? " Refresh the disk map to measure again." : "");

    public static void Activity(MainWindow owner, string root)
    {
        var w = new AnalysisWindow(owner, "File activity", $"{root} and subfolders · Windows notifications may repeat. Double-click to locate an item.");
        w.Column("Time", "Time", 115, "HH:mm:ss.fff");
        w.Column("Action", "Action", 110);
        w.Column("Path", "Path");
        w.Column("Previous path", "Previous");
        w.Run.Content = "Pause";
        w.Stop.Content = "Clear";
        w.Stop.IsEnabled = true;
        var filter = new TextBox { Width = 240, ToolTip = "Filter by path or action" };
        w.Options.Children.Add(new TextBlock { Text = "Filter   ", VerticalAlignment = VerticalAlignment.Center });
        w.Options.Children.Add(filter);
        var rows = new ObservableCollection<ActivityRow>();
        w.Grid.ItemsSource = rows;
        filter.TextChanged += (_, _) => CollectionViewSource.GetDefaultView(rows).Filter = item =>
            item is ActivityRow r && (r.Path.Contains(filter.Text, StringComparison.OrdinalIgnoreCase) ||
            r.Action.Contains(filter.Text, StringComparison.OrdinalIgnoreCase));
        var heat = w.Choice("Folder heatmap");
        var period = new ComboBox { ItemsSource = new[] { "All recent events", "Last minute", "Last 5 minutes", "Last 15 minutes" },
            SelectedIndex = 0, Width = 170, Visibility = Visibility.Collapsed };
        w.Options.Children.Add(period);
        void RefreshHeat()
        {
            if (heat.IsChecked == true)
            {
                var from = period.SelectedIndex switch
                {
                    1 => DateTime.Now.AddMinutes(-1), 2 => DateTime.Now.AddMinutes(-5),
                    3 => DateTime.Now.AddMinutes(-15), _ => DateTime.MinValue
                };
                w.Grid.ItemsSource = FolderHeat.Summarize(CollectionViewSource.GetDefaultView(rows).Cast<ActivityRow>().Where(r => r.Time >= from));
            }
        }
        period.SelectionChanged += (_, _) => RefreshHeat();
        filter.TextChanged += (_, _) => RefreshHeat();
        var original = w.Grid.Columns.ToArray();
        heat.Click += (_, _) =>
        {
            period.Visibility = heat.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            w.Grid.ItemsSource = null;
            w.Grid.Columns.Clear();
            if (heat.IsChecked == true)
            {
                w.Column("Folder", "Path");
                w.Grid.Columns.Add(new DataGridTemplateColumn { Header = "Activity", Width = 150,
                    CellTemplate = (DataTemplate)w.Resources["Heat"], SortMemberPath = "Total" });
                foreach (string name in new[] { "Total", "Created", "Changed", "Renamed", "Deleted" }) w.Column(name, name, 88);
                RefreshHeat();
            }
            else
            {
                foreach (var column in original) w.Grid.Columns.Add(column);
                w.Grid.ItemsSource = rows;
            }
        };
        var watcher = new ActivityMonitor();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        w.Closed += (_, _) => { timer.Stop(); watcher.Dispose(); };
        int idleTicks = 0;
        timer.Tick += (_, _) =>
        {
            if (!watcher.Running) return;
            int count = 0;
            foreach (var row in watcher.Drain(500))
            {
                count++;
                if (rows.Count >= ActivityMonitor.Capacity) rows.RemoveAt(0);
                rows.Add(row);
            }
            if (heat.IsChecked == true && (count > 0 || period.SelectedIndex > 0 && ++idleTicks % 4 == 0)) RefreshHeat();
            else if (count > 0 && w.Grid.Items.Count > 0) w.Grid.ScrollIntoView(w.Grid.Items[w.Grid.Items.Count - 1]);
            w.Summary.Text = $"Live · {rows.Count:N0} recent events · {watcher.Dropped:N0} dropped   {watcher.Error}";
        };
        void Toggle()
        {
            try
            {
                if (watcher.Running) watcher.Pause();
                else watcher.Start(root);
                w.Run.Content = watcher.Running ? "Pause" : "Resume";
                w.Summary.Text = watcher.Running ? "Live" : "Paused · No events recorded during pause";
            }
            catch (Exception ex) { w.Summary.Text = ex.Message; w.Run.Content = "Retry"; }
        }
        w.Run.Click += (_, _) => Toggle();
        w.Stop.Click += (_, _) => { rows.Clear(); watcher.Clear(); RefreshHeat(); };
        w.Loaded += (_, _) => { timer.Start(); Toggle(); };
        w.Show();
    }
}
