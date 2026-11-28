using System.Collections.ObjectModel;
using HomeDeck.Services;
using Microsoft.Maui.ApplicationModel;

namespace HomeDeck.Views;

/// <summary>Picked file entry: root-relative path for the bridge (the page
/// never sees it — the bridge mints opaque ids from these).</summary>
public sealed class FilePick
{
    public string Rel { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public bool IsDir { get; set; }
}

/// <summary>Native file-pick sheet (multi-select + folder navigation,
/// scoped to the HomeDeck root — never above it). The human sees names;
/// the caller gets rel paths to mint opaque ids from. Null = cancelled.
/// Shown modally; every path completes the task (fail-closed). Theme hints
/// (dark/accent) are best-effort: garbage falls back to app resources.</summary>
public sealed class FilePickPage : ContentPage
{
    readonly TaskCompletionSource<List<FilePick>?> _tcs = new();
    readonly string _root;
    readonly ObservableCollection<Row> _rows = new();
    readonly Dictionary<string, FilePick> _checked = new(StringComparer.Ordinal);
    readonly Label _path;
    readonly Label _count;
    string _rel = "";
    bool _done;

    sealed class Row
    {
        public string Name { get; set; } = "";
        public string Sub { get; set; } = "";
        public bool IsDir { get; set; }
        public bool Picked { get; set; }
        public FilePick? Tag { get; set; }
    }

    FilePickPage(string root, bool dark, string? accent)
    {
        _root = root;
        Title = "Let this site access…";

        Color card = Color.FromArgb("#1E1E1E");
        Color text = Colors.White;
        Color dim = Color.FromArgb("#8A8A8A");
        Color gold = Color.FromArgb("#C9A227");
        try
        {
            if (Application.Current != null)
            {
                if (!dark)
                {
                    try { card = (Color)Application.Current.Resources["HdCardLight"]; } catch { card = Colors.White; }
                    try { text = Colors.Black; } catch { }
                }
                else { try { card = (Color)Application.Current.Resources["HdCard"]; } catch { } }
                try
                {
                    if (!string.IsNullOrWhiteSpace(accent))
                        gold = Color.FromArgb(accent!.Trim());
                }
                catch { }
            }
        }
        catch { }

        _path = new Label { TextColor = text, FontSize = 13, Margin = new Thickness(16, 12, 16, 0) };
        var search = new SearchBar { Placeholder = "Search here", Margin = new Thickness(12, 4, 12, 0) };
        search.TextChanged += (_, e) => Rebuild(e.NewTextValue);

        var list = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            Margin = new Thickness(12, 4, 12, 4),
            ItemTemplate = new DataTemplate(() =>
            {
                var box = new CheckBox { VerticalOptions = LayoutOptions.Center };
                var texts = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center };
                var name = new Label();
                var sub = new Label { FontSize = 11 };
                try { sub.TextColor = dim; } catch { }
                texts.Children.Add(name);
                texts.Children.Add(sub);
                name.SetBinding(Label.TextProperty, "Name");
                sub.SetBinding(Label.TextProperty, "Sub");
                box.SetBinding(CheckBox.IsCheckedProperty, "Picked");
                box.CheckedChanged += (s, _) =>
                {
                    try
                    {
                        if (s is CheckBox c && c.BindingContext is Row r && r.Tag is FilePick p)
                        {
                            if (c.IsChecked) _checked[p.Rel] = p;
                            else _checked.Remove(p.Rel);
                            UpdateCount();
                        }
                    }
                    catch { }
                };
                var row = new HorizontalStackLayout { Spacing = 12, Padding = new Thickness(4, 6) };
                row.Children.Add(box);
                row.Children.Add(texts);
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) =>
                {
                    try
                    {
                        if (row.BindingContext is Row rr && rr.Tag is FilePick pp && pp.IsDir)
                        { _rel = pp.Rel; search.Text = ""; Rebuild(null); }
                    }
                    catch { }
                };
                row.GestureRecognizers.Add(tap);
                return row;
            })
        };
        list.ItemsSource = _rows;

        _count = new Label { Margin = new Thickness(16, 0, 16, 0) };
        var up = new Button { Text = "Up", BackgroundColor = Colors.Transparent };
        up.Clicked += (_, _) => { try { _rel = ParentOf(_rel); search.Text = ""; Rebuild(null); } catch { } };
        var cancel = new Button { Text = "Cancel" };
        cancel.Clicked += (_, _) => Finish(null);
        var ok = new Button { Text = "Allow selected", BackgroundColor = gold };
        ok.Clicked += (_, _) => Finish(_checked.Values.ToList());
        var bar = new HorizontalStackLayout
        {
            Spacing = 12,
            Margin = new Thickness(16, 8, 16, 16),
            Children = { up, cancel, ok }
        };

        var inner = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
            },
            Children = { _path, search, list, _count, bar },
        };
        Grid.SetRow(_path, 0);
        Grid.SetRow(search, 1);
        Grid.SetRow(list, 2);
        Grid.SetRow(_count, 3);
        Grid.SetRow(bar, 4);

        var dialog = new Border
        {
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            BackgroundColor = card,
            Stroke = Color.FromRgba(255, 255, 255, 40),
            StrokeThickness = 1,
            Padding = new Thickness(8),
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            MaximumWidthRequest = 520,
            MaximumHeightRequest = 700,
            Content = inner,
        };
        BackgroundColor = Color.FromRgba(0, 0, 0, 150);
        Content = new Grid { Children = { dialog } };
        Rebuild(null);
    }

    static string ParentOf(string rel)
    {
        try
        {
            var i = rel.LastIndexOf('/');
            return i <= 0 ? "" : rel.Substring(0, i);
        }
        catch { return ""; }
    }

    string AbsOf(string rel)
    {
        try { return Path.GetFullPath(Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar))); }
        catch { return _root; }
    }

    void Rebuild(string? filter)
    {
        try
        {
            _rows.Clear();
            var abs = AbsOf(_rel);
            if (!abs.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) { _rel = ""; abs = _root; }
            _path.Text = string.IsNullOrEmpty(_rel) ? "HomeDeck" : "HomeDeck / " + _rel.Replace('/', '›');
            var f = (filter ?? "").Trim();
            int n = 0;
            foreach (var e in Directory.EnumerateFileSystemEntries(abs))
            {
                if (n++ >= 2000) break;
                try
                {
                    bool isDir = Directory.Exists(e);
                    if (f.Length > 0 && !(Path.GetFileName(e) ?? "").Contains(f, StringComparison.OrdinalIgnoreCase)) continue;
                    var rel = Path.GetRelativePath(_root, e).Replace('\\', '/');
                    if (rel.StartsWith("..", StringComparison.Ordinal)) continue;
                    long size = -1;
                    if (!isDir) { try { size = new FileInfo(e).Length; } catch { continue; } }
                    var p = new FilePick
                    {
                        Rel = rel,
                        Name = Path.GetFileName(e) ?? e,
                        Size = size,
                        IsDir = isDir,
                    };
                    _rows.Add(new Row
                    {
                        Name = p.Name,
                        Sub = isDir ? "folder" : FriendlySize(size),
                        IsDir = isDir,
                        Picked = _checked.ContainsKey(rel),
                        Tag = p,
                    });
                }
                catch { }
            }
            UpdateCount();
        }
        catch { }
    }

    static string FriendlySize(long n)
    {
        try
        {
            if (n < 1024) return n + " B";
            if (n < 1048576) return (n / 1024) + " KB";
            return (n / 1048576) + " MB";
        }
        catch { return ""; }
    }

    void UpdateCount()
    {
        try { _count.Text = _checked.Count == 0 ? "Nothing selected" : _checked.Count + " selected"; } catch { }
    }

    void Finish(List<FilePick>? picked)
    {
        try
        {
            if (_done) return;
            _done = true;
            _tcs.TrySetResult(picked);
            MainThread.BeginInvokeOnMainThread(() => { try { Navigation.PopModalAsync(); } catch { } });
        }
        catch { try { _tcs.TrySetResult(null); } catch { } }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        try { if (!_done) { _done = true; _tcs.TrySetResult(null); } } catch { }
    }

    /// <summary>Show the sheet over nav and complete with the picked
    /// entries (possibly empty) or null on cancel. themeJson is
    /// best-effort: {"dark":true,"accent":"#…"}. Never throws.</summary>
    public static Task<List<FilePick>?> PickAsync(INavigation nav, string? themeJson)
    {
        try
        {
            bool dark = true;
            string? accent = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(themeJson))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(themeJson);
                    var r = doc.RootElement;
                    if (r.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        if (r.TryGetProperty("dark", out var d))
                        {
                            if (d.ValueKind == System.Text.Json.JsonValueKind.True) dark = true;
                            else if (d.ValueKind == System.Text.Json.JsonValueKind.False) dark = false;
                        }
                        if (r.TryGetProperty("accent", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.String)
                            accent = a.GetString();
                    }
                }
            }
            catch { }
            string root;
            try { root = Path.GetFullPath(HdFileGuard.Root); } catch { return Task.FromResult<List<FilePick>?>(null); }
            var page = new FilePickPage(root, dark, accent);
            try { MainThread.BeginInvokeOnMainThread(() => { try { nav.PushModalAsync(page); } catch { page.Finish(null); } }); }
            catch { page.Finish(null); }
            return page._tcs.Task;
        }
        catch { return Task.FromResult<List<FilePick>?>(null); }
    }
}
