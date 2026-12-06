using System.Text.RegularExpressions;

namespace Seeker;

// A name matches at any depth; a relative path is anchored at the search root.
internal sealed class ExclusionRule
{
    readonly Regex pattern;
    readonly bool nameOnly;
    readonly bool absolute;

    public ExclusionRule(string value)
    {
        string normalized = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"')).Replace('/', '\\');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new ArgumentException("フォルダー名またはパスを入力してください。");
        if (normalized.Length >= 2 && normalized[1] == ':' && !Path.IsPathFullyQualified(normalized))
            throw new ArgumentException("ドライブを含む場合は絶対パスを指定してください。");
        normalized = Path.TrimEndingDirectorySeparator(normalized);
        absolute = Path.IsPathFullyQualified(normalized);
        nameOnly = !absolute && !normalized.Contains('\\');
        string expression = Regex.Escape(normalized).Replace("\\*", "[^\\\\]*").Replace("\\?", "[^\\\\]");
        // Absolute patterns also match descendants if the search starts below an excluded folder.
        if (absolute && !normalized.EndsWith('\\')) expression += "(?:\\\\.*)?";
        else if (absolute) expression += ".*";
        pattern = new Regex("\\A" + expression + "\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    }

    public bool Matches(string root, string directory)
    {
        string candidate = nameOnly ? Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)) : absolute ? directory : Path.GetRelativePath(root, directory);
        return pattern.IsMatch(candidate.Replace('/', '\\'));
    }
}
