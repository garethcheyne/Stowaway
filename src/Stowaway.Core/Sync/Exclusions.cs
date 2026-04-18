using System.Text.RegularExpressions;

namespace Stowaway.Core.Sync;

[Flags]
public enum ExclusionPreset
{
    None = 0,
    NodeJs      = 1 << 0,
    DotNet      = 1 << 1,
    Python      = 1 << 2,
    Rust        = 1 << 3,
    Go          = 1 << 4,
    Java        = 1 << 5,
    Ruby        = 1 << 6,
    Php         = 1 << 7,
    IdeEditor   = 1 << 8,
    Git         = 1 << 9,
    LogsAndTemp = 1 << 10,
    Os          = 1 << 11,

    DeveloperDefaults =
        NodeJs | DotNet | Python | Rust | Java | IdeEditor | Git | LogsAndTemp | Os,
}

/// <summary>
/// Presets expand into glob patterns. The sync engine matches these against both directory and file paths
/// (relative to the folder root, using forward slashes). A leading directory-name match causes the
/// walker to skip descending into that directory entirely — critical for things like node_modules.
/// </summary>
public static class ExclusionPresets
{
    public static readonly IReadOnlyDictionary<ExclusionPreset, string[]> Patterns =
        new Dictionary<ExclusionPreset, string[]>
        {
            [ExclusionPreset.NodeJs] = new[]
            {
                "**/node_modules/**", "**/node_modules",
                "**/.next/**", "**/.nuxt/**", "**/.svelte-kit/**",
                "**/dist/**", "**/.turbo/**", "**/.parcel-cache/**",
                "**/.yarn/cache/**", "**/.pnpm-store/**",
                "**/bower_components/**",
                "**/*.tsbuildinfo",
            },
            [ExclusionPreset.DotNet] = new[]
            {
                "**/bin/**", "**/obj/**",
                "**/*.user",
                "**/packages/**",
                "**/.vs/**",
                "**/TestResults/**",
                "**/artifacts/**",
            },
            [ExclusionPreset.Python] = new[]
            {
                "**/__pycache__/**",
                "**/*.pyc", "**/*.pyo",
                "**/.venv/**", "**/venv/**", "**/env/**",
                "**/.pytest_cache/**", "**/.mypy_cache/**",
                "**/.ruff_cache/**", "**/.tox/**",
                "**/*.egg-info/**",
                "**/site-packages/**",
            },
            [ExclusionPreset.Rust] = new[]
            {
                "**/target/**",
            },
            [ExclusionPreset.Go] = new[]
            {
                "**/vendor/**",
            },
            [ExclusionPreset.Java] = new[]
            {
                "**/.gradle/**",
                "**/build/**",
                "**/out/**",
                "**/*.class",
            },
            [ExclusionPreset.Ruby] = new[]
            {
                "**/.bundle/**",
                "**/vendor/bundle/**",
            },
            [ExclusionPreset.Php] = new[]
            {
                "**/vendor/**",
            },
            [ExclusionPreset.IdeEditor] = new[]
            {
                "**/.vscode/**", "**/.idea/**", "**/.history/**",
                "**/*.swp", "**/*.swo",
            },
            [ExclusionPreset.Git] = new[]
            {
                "**/.git/**",
            },
            [ExclusionPreset.LogsAndTemp] = new[]
            {
                "**/logs/**", "**/*.log",
                "**/tmp/**", "**/temp/**",
                "**/*.tmp", "**/*.cache",
                "**/.sass-cache/**",
            },
            [ExclusionPreset.Os] = new[]
            {
                "**/.DS_Store", "**/Thumbs.db", "**/desktop.ini",
            },
        };

    public static IEnumerable<string> Expand(ExclusionPreset presets)
    {
        foreach (var kv in Patterns)
        {
            if ((presets & kv.Key) != 0)
                foreach (var p in kv.Value) yield return p;
        }
    }
}

/// <summary>
/// Compiled glob matcher. Supports ** (any depth), * (single segment, no slash), ? (single char).
/// Paths supplied to Match should be relative to the folder root and use forward slashes.
/// </summary>
public sealed class GlobMatcher
{
    private readonly List<Regex> _regexes;
    private readonly List<string> _dirShortCircuits; // exact directory-name shortcuts (e.g. "node_modules")

    public GlobMatcher(IEnumerable<string> patterns)
    {
        _regexes = new();
        _dirShortCircuits = new();
        foreach (var p in patterns)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;

            // Fast-path: pattern of form "**/NAME/**" or "**/NAME" -> skip any dir named NAME.
            var m = Regex.Match(p, @"^\*\*/([^/*?]+)(?:/\*\*)?$");
            if (m.Success) _dirShortCircuits.Add(m.Groups[1].Value);

            _regexes.Add(new Regex("^" + GlobToRegex(p) + "$",
                RegexOptions.IgnoreCase | RegexOptions.Compiled));
        }
    }

    public bool ShouldSkipDirectory(string dirName, string relDirPath)
    {
        if (_dirShortCircuits.Contains(dirName, StringComparer.OrdinalIgnoreCase))
            return true;
        // Match as a directory path (append /) so **/foo/** matches.
        var probe = relDirPath.Length == 0 ? dirName + "/" : relDirPath + "/";
        foreach (var r in _regexes)
            if (r.IsMatch(probe)) return true;
        return false;
    }

    public bool IsExcluded(string relativePath)
    {
        foreach (var r in _regexes)
            if (r.IsMatch(relativePath)) return true;
        return false;
    }

    private static string GlobToRegex(string glob)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < glob.Length; i++)
        {
            char c = glob[i];
            if (c == '*')
            {
                if (i + 1 < glob.Length && glob[i + 1] == '*')
                {
                    // ** — match any chars including / . Also swallow a trailing / so "**/" works.
                    sb.Append(".*");
                    i++;
                    if (i + 1 < glob.Length && glob[i + 1] == '/') i++;
                }
                else
                {
                    sb.Append("[^/]*");
                }
            }
            else if (c == '?') sb.Append("[^/]");
            else if (c == '/') sb.Append('/');
            else if ("\\.+()[]{}|^$".IndexOf(c) >= 0) sb.Append('\\').Append(c);
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
