using System.Diagnostics;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using LocalLlm.Gui.Controls;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using WinRT.Interop;

namespace Seeker;

public sealed partial class MainWindow : Window
{
    static readonly string[] Presets = ["node_modules", ".venv", "venv", "vendor", "packages", "Lib", "Library", "site-packages", "__pypackages__", ".git", ".svn", ".hg", "bin", "obj", "build", "dist", "out", "target", "__pycache__", "cache", ".cache", ".uv-cache", "Temp", "npm-cache", ".npm-cache", ".npm", ".pnpm-store", ".yarn", ".pytest_cache", ".mypy_cache", ".ruff_cache", ".tox", ".gradle", ".terraform", ".turbo", ".parcel-cache", ".vite", ".next", ".nuxt", "coverage"];
    readonly List<CheckBox> presetChecks = [];
    readonly List<SearchResult> allResults = [];
    readonly ObservableCollection<SearchResult> displayedResults = [];
    readonly Microsoft.UI.Xaml.DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly Microsoft.UI.Xaml.DispatcherTimer progressTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    static readonly string[] Spinner = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];
    int spinnerIndex;
    string displayedLocation = "";
    SearchProgress? progress;
    Stopwatch? searchWatch;
    CancellationTokenSource? searchCancellation;
    FileIndex? fileIndex;
    bool indexing;
    string sortColumn = "";
    bool ascending = true;
    sealed class SearchProgress
    {
        public long Folders;
        public long Files;
        public long Matches;
        public long Skipped;
        public string Location = "";
        public readonly ConcurrentQueue<SearchResult> Pending = new();
    }
    public sealed record SearchResult(string Path, string Name, string Folder, DateTime Modified, long Size)
    {
        public string ModifiedText => Modified.ToString("yyyy/MM/dd HH:mm");
        public string SizeText
        {
            get
            {
                string[] units = ["B", "KiB", "MiB", "GiB"];
                double value = Size; int unit = 0;
                while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
                return unit == 0 ? $"{Size:N0} B" : $"{value:N1} {units[unit]}";
            }
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        Closed += ClosePreview;
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        ((ColumnWidths)Application.Current.Resources["ColumnWidths"]).Load();
        Results.ItemsSource = displayedResults;
        if (AppWindowTitleBar.IsCustomizationSupported()) { ExtendsContentIntoTitleBar = true; SetTitleBar(AppTitleBar); }
        SetInitialSize();
        RootPath.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string preset in Presets)
        {
            CheckBox check = new() { Content = preset, IsChecked = true, Margin = new Thickness(0, 0, 12, 0) };
            check.Checked += Preset_Changed; check.Unchecked += Preset_Changed;
            presetChecks.Add(check); PresetItems.Items.Add(check);
        }
        SelectAll.IsChecked = true;
        statusTimer.Tick += (_, _) => { statusTimer.Stop(); StatusText.Text = ""; };
        progressTimer.Tick += (_, _) => UpdateProgress(true);
        Results.DoubleTapped += Results_DoubleTapped;
        _ = LoadIndexAsync();
    }

    async Task LoadIndexAsync()
    {
        IndexButton.IsEnabled = false; SearchButton.IsEnabled = false;
        try { fileIndex = await Task.Run(FileIndex.Load); ShowIndexDate(); }
        catch (Exception ex) { Status("インデックスを読み込めません: " + ex.Message, true); }
        finally { IndexButton.IsEnabled = true; SearchButton.IsEnabled = true; }
    }
    void ShowIndexDate() => IndexDate.Text = fileIndex is null ? "未作成" : $"{fileIndex.Created:yyyy/MM/dd HH:mm:ss}\n{fileIndex.Root}";
    static string ExclusionSignature(IEnumerable<string> rules, IEnumerable<string> names) =>
        System.Text.Json.JsonSerializer.Serialize(new[] { rules.Select(x => x.ToUpperInvariant()).OrderBy(x => x, StringComparer.Ordinal).ToArray(), names.Select(x => x.ToUpperInvariant()).OrderBy(x => x, StringComparer.Ordinal).ToArray() });

    async void Index_Click(object sender, RoutedEventArgs e)
    {
        if (indexing) { searchCancellation?.Cancel(); return; }
        if (searchCancellation is not null) return;
        string root = RootPath.Text.Trim().Trim('"');
        if (!Directory.Exists(root)) { Status("検索フォルダーを指定してください。", true); return; }
        string[] ruleValues = ExcludedList.Items.OfType<ListViewItem>().Select(x => (string)x.Tag).ToArray();
        ExclusionRule[] rules = ruleValues.Select(x => new ExclusionRule(x)).ToArray();
        HashSet<string> names = new(presetChecks.Where(x => x.IsChecked == true).Select(x => (string)x.Content), StringComparer.OrdinalIgnoreCase);
        string exclusions = ExclusionSignature(ruleValues, names);
        CancellationTokenSource cancellation = new(); searchCancellation = cancellation; indexing = true;
        SearchButton.IsEnabled = false; IndexButton.Content = "作成をキャンセル";
        SearchProgress current = new(); progress = current; searchWatch = Stopwatch.StartNew(); spinnerIndex = 0;
        statusTimer.Stop(); progressTimer.Start(); UpdateProgress(true);
        try
        {
            var result = await Task.Run(() => FileIndex.Create(root, exclusions, rules, names, cancellation.Token, location => { Volatile.Write(ref current.Location, location); Interlocked.Increment(ref current.Folders); }));
            fileIndex = result.Index; ShowIndexDate(); ProgressState.Text = "インデックス作成完了";
            Status($"インデックス作成完了: {fileIndex.Files.Count:N0} 件" + (result.Skipped > 0 ? $"  読み取れなかった項目: {result.Skipped:N0} 件" : ""), result.Skipped > 0);
        }
        catch (OperationCanceledException) { ProgressState.Text = "キャンセル"; Status("インデックス作成をキャンセルしました。"); }
        catch (Exception ex) { ProgressState.Text = "エラー"; Status("インデックスを作成できません: " + ex.Message, true); }
        finally { progressTimer.Stop(); searchWatch.Stop(); UpdateProgress(false); searchCancellation = null; cancellation.Dispose(); indexing = false; IndexButton.Content = "インデックス作成"; SearchButton.IsEnabled = true; }
    }

    void SetInitialSize()
    {
        uint dpi = GetDpiForWindow(WindowNative.GetWindowHandle(this));
        double scale = dpi > 0 ? dpi / 96.0 : 1;
        int width = (int)(1360 * scale), height = (int)(820 * scale);
        DisplayArea? area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        if (area is null) { AppWindow.Resize(new SizeInt32(width, height)); return; }
        RectInt32 work = area.WorkArea; width = Math.Min(width, work.Width); height = Math.Min(height, work.Height);
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
    }
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    void Status(string message, bool persistent = false) { statusTimer.Stop(); StatusText.Text = message; statusTimer.Start(); }
    void SelectAll_Click(object sender, RoutedEventArgs e) { bool selected = SelectAll.IsChecked == true; foreach (CheckBox check in presetChecks) check.IsChecked = selected; }
    void Preset_Changed(object sender, RoutedEventArgs e) { SelectAll.IsChecked = presetChecks.All(x => x.IsChecked == true); }
    void BrowseRoot_Click(object sender, RoutedEventArgs e) => ShowPicker(RootPath);
    void BrowseExclude_Click(object sender, RoutedEventArgs e) => ShowPicker(ExcludePath);
    void ShowPicker(TextBox target)
    {
        string initial = Directory.Exists(target.Text) ? target.Text : RootPath.Text;
        EmbeddedFileBrowser picker = new(initial, true, false);
        picker.Selected += paths => { target.Text = paths[0]; ClosePicker(); };
        picker.Cancelled += ClosePicker;
        PickerOverlay.Children.Clear(); PickerOverlay.Children.Add(picker); Workspace.Visibility = Visibility.Collapsed; StatusBar.Visibility = Visibility.Collapsed; PickerOverlay.Visibility = Visibility.Visible;
    }
    void ClosePicker() { PickerOverlay.Visibility = Visibility.Collapsed; PickerOverlay.Children.Clear(); Workspace.Visibility = Visibility.Visible; StatusBar.Visibility = Visibility.Visible; }
    void UpdateProgress(bool running)
    {
        if (progress is not SearchProgress current) return;
        DrainResults(current, 500);
        if (running)
        {
            string message = Spinner[spinnerIndex++ % Spinner.Length] + (indexing ? " インデックス作成中..." : " 検索中...");
            StatusText.Text = message;
            ProgressState.Text = message;
        }
        string location = Volatile.Read(ref current.Location);
        if (location != displayedLocation)
        {
            displayedLocation = location;
            ProgressLocation.Text = location.Length == 0 ? "—" : InsertWrapOpportunities(location);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ProgressLocation, location);
        }
        ProgressFolders.Text = Interlocked.Read(ref current.Folders).ToString("N0");
        ProgressFiles.Text = Interlocked.Read(ref current.Files).ToString("N0");
        ProgressMatches.Text = Interlocked.Read(ref current.Matches).ToString("N0");
        ProgressSkipped.Text = Interlocked.Read(ref current.Skipped).ToString("N0");
        ProgressElapsed.Text = $"{searchWatch?.Elapsed.TotalSeconds ?? 0:F1} 秒";
    }
    static string InsertWrapOpportunities(string text)
    {
        StringBuilder result = new();
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext()) { if (result.Length > 0) result.Append('\u200B'); result.Append(elements.GetTextElement()); }
        return result.ToString();
    }
    void DrainResults(SearchProgress current, int limit)
    {
        while (limit-- > 0 && current.Pending.TryDequeue(out SearchResult? result))
        {
            allResults.Add(result);
            if (sortColumn.Length == 0) displayedResults.Add(result);
            else
            {
                int low = 0, high = displayedResults.Count;
                while (low < high) { int middle = (low + high) / 2; if (CompareResults(displayedResults[middle], result) <= 0) low = middle + 1; else high = middle; }
                displayedResults.Insert(low, result);
            }
        }
    }
    void AddExclude_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = ExcludePath.Text.Trim().Trim('"').Replace('/', '\\');
            _ = new ExclusionRule(path);
            if (ExcludedList.Items.OfType<ListViewItem>().Any(x => string.Equals((string)x.Tag, path, StringComparison.OrdinalIgnoreCase))) { Status("このフォルダーは追加済みです。"); return; }
            ListViewItem item = new() { Content = path, Tag = path };
            MenuFlyout menu = new(); MenuFlyoutItem remove = new() { Text = "削除", Icon = new FontIcon { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"), Glyph = "\uE74D" } };
            remove.Click += (_, _) => { ExcludedList.Items.Remove(item); Status("除外フォルダーを削除しました。"); };
            menu.Items.Add(remove); item.ContextFlyout = menu; ExcludedList.Items.Add(item); ExcludePath.Text = ""; Status("除外フォルダーを追加しました。");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { Status("フォルダーのパスを確認してください: " + ex.Message, true); }
    }
    async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (searchCancellation is not null) { searchCancellation.Cancel(); return; }
        string root = RootPath.Text.Trim().Trim('"'), query = Query.Text;
        if (!Directory.Exists(root)) { Status("検索フォルダーを指定してください。", true); return; }
        if (string.IsNullOrWhiteSpace(query)) { Status("検索語を入力してください。", true); return; }
        Regex? regex = null;
        try { if (RegexCheck.IsChecked == true) regex = new Regex(query, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1)); }
        catch (ArgumentException ex) { Status("正規表現が正しくありません: " + ex.Message, true); return; }
        string[] ruleValues = ExcludedList.Items.OfType<ListViewItem>().Select(x => (string)x.Tag).ToArray();
        ExclusionRule[] excluded = ruleValues.Select(x => new ExclusionRule(x)).ToArray();
        HashSet<string> names = new(presetChecks.Where(x => x.IsChecked == true).Select(x => (string)x.Content), StringComparer.OrdinalIgnoreCase);
        string exclusions = ExclusionSignature(ruleValues, names);
        bool contents = ContentSearch.IsOn; CancellationTokenSource cancellation = new(); searchCancellation = cancellation;
        FileIndex? index = fileIndex;
        bool useIndex = index is not null && index.Exclusions == exclusions && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), index.Root, StringComparison.OrdinalIgnoreCase);
        SearchProgress current = new(); progress = current; spinnerIndex = 0; searchWatch = Stopwatch.StartNew();
        SearchButtonLabel.Text = "キャンセル"; SearchIcon.Visibility = Visibility.Collapsed; IndexButton.IsEnabled = false; allResults.Clear(); displayedResults.Clear(); sortColumn = ""; UpdateHeaders(); statusTimer.Stop(); UpdateProgress(true); progressTimer.Start();
        try
        {
            int skipped = await Task.Run(() => useIndex ? SearchIndex(index!, query, regex, contents, excluded, names, current, cancellation.Token) : Search(root, query, regex, contents, excluded, names, current, cancellation.Token));
            DrainResults(current, int.MaxValue);
            ProgressState.Text = "検索完了";
            Status($"検索完了: {allResults.Count:N0} 件  ({searchWatch.Elapsed.TotalSeconds:F2} 秒)  {(useIndex ? "インデックス使用" : "通常走査")}" + (skipped > 0 ? $"  読み取れなかった項目: {skipped:N0} 件" : ""), skipped > 0);
        }
        catch (OperationCanceledException) { ProgressState.Text = "キャンセル"; Status("検索をキャンセルしました。"); }
        catch (RegexMatchTimeoutException) { ProgressState.Text = "エラー"; Status("正規表現の処理がタイムアウトしました。検索条件を見直してください。", true); }
        catch (Exception ex) { ProgressState.Text = "エラー"; Status("検索できません: " + ex.Message, true); }
        finally { progressTimer.Stop(); searchWatch.Stop(); DrainResults(current, int.MaxValue); UpdateProgress(false); searchCancellation = null; cancellation.Dispose(); SearchButtonLabel.Text = "検索"; SearchIcon.Visibility = Visibility.Visible; IndexButton.IsEnabled = true; }
    }
    static int SearchIndex(FileIndex index, string query, Regex? regex, bool contents, ExclusionRule[] excluded, HashSet<string> names, SearchProgress progress, CancellationToken token)
    {
        bool Match(string text) => regex is null ? text.Contains(query, StringComparison.OrdinalIgnoreCase) : regex.IsMatch(text);
        Dictionary<string, bool> allowed = new(StringComparer.OrdinalIgnoreCase);
        bool Allowed(string directory)
        {
            if (allowed.TryGetValue(directory, out bool value)) return value;
            if (string.Equals(directory, index.Root, StringComparison.OrdinalIgnoreCase)) value = !excluded.Any(x => x.Matches(index.Root, directory));
            else { string? parent = Path.GetDirectoryName(directory); value = parent is not null && Allowed(parent) && !names.Contains(Path.GetFileName(directory)) && !excluded.Any(x => x.Matches(index.Root, directory)); }
            allowed[directory] = value; Interlocked.Increment(ref progress.Folders); return value;
        }
        int skipped = 0;
        foreach (SearchResult file in index.Files)
        {
            token.ThrowIfCancellationRequested();
            if (!Allowed(file.Folder)) continue;
            Volatile.Write(ref progress.Location, file.Folder); Interlocked.Increment(ref progress.Files);
            try
            {
                if (contents ? FileMatches(file.Path, Match, token) : Match(file.Name)) { progress.Pending.Enqueue(file); Interlocked.Increment(ref progress.Matches); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { skipped++; Interlocked.Increment(ref progress.Skipped); }
        }
        return skipped;
    }
    static int Search(string root, string query, Regex? regex, bool contents, ExclusionRule[] excluded, HashSet<string> names, SearchProgress progress, CancellationToken token)
    {
        root = Path.GetFullPath(root); List<string> files = []; Stack<string> pending = new(); pending.Push(root); int skipped = 0;
        bool Match(string text) => regex is null ? text.Contains(query, StringComparison.OrdinalIgnoreCase) : regex.IsMatch(text);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested(); string directory = pending.Pop();
            if (excluded.Any(x => x.Matches(root, directory))) continue;
            Volatile.Write(ref progress.Location, directory); Interlocked.Increment(ref progress.Folders);
            try
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        FileAttributes attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.Directory) != 0) { if ((attributes & FileAttributes.ReparsePoint) == 0 && !names.Contains(Path.GetFileName(path))) pending.Push(path); continue; }
                        if (contents) files.Add(path);
                        else { Interlocked.Increment(ref progress.Files); if (Match(Path.GetFileName(path))) { FileInfo file = new(path); progress.Pending.Enqueue(new(path, file.Name, directory, file.LastWriteTime, file.Length)); Interlocked.Increment(ref progress.Matches); } }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { skipped++; Interlocked.Increment(ref progress.Skipped); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { skipped++; Interlocked.Increment(ref progress.Skipped); }
        }
        if (contents)
        {
            Parallel.ForEach(files, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8) }, path =>
            {
                Volatile.Write(ref progress.Location, path);
                try { if (FileMatches(path, Match, token)) { FileInfo file = new(path); progress.Pending.Enqueue(new(path, file.Name, file.DirectoryName ?? "", file.LastWriteTime, file.Length)); Interlocked.Increment(ref progress.Matches); } }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Interlocked.Increment(ref skipped); Interlocked.Increment(ref progress.Skipped); }
                finally { Interlocked.Increment(ref progress.Files); }
            });
        }
        return skipped;
    }
    static bool FileMatches(string path, Func<string, bool> match, CancellationToken token)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        using StreamReader reader = new(stream, Encoding.UTF8, true, 65536);
        string? line;
        while ((line = reader.ReadLine()) is not null) { token.ThrowIfCancellationRequested(); if (line.Contains('\0')) return false; if (match(line)) return true; }
        return false;
    }
    int CompareResults(SearchResult left, SearchResult right)
    {
        int value = sortColumn switch { "folder" => StringComparer.CurrentCultureIgnoreCase.Compare(left.Folder, right.Folder), "date" => left.Modified.CompareTo(right.Modified), "size" => left.Size.CompareTo(right.Size), _ => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name) };
        return ascending ? value : -value;
    }
    void UpdateHeaders()
    {
        string Mark(string column) => sortColumn == column ? ascending ? " ▲" : " ▼" : "";
        NameHeader.Content = "名前" + Mark("name"); FolderHeader.Content = "フォルダー" + Mark("folder"); DateHeader.Content = "更新日時" + Mark("date"); SizeHeader.Content = "サイズ" + Mark("size");
    }
    void Sort(string column)
    {
        if (sortColumn == column) ascending = !ascending; else { sortColumn = column; ascending = true; }
        List<SearchResult> sorted = displayedResults.ToList(); sorted.Sort(CompareResults); displayedResults.Clear(); foreach (SearchResult item in sorted) displayedResults.Add(item); UpdateHeaders();
    }
    void NameHeader_Click(object sender, RoutedEventArgs e) => Sort("name");
    void FolderHeader_Click(object sender, RoutedEventArgs e) => Sort("folder");
    void DateHeader_Click(object sender, RoutedEventArgs e) => Sort("date");
    void SizeHeader_Click(object sender, RoutedEventArgs e) => Sort("size");
    void Column_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is ColumnResizeThumb { Tag: string tag } && int.TryParse(tag, out int index)) ((ColumnWidths)Application.Current.Resources["ColumnWidths"]).Resize(index, e.HorizontalChange);
    }
    void Column_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!((ColumnWidths)Application.Current.Resources["ColumnWidths"]).Save()) Status("列幅を保存できませんでした。");
    }
    void ResultIcon_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ContentControl { DataContext: SearchResult result } control) control.Content = ShellFileIcons.Create(result.Path, false);
    }
    void ResultIcon_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs e)
    {
        if (sender is ContentControl control) control.Content = e.NewValue is SearchResult result ? ShellFileIcons.Create(result.Path, false) : null;
    }
    void Results_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not SearchResult result) { args.ItemContainer.ContextFlyout = null; return; }
        MenuFlyout menu = new();
        MenuFlyoutItem openLocation = new()
        {
            Text = "場所を開く",
            Tag = result,
            Icon = new FontIcon { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"), Glyph = "\uE8B7" }
        };
        MenuFlyoutItem copyPath = new()
        {
            Text = "パスをコピー",
            Tag = result,
            Icon = new FontIcon { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"), Glyph = "\uE8C8" }
        };
        openLocation.Click += OpenLocation_Click; copyPath.Click += CopyPath_Click;
        menu.Items.Add(openLocation); menu.Items.Add(copyPath); args.ItemContainer.ContextFlyout = menu;
    }
    void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: SearchResult result }) return;
        try
        {
            DataPackage data = new(); data.SetText(result.Path); Clipboard.SetContent(data); Clipboard.Flush();
            Status("パスをコピーしました。");
        }
        catch (Exception ex) { Status("パスをコピーできません: " + ex.Message); }
    }
    void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: SearchResult result }) return;
        try
        {
            if (!File.Exists(result.Path)) { Status("ファイルが見つかりません。"); return; }
            ProcessStartInfo start = new("explorer.exe");
            start.ArgumentList.Add("/select,"); start.ArgumentList.Add(result.Path);
            Process.Start(start);
        }
        catch (Exception ex) { Status("場所を開けません: " + ex.Message); }
    }
    void Results_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Results.SelectedItem is not SearchResult result) return;
        try { Process.Start(new ProcessStartInfo(result.Path) { UseShellExecute = true }); }
        catch (Exception ex) { Status("ファイルを開けません: " + ex.Message, true); }
    }
}
