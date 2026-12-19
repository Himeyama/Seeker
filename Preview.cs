using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Windows.Media.Core;
using Windows.Storage;

namespace Seeker;

public sealed partial class MainWindow
{
    const string EditorUrl = "https://seeker-editor.local/index.html";
    static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp" };
    static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".wmv", ".avi", ".mov", ".mkv" };
    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".jsonl", ".xml", ".xaml", ".html", ".htm", ".css", ".js", ".ts", ".jsx", ".tsx", ".cs", ".csproj", ".sln", ".py", ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".sh", ".yml", ".yaml", ".toml", ".ini", ".cfg", ".conf", ".config", ".sql", ".c", ".h", ".cpp", ".hpp", ".java", ".rs", ".go", ".svg", ".gitignore", ".editorconfig" };
    int previewGeneration;
    bool previewClosed;
    bool editorReady;
    Task? editorInitialization;
    string editorText = "";
    string editorLanguage = "plaintext";

    async void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int generation = ++previewGeneration;
        ResetPreview();
        if (Results.SelectedItem is not SearchResult result) return;
        string path = result.Path;
        string extension = Path.GetExtension(path);
        PreviewMessage.Text = "読み込み中...";
        try
        {
            if (ImageExtensions.Contains(extension))
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(path);
                using Windows.Storage.Streams.IRandomAccessStream stream = await file.OpenReadAsync();
                BitmapImage image = new(); await image.SetSourceAsync(stream);
                if (generation != previewGeneration || previewClosed) return;
                PreviewImage.Source = image; ShowPreview(PreviewImage);
            }
            else if (VideoExtensions.Contains(extension))
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(path);
                if (generation != previewGeneration || previewClosed) return;
                PreviewVideo.Source = MediaSource.CreateFromStorageFile(file); ShowPreview(PreviewVideo);
            }
            else if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                await PreviewPdf.EnsureCoreWebView2Async();
                if (generation != previewGeneration || previewClosed) return;
                PreviewPdf.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
                PreviewPdf.CoreWebView2.Navigate(new Uri(path).AbsoluteUri); ShowPreview(PreviewPdf);
            }
            else if (TextExtensions.Contains(extension) || TextExtensions.Contains(Path.GetFileName(path)))
            {
                string? text = await Task.Run(() => ReadPreviewText(path));
                if (generation != previewGeneration || previewClosed) return;
                if (text is null) { PreviewMessage.Text = "バイナリファイルは表示できません。"; return; }
                editorText = text; editorLanguage = LanguageFor(extension);
                editorInitialization ??= InitializeEditorAsync();
                await editorInitialization;
                if (generation != previewGeneration || previewClosed) return;
                SendEditorText(); ShowPreview(PreviewText);
            }
            else PreviewMessage.Text = "このファイルはプレビューできません。";
        }
        catch (Exception ex)
        {
            if (generation == previewGeneration && !previewClosed) PreviewMessage.Text = "プレビューできません: " + ex.Message;
        }
    }

    void ResetPreview()
    {
        PreviewImage.Visibility = Visibility.Collapsed; PreviewImage.Source = null;
        PreviewVideo.Visibility = Visibility.Collapsed; PreviewVideo.MediaPlayer?.Pause(); PreviewVideo.Source = null;
        PreviewPdf.Visibility = Visibility.Collapsed;
        if (PreviewPdf.CoreWebView2 is not null) PreviewPdf.CoreWebView2.Navigate("about:blank");
        PreviewText.Visibility = Visibility.Collapsed; editorText = ""; SendEditorText();
        PreviewMessage.Text = "ファイルを選択してください。"; PreviewMessage.Visibility = Visibility.Visible;
    }
    void ShowPreview(UIElement element) { PreviewMessage.Visibility = Visibility.Collapsed; element.Visibility = Visibility.Visible; }

    async Task InitializeEditorAsync()
    {
        await PreviewText.EnsureCoreWebView2Async();
        if (previewClosed) return;
        CoreWebView2 core = PreviewText.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping("seeker-editor.local", Path.Combine(AppContext.BaseDirectory, "Web"), CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, args) => { if (args.Uri == EditorUrl) editorReady = false; else args.Cancel = true; };
        core.WebMessageReceived += (_, args) =>
        {
            if (args.Source != EditorUrl) return;
            using JsonDocument message = JsonDocument.Parse(args.WebMessageAsJson);
            if (message.RootElement.TryGetProperty("type", out JsonElement type) && type.GetString() == "ready") { editorReady = true; SendEditorText(); }
        };
        core.Navigate(EditorUrl);
    }
    void SendEditorText()
    {
        if (!editorReady || previewClosed || PreviewText.CoreWebView2 is null) return;
        PreviewText.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "setText", text = editorText, language = editorLanguage, dark = ((FrameworkElement)Content).ActualTheme == ElementTheme.Dark }));
    }
    static string? ReadPreviewText(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        if (stream.Length > 4 * 1024 * 1024) throw new InvalidOperationException("テキストは 4 MiB 以下のファイルに対応しています。");
        using StreamReader reader = new(stream, new UTF8Encoding(false, true), true);
        string text = reader.ReadToEnd();
        return text.Any(c => c == '\0' || (char.IsControl(c) && c != '\r' && c != '\n' && c != '\t' && c != '\f')) ? null : text;
    }
    static string LanguageFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".cs" => "csharp", ".js" or ".jsx" => "javascript", ".ts" or ".tsx" => "typescript", ".json" or ".jsonl" => "json", ".html" or ".htm" => "html", ".xml" or ".xaml" or ".csproj" or ".svg" => "xml", ".css" => "css", ".py" => "python", ".md" => "markdown", ".yml" or ".yaml" => "yaml", ".sql" => "sql", ".ps1" or ".psm1" => "powershell", ".c" or ".h" or ".cpp" or ".hpp" => "cpp", ".java" => "java", ".rs" => "rust", ".go" => "go", ".sh" => "shell", _ => "plaintext"
    };
    void ClosePreview(object sender, WindowEventArgs args)
    {
        previewClosed = true; ++previewGeneration;
        PreviewVideo.MediaPlayer?.Pause(); PreviewVideo.Source = null;
        PreviewPdf.Close(); PreviewText.Close();
    }
}
