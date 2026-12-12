using System.Text;
using Dapper;
using Npgsql;
using ObsidianRag.Server.Embeddings;
using Pgvector;

namespace ObsidianRag.Server.Search;

public enum SearchMode { Hybrid, Semantic, Keyword }

public sealed record SearchFilters(string[]? Tags = null, string? Folder = null, DateTimeOffset? Since = null);

public sealed record SearchHit(string Path, string Title, string Heading, string Snippet, double Score, string[] Tags);

public sealed record NoteDocument(string Path, string Title, string[] Tags, DateTimeOffset ModifiedAt, string Content,
    string[] OutgoingLinks, string[] Backlinks);

public sealed record NoteSummary(string Path, string Title, string[] Tags, DateTimeOffset ModifiedAt);

public sealed record NoteLinks(string Path, LinkRef[] Outgoing, NoteSummary[] Backlinks);

public sealed record LinkRef(string Target, string? ResolvedPath);

public sealed record TagCount(string Tag, int Notes);

/// <summary>Read-side of the vault: hybrid search plus note, link and tag lookups.</summary>
public sealed class VaultQueryService(NpgsqlDataSource db, IEmbeddingClient embeddings)
{
    private const int RrfK = 60;
    public const int MaxResults = 50;

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int k, SearchMode mode, SearchFilters filters, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        k = Math.Clamp(k, 1, MaxResults);
        var candidates = Math.Max(k * 4, 40);

        var parameters = new DynamicParameters(new { query, k, candidates, rrf = RrfK });
        var where = BuildFilters(filters, parameters);

        var branches = new List<string>();
        if (mode != SearchMode.Keyword)
        {
            var vector = (await embeddings.EmbedAsync([query], EmbeddingPurpose.Query, ct))[0];
            parameters.Add("qvec", new Vector(vector));
            branches.Add($"""
                SELECT id, row_number() OVER (ORDER BY dist) AS rank FROM (
                    SELECT c.id, c.embedding <=> @qvec AS dist
                    FROM chunks c JOIN notes n ON n.id = c.note_id
                    WHERE true {where}
                    ORDER BY c.embedding <=> @qvec
                    LIMIT @candidates) v
                """);
        }
        if (mode != SearchMode.Semantic)
        {
            branches.Add($"""
                SELECT id, row_number() OVER (ORDER BY score DESC) AS rank FROM (
                    SELECT c.id, ts_rank_cd(c.tsv, q) AS score
                    FROM chunks c JOIN notes n ON n.id = c.note_id,
                         websearch_to_tsquery('portuguese'::regconfig, @query) q
                    WHERE c.tsv @@ q {where}
                    ORDER BY score DESC
                    LIMIT @candidates) t
                """);
        }

        var sql = $"""
            WITH ranked AS ({string.Join("\nUNION ALL\n", branches)}),
            fused AS (SELECT id, sum(1.0 / (@rrf + rank)) AS score FROM ranked GROUP BY id)
            SELECT n.path, n.title, c.heading_path AS heading, c.content AS snippet, f.score::float8 AS score, n.tags
            FROM fused f
            JOIN chunks c ON c.id = f.id
            JOIN notes n ON n.id = c.note_id
            ORDER BY f.score DESC
            LIMIT @k
            """;

        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<HitRow>(new CommandDefinition(sql, parameters, cancellationToken: ct)))
            .Select(r => new SearchHit(r.Path, r.Title, r.Heading, r.Snippet, r.Score, r.Tags)).ToList();
    }

    public async Task<NoteDocument?> GetNoteAsync(string path, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var note = await conn.QuerySingleOrDefaultAsync<NoteRow>(
            new CommandDefinition("SELECT id, path, title, tags, modified_at, content FROM notes WHERE lower(path) = lower(@path)",
                new { path = NormalizePath(path) }, cancellationToken: ct));
        if (note is null) return null;

        var outgoing = await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT target FROM links WHERE src_note_id = @Id ORDER BY target", new { note.Id }, cancellationToken: ct));
        var backlinks = await conn.QueryAsync<string>(new CommandDefinition("""
            SELECT n.path FROM links l JOIN notes n ON n.id = l.src_note_id
            WHERE l.target_note_id = @Id ORDER BY n.path
            """, new { note.Id }, cancellationToken: ct));

        return new NoteDocument(note.Path, note.Title, note.Tags, ToOffset(note.ModifiedAt), note.Content,
            outgoing.ToArray(), backlinks.ToArray());
    }

    public async Task<NoteLinks?> GetLinksAsync(string path, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT id FROM notes WHERE lower(path) = lower(@path)", new { path = NormalizePath(path) }, cancellationToken: ct));
        if (id is null) return null;

        var outgoing = await conn.QueryAsync<LinkRef>(new CommandDefinition("""
            SELECT l.target, n.path AS resolved_path FROM links l LEFT JOIN notes n ON n.id = l.target_note_id
            WHERE l.src_note_id = @id ORDER BY l.target
            """, new { id }, cancellationToken: ct));
        var backlinks = await conn.QueryAsync<SummaryRow>(new CommandDefinition("""
            SELECT n.path, n.title, n.tags, n.modified_at FROM links l JOIN notes n ON n.id = l.src_note_id
            WHERE l.target_note_id = @id ORDER BY n.path
            """, new { id }, cancellationToken: ct));

        return new NoteLinks(NormalizePath(path), outgoing.ToArray(), backlinks.Select(r => r.ToSummary()).ToArray());
    }

    public async Task<IReadOnlyList<NoteSummary>> ListNotesAsync(string? folder, string? tag, int limit, CancellationToken ct)
    {
        var parameters = new DynamicParameters(new { limit = Math.Clamp(limit, 1, 500) });
        var where = BuildFilters(new SearchFilters(tag is null ? null : [tag], folder), parameters);
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<SummaryRow>(new CommandDefinition(
            $"SELECT n.path, n.title, n.tags, n.modified_at FROM notes n WHERE true {where} ORDER BY n.path LIMIT @limit",
            parameters, cancellationToken: ct));
        return rows.Select(r => r.ToSummary()).ToList();
    }

    public async Task<IReadOnlyList<NoteSummary>> RecentNotesAsync(int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<SummaryRow>(new CommandDefinition(
            "SELECT path, title, tags, modified_at FROM notes ORDER BY modified_at DESC LIMIT @limit",
            new { limit = Math.Clamp(limit, 1, 100) }, cancellationToken: ct));
        return rows.Select(r => r.ToSummary()).ToList();
    }

    public async Task<IReadOnlyList<TagCount>> ListTagsAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<TagCount>(new CommandDefinition(
            "SELECT tag, count(*)::int AS notes FROM notes, unnest(tags) AS tag GROUP BY tag ORDER BY notes DESC, tag",
            cancellationToken: ct))).ToList();
    }

    private static string BuildFilters(SearchFilters filters, DynamicParameters parameters)
    {
        var sb = new StringBuilder();
        if (filters.Tags is { Length: > 0 } tags)
        {
            parameters.Add("tags", tags.Select(t => t.TrimStart('#')).ToArray());
            sb.Append(" AND n.tags && @tags");
        }
        if (!string.IsNullOrWhiteSpace(filters.Folder))
        {
            var folder = NormalizePath(filters.Folder).TrimEnd('/');
            parameters.Add("folder", folder);
            parameters.Add("folderPrefix", folder + "/");
            sb.Append(" AND (lower(n.folder) = lower(@folder) OR lower(n.folder) LIKE lower(@folderPrefix) || '%')");
        }
        if (filters.Since is { } since)
        {
            parameters.Add("since", since.UtcDateTime);
            sb.Append(" AND n.modified_at >= @since");
        }
        return sb.ToString();
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/').Trim().TrimStart('/');

    private static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    // Dapper rows are mutable classes on purpose: Npgsql reports text[] columns as System.Array, which Dapper
    // cannot match to a record constructor taking string[], but it does assign it to a string[] property.
    private sealed class SummaryRow
    {
        public string Path { get; set; } = "";
        public string Title { get; set; } = "";
        public string[] Tags { get; set; } = [];
        public DateTime ModifiedAt { get; set; }
        public NoteSummary ToSummary() => new(Path, Title, Tags, ToOffset(ModifiedAt));
    }

    private sealed class HitRow
    {
        public string Path { get; set; } = "";
        public string Title { get; set; } = "";
        public string Heading { get; set; } = "";
        public string Snippet { get; set; } = "";
        public double Score { get; set; }
        public string[] Tags { get; set; } = [];
    }

    private sealed class NoteRow
    {
        public long Id { get; set; }
        public string Path { get; set; } = "";
        public string Title { get; set; } = "";
        public string[] Tags { get; set; } = [];
        public DateTime ModifiedAt { get; set; }
        public string Content { get; set; } = "";
    }
}