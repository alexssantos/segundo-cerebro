using System.Text.RegularExpressions;
using YamlDotNet.Serialization;

namespace ObsidianRag.Server.Vault;

public sealed record Section(string HeadingPath, string Body);

public sealed record ParsedNote(
    string Path,
    string Title,
    IReadOnlyDictionary<string, object?> Frontmatter,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Links,
    IReadOnlyList<Section> Sections,
    string Content,
    bool Excluded,
    DateTimeOffset? DeclaredDate);

/// <summary>Parses Obsidian-flavoured Markdown: YAML frontmatter, #tags, [[wikilinks]] and the heading tree.</summary>
public static partial class MarkdownParser
{
    private static readonly IDeserializer Yaml = new DeserializerBuilder().IgnoreUnmatchedProperties().Build();

    [GeneratedRegex(@"^(#{1,6})\s+(.+?)\s*#*\s*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"!?\[\[([^\]\|#\^]+)(?:[#\^][^\]\|]*)?(?:\|[^\]]*)?\]\]")]
    private static partial Regex WikiLinkRegex();

    [GeneratedRegex(@"(?<=^|[\s(,;])#([\p{L}\p{N}_/\-]*[\p{L}_/\-][\p{L}\p{N}_/\-]*)")]
    private static partial Regex InlineTagRegex();

    [GeneratedRegex(@"`[^`\n]*`")]
    private static partial Regex InlineCodeRegex();

    public static ParsedNote Parse(string path, string text)
    {
        text = text.Replace("\r\n", "\n").TrimStart('﻿');
        var (frontmatter, body) = SplitFrontmatter(text);
        if (path.EndsWith(".excalidraw.md", StringComparison.OrdinalIgnoreCase))
        {
            body = ExcalidrawText(body);
            text = body; // store the readable part only, not the compressed drawing
        }

        var tags = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in ReadStringList(frontmatter, "tags").Concat(ReadStringList(frontmatter, "tag")))
            tags.Add(t.TrimStart('#'));

        var links = new List<string>();
        var seenLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sections = new List<Section>();
        var headingStack = new List<(int Level, string Text)>();
        var current = new System.Text.StringBuilder();
        string? firstH1 = null;
        var inFence = false;
        string fenceMarker = "";

        void Flush()
        {
            var bodyText = current.ToString().Trim();
            var headingPath = string.Join(" > ", headingStack.Select(h => h.Text));
            if (bodyText.Length > 0)
                sections.Add(new Section(headingPath, bodyText));
            current.Clear();
        }

        foreach (var rawLine in body.Split('\n'))
        {
            var trimmed = rawLine.TrimStart();
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                var marker = trimmed[..3];
                if (!inFence) { inFence = true; fenceMarker = marker; }
                else if (marker == fenceMarker) inFence = false;
                current.AppendLine(rawLine);
                continue;
            }

            if (!inFence)
            {
                var heading = HeadingRegex().Match(rawLine);
                if (heading.Success)
                {
                    Flush();
                    var level = heading.Groups[1].Value.Length;
                    var headingText = heading.Groups[2].Value.Trim();
                    firstH1 ??= level == 1 ? headingText : null;
                    headingStack.RemoveAll(h => h.Level >= level);
                    headingStack.Add((level, headingText));
                    continue;
                }

                var scan = InlineCodeRegex().Replace(rawLine, "");
                foreach (Match m in WikiLinkRegex().Matches(scan))
                {
                    var target = m.Groups[1].Value.Trim();
                    if (target.Length > 0 && seenLinks.Add(target)) links.Add(target);
                }
                foreach (Match m in InlineTagRegex().Matches(scan))
                    tags.Add(m.Groups[1].Value);
            }

            current.AppendLine(rawLine);
        }
        Flush();

        var fileName = System.IO.Path.GetFileNameWithoutExtension(path);
        var title = ReadString(frontmatter, "title") ?? firstH1 ?? fileName;
        var excluded = IsFalse(frontmatter, "rag");
        var declared = ReadDate(frontmatter, "updated") ?? ReadDate(frontmatter, "modified") ?? ReadDate(frontmatter, "date");

        return new ParsedNote(path, title, frontmatter, tags.ToList(), links, sections, text, excluded, declared);
    }

    [GeneratedRegex(@"\s\^[A-Za-z0-9_-]{6,}$", RegexOptions.Multiline)]
    private static partial Regex BlockIdRegex();

    /// <summary>
    /// Obsidian Excalidraw files keep the drawing as compressed JSON after "## Drawing". Only the
    /// "## Text Elements" (and "## Element Links") sections are worth indexing.
    /// </summary>
    internal static string ExcalidrawText(string body)
    {
        var start = body.IndexOf("## Text Elements", StringComparison.Ordinal);
        if (start < 0) return "";
        var end = body.Length;
        foreach (var marker in (string[])["\n## Embedded Files", "\n%%", "\n## Drawing"])
        {
            var i = body.IndexOf(marker, start, StringComparison.Ordinal);
            if (i >= 0 && i < end) end = i;
        }
        return BlockIdRegex().Replace(body[start..end], "").Trim() + "\n";
    }

    private static (Dictionary<string, object?> Frontmatter, string Body) SplitFrontmatter(string text)
    {
        var empty = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (!text.StartsWith("---\n")) return (empty, text);

        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0) return (empty, text);

        var yaml = text[4..end];
        var afterMarker = text.IndexOf('\n', end + 4);
        var body = afterMarker < 0 ? "" : text[(afterMarker + 1)..];
        try
        {
            var parsed = Yaml.Deserialize<Dictionary<string, object?>>(yaml) ?? [];
            return (new Dictionary<string, object?>(parsed, StringComparer.OrdinalIgnoreCase), body);
        }
        catch (YamlDotNet.Core.YamlException)
        {
            // Broken frontmatter should not stop indexing; keep the text, drop the metadata.
            return (empty, body);
        }
    }

    private static IEnumerable<string> ReadStringList(IReadOnlyDictionary<string, object?> fm, string key)
    {
        if (!fm.TryGetValue(key, out var value) || value is null) yield break;
        if (value is string s)
        {
            foreach (var part in s.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                yield return part;
        }
        else if (value is IEnumerable<object?> list)
        {
            foreach (var item in list)
                if (item?.ToString() is { Length: > 0 } str) yield return str.Trim();
        }
    }

    private static string? ReadString(IReadOnlyDictionary<string, object?> fm, string key) =>
        fm.TryGetValue(key, out var v) && v is string s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static bool IsFalse(IReadOnlyDictionary<string, object?> fm, string key) =>
        fm.TryGetValue(key, out var v) && v is string s && s.Trim().Equals("false", StringComparison.OrdinalIgnoreCase);

    private static DateTimeOffset? ReadDate(IReadOnlyDictionary<string, object?> fm, string key) =>
        ReadString(fm, key) is { } s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}
