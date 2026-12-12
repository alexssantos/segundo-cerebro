using System.Security.Cryptography;
using System.Text;

namespace ObsidianRag.Server.Vault;

public sealed record Chunk(int Ordinal, string HeadingPath, string Text, string EmbeddingInput, string Hash);

/// <summary>
/// Splits a note by heading, then splits long sections by paragraph. Each chunk carries a context prefix
/// (title, path, heading trail, tags) so its embedding knows where it came from.
/// </summary>
public static class Chunker
{
    /// <summary>About 500 tokens of Portuguese/English text.</summary>
    public const int MaxChars = 2000;

    public static IReadOnlyList<Chunk> Split(ParsedNote note, int maxChars = MaxChars)
    {
        var chunks = new List<Chunk>();
        var tags = note.Tags.Count > 0 ? string.Join(", ", note.Tags) : "";

        foreach (var section in note.Sections)
        {
            foreach (var piece in SplitText(section.Body, maxChars))
            {
                var prefix = new StringBuilder()
                    .Append("Nota: ").AppendLine(note.Title)
                    .Append("Caminho: ").AppendLine(note.Path);
                if (section.HeadingPath.Length > 0) prefix.Append("Seção: ").AppendLine(section.HeadingPath);
                if (tags.Length > 0) prefix.Append("Tags: ").AppendLine(tags);
                var input = prefix.AppendLine().Append(piece).ToString();

                chunks.Add(new Chunk(chunks.Count, section.HeadingPath, piece, input, Sha256(input)));
            }
        }
        return chunks;
    }

    internal static IEnumerable<string> SplitText(string text, int maxChars)
    {
        if (text.Length <= maxChars) { yield return text; yield break; }

        var buffer = new StringBuilder();
        foreach (var paragraph in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (paragraph.Length > maxChars)
            {
                if (buffer.Length > 0) { yield return buffer.ToString(); buffer.Clear(); }
                foreach (var hard in HardSplit(paragraph, maxChars)) yield return hard;
                continue;
            }
            if (buffer.Length + paragraph.Length + 2 > maxChars)
            {
                yield return buffer.ToString();
                buffer.Clear();
            }
            if (buffer.Length > 0) buffer.Append("\n\n");
            buffer.Append(paragraph);
        }
        if (buffer.Length > 0) yield return buffer.ToString();
    }

    private static IEnumerable<string> HardSplit(string text, int maxChars)
    {
        var start = 0;
        while (start < text.Length)
        {
            var length = Math.Min(maxChars, text.Length - start);
            if (start + length < text.Length)
            {
                var cut = text.LastIndexOfAny([' ', '\n', '.'], start + length - 1, length);
                if (cut > start + maxChars / 2) length = cut - start + 1;
            }
            yield return text.Substring(start, length).Trim();
            start += length;
        }
    }

    public static string Sha256(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
