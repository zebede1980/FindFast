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
                _ => null
            };
            if (path != null && owner is MainWindow main)
            {
                main.ViewModel.Open(Path.GetDirectoryName(path)!, true, Path.GetFileName(path));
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

    private async Task Execute(Func<CancellationToken, Task> work)
    {
        if (_job != null) return;
        using var job = _job = new CancellationTokenSource();
        foreach (UIElement child in Options.Children) child.IsEnabled = false;
        Stop.IsEnabled = Busy.IsIndeterminate = true;
        Busy.Visibility = Visibility.Visible;
        Grid.ItemsSource = null;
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
    {
        var history = new DiskHistory(Path.Combine(Logger.Directory, "History"), tree);
        var w = new AnalysisWindow(owner, "Disk history", $"{tree.RootPath}\nCompare this measurement with the first saved totals of a day. Parent totals include their subfolders.");
        w.Run.Content = "Compare";
        var days = new ComboBox { Width = 170, Margin = new Thickness(0,0,12,0) };
        w.Options.Children.Insert(0, days);
        w.Column("Folder", "Path");
        w.Column("Change", "State", 125);
        w.Column("Before (bytes)", "Before", 135, "N0");
        w.Column("Now (bytes)", "Now", 135, "N0");
        w.Column("Delta (bytes)", "Delta", 145, "+#,0;-#,0;0");
        w.Column("Δ files", "FileChange", 85, "+#,0;-#,0;0");
        string[] files = [];
        void Start() => _ = w.Execute(async ct =>
        {
            if (files.Length == 0)
            {
                files = await Task.Run(() => history.Record(measured, ct), ct);
                days.ItemsSource = files.Select(Path.GetFileNameWithoutExtension).ToArray();
                days.SelectedIndex = files.Length > 1 ? 1 : 0;
            }
            string file = files[days.SelectedIndex];
            var changes = await Task.Run(() => history.Compare(file, ct), ct);
            w.Grid.ItemsSource = changes;
            w.Summary.Text = $"{changes.Count:N0} changed folders since {Path.GetFileNameWithoutExtension(file)} · Baseline saved for {measured:d} · Up to 30 days retained for this folder";
        });
        w.Loaded += (_, _) => Start();
        w.Run.Click += (_, _) => Start();
        w.ShowDialog();
    }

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
        var watcher = new ActivityMonitor();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        w.Closed += (_, _) => { timer.Stop(); watcher.Dispose(); };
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
            if (count > 0 && w.Grid.Items.Count > 0) w.Grid.ScrollIntoView(w.Grid.Items[w.Grid.Items.Count - 1]);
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
        w.Stop.Click += (_, _) => { rows.Clear(); watcher.Clear(); };
        w.Loaded += (_, _) => { timer.Start(); Toggle(); };
        w.Show();
    }
}
