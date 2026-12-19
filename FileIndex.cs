using System.Text;

namespace Seeker;

internal sealed class FileIndex
{
    const int Version = 2;
    static readonly string Store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Seeker", "index.dat");
    public string Root { get; }
    public DateTime Created { get; }
    public string Exclusions { get; }
    public List<MainWindow.SearchResult> Files { get; }
    FileIndex(string root, DateTime created, string exclusions, List<MainWindow.SearchResult> files) { Root = root; Created = created; Exclusions = exclusions; Files = files; }

    public static FileIndex? Load()
    {
        if (!File.Exists(Store)) return null;
        using FileStream stream = new(Store, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        using BinaryReader reader = new(stream, Encoding.UTF8);
        if (reader.ReadInt32() != Version) throw new InvalidDataException("インデックスの形式が対応していません。");
        string root = reader.ReadString(); DateTime created = DateTime.FromBinary(reader.ReadInt64()); string exclusions = reader.ReadString();
        int count = reader.ReadInt32();
        if (count < 0 || count > stream.Length / 10) throw new InvalidDataException("インデックスが壊れています。");
        List<MainWindow.SearchResult> files = new(count);
        for (int i = 0; i < count; i++)
        {
            string path = reader.ReadString();
            files.Add(new(path, Path.GetFileName(path), Path.GetDirectoryName(path) ?? "", DateTime.FromBinary(reader.ReadInt64()), reader.ReadInt64()));
        }
        if (stream.Position != stream.Length) throw new InvalidDataException("インデックスが壊れています。");
        return new(root, created, exclusions, files);
    }

    public static (FileIndex Index, int Skipped) Create(string root, string exclusions, ExclusionRule[] rules, HashSet<string> names, CancellationToken token, Action<string> location)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        List<MainWindow.SearchResult> files = []; Stack<string> pending = new(); pending.Push(root); int skipped = 0;
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested(); string directory = pending.Pop();
            if (rules.Any(x => x.Matches(root, directory))) continue;
            location(directory);
            try
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        FileAttributes attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.Directory) != 0) { if ((attributes & FileAttributes.ReparsePoint) == 0 && !names.Contains(Path.GetFileName(path))) pending.Push(path); }
                        else { FileInfo info = new(path); files.Add(new(path, info.Name, directory, info.LastWriteTime, info.Length)); }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { skipped++; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { skipped++; }
        }
        token.ThrowIfCancellationRequested();
        DateTime created = DateTime.Now;
        Directory.CreateDirectory(Path.GetDirectoryName(Store)!);
        string temp = Store + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan))
            using (BinaryWriter writer = new(stream, Encoding.UTF8))
            {
                writer.Write(Version); writer.Write(root); writer.Write(created.ToBinary()); writer.Write(exclusions); writer.Write(files.Count);
                foreach (var file in files) { token.ThrowIfCancellationRequested(); writer.Write(file.Path); writer.Write(file.Modified.ToBinary()); writer.Write(file.Size); }
            }
            token.ThrowIfCancellationRequested(); File.Move(temp, Store, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return (new(root, created, exclusions, files), skipped);
    }
}
