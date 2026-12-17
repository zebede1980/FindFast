using System.IO;
using System.Windows;
using System.Windows.Controls;
using FastFind.App.Services;
using FastFind.Core;
using FastFind.Core.Browse;
using FastFind.Core.Search;
using Microsoft.Win32;

namespace FastFind.App.Views;

public partial class AnalysisWindow
{
    private Button ActionButton(string name, Action action)
    {
        var button = new Button { Content = name, Margin = new Thickness(0,0,8,0) };
        button.Click += (_, _) => action();
        Options.Children.Add(button);
        return button;
    }

    public static void HashFiles(MainWindow owner, string[] paths)
    {
        var w = DigestWindow(owner, "SHA-256", $"{paths.Length:N0} selected files · Links and online-only files are skipped.");
        void Start() => _ = w.Execute(async ct =>
        {
            var rows = new List<Digest>();
            var progress = new Progress<int>(i => w.Summary.Text = $"Hashed {i:N0} of {paths.Length:N0} files");
            await Task.Run(async () =>
            {
                foreach (var path in paths)
                {
                    rows.Add(await Integrity.Hash(path, ct));
                    if (rows.Count % 50 == 0) ((IProgress<int>)progress).Report(rows.Count);
                }
            }, ct);
            w.DisplayDigests(rows);
        });
        w.Run.Click += (_, _) => Start();
        w.Loaded += (_, _) => Start();
        w.Show();
    }

    private static AnalysisWindow DigestWindow(MainWindow owner, string title, string scope)
    {
        var w = new AnalysisWindow(owner, title, scope);
        w.Column("File", "Path");
        w.Column("Status", "Status", 170);
        w.Column("SHA-256", "Sha256", 495);
        w.Grid.SelectionMode = DataGridSelectionMode.Extended;
        w.ActionButton("Copy hashes", () =>
        {
            var rows = w.Grid.SelectedItems.Count > 0 ? w.Grid.SelectedItems.Cast<Digest>() : w.Grid.Items.Cast<Digest>();
            var valid = rows.Where(d => d.Sha256 != null).ToArray();
            if (valid.Length > 0) ShellOps.CopyText(valid.Length == 1 ? valid[0].Sha256! :
                string.Join(Environment.NewLine, valid.Select(d => $"{d.Sha256}  {d.Path}")));
        });
        return w;
    }

    private void DisplayDigests(List<Digest> rows)
    {
        Grid.ItemsSource = rows;
        Summary.Text = rows.Count == 0 ? "No files" : string.Join(" · ", rows.GroupBy(r => r.Sha256 == null && r.Status.StartsWith("Unreadable") ? "Unreadable" : r.Status)
            .Select(g => $"{g.Key} {g.Count():N0}"));
    }

    public static void VerifyFolder(MainWindow owner, string root)
    {
        var w = DigestWindow(owner, "File integrity", $"{root}\nSave a SHA-256 manifest, or compare this folder with an existing one. Links and online-only items are excluded.");
        w.Run.Content = "Verify…";
        const string filter = "FastFind SHA-256 manifest|*.ffhash";
        async void Scan(string path, bool create)
        {
            await w.Execute(async ct =>
            {
                var progress = new Progress<int>(i => w.Summary.Text = $"Checked {i:N0} items…");
                var rows = await Task.Run(() => Integrity.Scan(root, path, create, ct, progress), ct);
                w.DisplayDigests(rows);
                w.Summary.Text += $"\n{(create ? "Saved" : "Compared with")} {path}";
            });
        }
        w.Run.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = filter };
            if (dialog.ShowDialog(w) == true) Scan(dialog.FileName, false);
        };
        w.ActionButton("Create manifest…", () =>
        {
            var dialog = new SaveFileDialog { Filter = filter, DefaultExt = ".ffhash", FileName = "checksums.ffhash" };
            if (dialog.ShowDialog(w) == true) Scan(dialog.FileName, true);
        });
        w.Show();
    }

    private sealed record Collected(string Path, string Status, long? Bytes);
    public static void Collection(MainWindow owner, FileCollection collection)
    {
        var w = new AnalysisWindow(owner, collection.Name, "Select entries or leave the selection empty to copy all. Double-click to locate. Removing a reference leaves the original on disk.");
        w.Column("Path", "Path");
        w.Column("Type", "Status", 160);
        w.Column("Bytes", "Bytes", 140, "N0");
        w.Grid.SelectionMode = DataGridSelectionMode.Extended;
        void Start() => _ = w.Execute(async ct =>
        {
            var paths = collection.Paths.ToArray();
            var items = await Task.Run(() => paths.Select(path =>
            {
                ct.ThrowIfCancellationRequested();
                var file = new FileInfo(path);
                return file.Exists ? new Collected(path, "File", file.Length) :
                    new Collected(path, Directory.Exists(path) ? "Folder" : "Unavailable", null);
            }).ToList(), ct);
            w.Grid.ItemsSource = items;
            w.Summary.Text = $"{items.Count:N0} references · Files total {SizeParser.Format(items.Sum(i => i.Bytes ?? 0))}";
        });
        string[] Selected(bool all = true) => (w.Grid.SelectedItems.Count == 0 && all ? w.Grid.Items.Cast<Collected>() :
            w.Grid.SelectedItems.Cast<Collected>()).Select(r => r.Path).ToArray();
        w.ActionButton("Copy files", () => { if (Selected() is { Length: > 0 } paths) ShellOps.CopyFiles(paths); });
        w.ActionButton("Copy paths", () => ShellOps.CopyText(string.Join(Environment.NewLine, Selected())));
        w.ActionButton("Create ZIP…", async () =>
        {
            var paths = Selected();
            if (paths.Length == 0) return;
            var picker = new OpenFolderDialog { Title = "Choose a destination for the archive" };
            if (picker.ShowDialog(w) != true) return;
            if (paths.Any(p => PathUtil.IsSameOrInside(picker.FolderName, p)))
            {
                w.Summary.Text = "Choose a destination outside the selected folders.";
                return;
            }
            await w.Execute(async ct =>
            {
                var zip = await Task.Run(() => ZipOps.Compress(paths, picker.FolderName, ct), ct);
                w.Summary.Text = $"Saved {zip}";
            }, clear: false);
        });
        w.ActionButton("Export list…", async () =>
        {
            var paths = Selected();
            var dialog = new SaveFileDialog { Filter = "File paths|*.txt", DefaultExt = ".txt" };
            if (dialog.ShowDialog(w) != true) return;
            await w.Execute(async ct =>
            {
                await Task.Run(() => StagedFile.Write(dialog.FileName, output =>
                {
                    using var writer = new StreamWriter(output);
                    foreach (var path in paths) { ct.ThrowIfCancellationRequested(); writer.WriteLine(path); }
                }, overwrite: true), ct);
                w.Summary.Text = $"Exported {paths.Length:N0} paths";
            }, clear: false);
        });
        w.ActionButton("Add selection", () =>
        {
            collection.Add(owner.ActiveView?.SelectedRows().Select(r => r.FullPath) ?? []);
            owner.SaveCollections();
            Start();
        });
        w.ActionButton("Remove selected", () =>
        {
            var remove = Selected(false).ToHashSet(StringComparer.OrdinalIgnoreCase);
            collection.Paths.RemoveAll(remove.Contains);
            owner.SaveCollections();
            Start();
        });
        w.ActionButton("Actions…", () =>
        {
            var targets = (w.Grid.SelectedItems.Count > 0 ? w.Grid.SelectedItems.Cast<Collected>() : w.Grid.Items.Cast<Collected>())
                .Select(r => new CustomActions.Target(r.Path, r.Status == "Folder")).ToArray();
            if (targets.Length == 0) return;
            var menu = new ContextMenu();
            foreach (var action in CustomActions.For(App.Settings.CustomActions, targets))
            {
                var entry = new MenuItem { Header = action.Name.Replace("_", "__"), InputGestureText = action.RunAsAdmin ? "Administrator" : "" };
                entry.Click += (_, _) => owner.ActiveView?.RunCustomAction(action, targets);
                menu.Items.Add(entry);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No matching custom actions", IsEnabled = false });
            menu.IsOpen = true;
        });
        w.ActionButton("Rename", () => { owner.EditCollection(collection); w.Title = collection.Name; });
        w.ActionButton("Delete collection", () =>
        {
            if (MessageBox.Show(w, $"Remove the collection '{collection.Name}'? Your files will stay in place.", "Remove collection",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            App.Settings.Collections.Remove(collection);
            owner.SaveCollections();
            w.Close();
        });
        w.Run.Click += (_, _) => Start();
        w.Loaded += (_, _) => Start();
        w.Activated += (_, _) => { if (w.IsLoaded && w.Grid.Items.Count != collection.Paths.Count) Start(); };
        w.Show();
    }
}
