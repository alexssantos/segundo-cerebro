namespace ObsidianRag.Server.Vault;

/// <summary>Decides which repository files are notes worth indexing.</summary>
public sealed class PathFilter(IEnumerable<string> excludedPrefixes)
{
    private readonly string[] _excluded = excludedPrefixes
        .Select(p => p.Replace('\\', '/').Trim().TrimStart('/'))
        .Where(p => p.Length > 0)
        .ToArray();

    public bool IsIndexable(string path)
    {
        path = path.Replace('\\', '/');
        if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) return false;
        if (path.Split('/').Any(segment => segment.StartsWith('.'))) return false;
        return !_excluded.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}
