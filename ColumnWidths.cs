using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.UI.Xaml;

namespace Seeker;

public sealed class ColumnWidths : INotifyPropertyChanged
{
    static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Seeker", "column-widths.json");
    double[] widths = [220, 420, 160, 100];
    public GridLength Name => new(widths[0]);
    public GridLength Folder => new(widths[1]);
    public GridLength Date => new(widths[2]);
    public GridLength Size => new(widths[3]);
    public double Total => widths.Sum();
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Resize(int index, double delta)
    {
        if (index < 0 || index >= widths.Length) return;
        widths[index] = Math.Clamp(widths[index] + delta, 70, 2000);
        Notify();
    }
    public void Load()
    {
        try
        {
            double[]? saved = JsonSerializer.Deserialize<double[]>(File.ReadAllText(SettingsPath));
            if (saved is { Length: 4 } && saved.All(x => double.IsFinite(x) && x >= 70 && x <= 2000)) widths = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        Notify();
    }
    public bool Save()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!); File.WriteAllText(SettingsPath, JsonSerializer.Serialize(widths)); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    void Notify([CallerMemberName] string? ignored = null)
    {
        foreach (string property in new[] { nameof(Name), nameof(Folder), nameof(Date), nameof(Size), nameof(Total) }) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
