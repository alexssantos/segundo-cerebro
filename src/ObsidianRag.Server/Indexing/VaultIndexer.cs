using System.Diagnostics;
using System.Text.Json;
using Dapper;
using Npgsql;
using ObsidianRag.Server.Embeddings;
using ObsidianRag.Server.Vault;
using Pgvector;

namespace ObsidianRag.Server.Indexing;

public sealed record SyncResult(string Sha, bool Skipped, bool Full, int NotesUpserted, int NotesDeleted, int ChunksEmbedded, TimeSpan Duration);

/// <summary>
/// Brings the database in line with the vault's remote HEAD. Safe to run repeatedly: the last indexed sha
/// is only written after everything succeeded, so a failed run is simply retried by the next trigger.
/// </summary>
public sealed class VaultIndexer(
    NpgsqlDataSource db,
    GitRepository git,
    PathFilter filter,
    IEmbeddingClient embeddings,
    ILogger<VaultIndexer> logger)
{
    private const long LockKey = 7_311_002;

    public async Task<SyncResult> SyncAsync(bool forceFull, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        await using var lockConn = await db.OpenConnectionAsync(ct);
        if (!await lockConn.ExecuteScalarAsync<bool>("SELECT pg_try_advisory_lock(@LockKey)", new { LockKey }))
            throw new InvalidOperationException("Another sync is running.");

        try
        {
            var head = await git.FetchAsync(ct);
            var lastSha = await lockConn.ExecuteScalarAsync<string?>("SELECT last_sha FROM sync_state WHERE id = 1");

            if (!forceFull && lastSha == head)
                return new SyncResult(head, true, false, 0, 0, 0, stopwatch.Elapsed);

            var full = forceFull || lastSha is null || !await git.CommitExistsAsync(lastSha, ct);
            await git.CheckoutAsync(head, ct);

            List<string> toUpsert;
            List<string> toDelete;
            Dictionary<string, DateTimeOffset> modified;

            if (full)
            {
                var files = (await git.ListFilesAsync(head, ct)).Where(filter.IsIndexable).ToHashSet(StringComparer.Ordinal);
                var known = (await lockConn.QueryAsync<string>("SELECT path FROM notes")).ToList();
                toUpsert = files.ToList();
                toDelete = known.Where(p => !files.Contains(p)).ToList();
                modified = await git.LastModifiedAsync(head, ct);
            }
            else
            {
                var changes = await git.DiffAsync(lastSha!, head, ct);
                toUpsert = changes.Where(c => c.Kind != ChangeKind.Deleted && filter.IsIndexable(c.Path)).Select(c => c.Path).ToList();
                toDelete = changes
                    .SelectMany(c => c.Kind switch
                    {
                        ChangeKind.Deleted => [c.Path],
                        ChangeKind.Renamed => [c.OldPath!],
                        _ => Array.Empty<string>(),
                    })
                    // A path moved into an excluded folder must leave the index too.
                    .Concat(changes.Where(c => c.Kind != ChangeKind.Deleted && !filter.IsIndexable(c.Path)).Select(c => c.Path))
                    .Distinct()
                    .ToList();
                var commitTime = await git.CommitTimeAsync(head, ct);
                modified = toUpsert.ToDictionary(p => p, _ => commitTime);
            }

            var embedded = 0;
            var upserted = 0;
            foreach (var path in toUpsert)
            {
                ct.ThrowIfCancellationRequested();
                var (changed, chunks) = await IndexNoteAsync(path, modified.GetValueOrDefault(path, DateTimeOffset.UtcNow), ct);
                if (changed) upserted++;
                embedded += chunks;
            }

            var deleted = toDelete.Count == 0 ? 0 :
                await lockConn.ExecuteAsync("DELETE FROM notes WHERE path = ANY(@toDelete)", new { toDelete = toDelete.ToArray() });

            await ResolveLinksAsync(lockConn);
            await lockConn.ExecuteAsync(
                "UPDATE sync_state SET last_sha = @head, last_synced_at = now(), last_error = NULL WHERE id = 1", new { head });

            var result = new SyncResult(head, false, full, upserted, deleted, embedded, stopwatch.Elapsed);
            logger.LogInformation(
                "Vault synced to {Sha} ({Mode}): {Upserted} notes updated, {Deleted} removed, {Embedded} chunks embedded in {Seconds:F1}s",
                head[..Math.Min(8, head.Length)], full ? "full" : "incremental", upserted, deleted, embedded, stopwatch.Elapsed.TotalSeconds);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The lock connection may be broken (e.g. after a timeout), so record the error on a fresh one.
            try
            {
                await using var errorConn = await db.OpenConnectionAsync(CancellationToken.None);
                await errorConn.ExecuteAsync(
                    "UPDATE sync_state SET last_error = @error, last_error_at = now() WHERE id = 1",
                    new { error = ex.InnerException is { } inner ? $"{ex.Message} ({inner.Message})" : ex.Message });
            }
            catch (Exception recordEx)
            {
                logger.LogWarning(recordEx, "Could not record the sync error");
            }
            throw;
        }
        finally
        {
            // A broken connection drops its session locks on its own; never let unlocking hide the real error.
            try { await lockConn.ExecuteAsync("SELECT pg_advisory_unlock(@LockKey)", new { LockKey }); }
            catch (Exception unlockEx) { logger.LogDebug(unlockEx, "Advisory unlock failed"); }
        }
    }

    /// <returns>Whether the note changed, and how many chunks needed new embeddings.</returns>
    private async Task<(bool Changed, int Embedded)> IndexNoteAsync(string path, DateTimeOffset gitModified, CancellationToken ct)
    {
        var text = await git.ReadFileAsync(path, ct);
        var note = MarkdownParser.Parse(path, text);

        await using var conn = await db.OpenConnectionAsync(ct);
        if (note.Excluded)
        {
            await conn.ExecuteAsync("DELETE FROM notes WHERE path = @path", new { path });
            return (true, 0);
        }

        var contentHash = Chunker.Sha256(text);
        var existingHash = await conn.ExecuteScalarAsync<string?>("SELECT content_hash FROM notes WHERE path = @path", new { path });
        if (existingHash == contentHash) return (false, 0);

        var chunks = Chunker.Split(note);
        var hashes = chunks.Select(c => c.Hash).Distinct().ToArray();

        // Reuse vectors for chunks we have already embedded (unchanged sections, moved text).
        var reusable = (await conn.QueryAsync<EmbeddingRow>(
                "SELECT DISTINCT ON (content_hash) content_hash, embedding FROM chunks WHERE content_hash = ANY(@hashes)",
                new { hashes }))
            .ToDictionary(r => r.ContentHash, r => r.Embedding);

        var missing = chunks.Where(c => !reusable.ContainsKey(c.Hash)).DistinctBy(c => c.Hash).ToList();
        if (missing.Count > 0)
        {
            var vectors = await embeddings.EmbedAsync(missing.Select(c => c.EmbeddingInput).ToList(), EmbeddingPurpose.Document, ct);
            for (var i = 0; i < missing.Count; i++) reusable[missing[i].Hash] = new Vector(vectors[i]);
        }

        var folder = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        await using var tx = await conn.BeginTransactionAsync(ct);
        var noteId = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO notes (path, title, folder, frontmatter, tags, content, content_hash, modified_at, indexed_at)
            VALUES (@path, @Title, @folder, @frontmatter::jsonb, @tags, @content, @contentHash, @modifiedAt, now())
            ON CONFLICT (path) DO UPDATE SET
                title = EXCLUDED.title, folder = EXCLUDED.folder, frontmatter = EXCLUDED.frontmatter,
                tags = EXCLUDED.tags, content = EXCLUDED.content, content_hash = EXCLUDED.content_hash,
                modified_at = EXCLUDED.modified_at, indexed_at = now()
            RETURNING id
            """,
            new
            {
                path,
                note.Title,
                folder,
                frontmatter = JsonSerializer.Serialize(note.Frontmatter),
                tags = note.Tags.ToArray(),
                content = note.Content,
                contentHash,
                // Npgsql only writes UTC offsets to timestamptz; git dates carry the committer's local offset.
                modifiedAt = (note.DeclaredDate ?? gitModified).ToUniversalTime(),
            }, tx);

        await conn.ExecuteAsync("DELETE FROM chunks WHERE note_id = @noteId", new { noteId }, tx);
        foreach (var chunk in chunks)
        {
            await conn.ExecuteAsync("""
                INSERT INTO chunks (note_id, ordinal, heading_path, content, content_hash, embedding)
                VALUES (@noteId, @Ordinal, @HeadingPath, @Text, @Hash, @embedding)
                """,
                new { noteId, chunk.Ordinal, chunk.HeadingPath, chunk.Text, chunk.Hash, embedding = reusable[chunk.Hash] }, tx);
        }

        await conn.ExecuteAsync("DELETE FROM links WHERE src_note_id = @noteId", new { noteId }, tx);
        if (note.Links.Count > 0)
            await conn.ExecuteAsync(
                "INSERT INTO links (src_note_id, target) SELECT @noteId, unnest(@targets) ON CONFLICT DO NOTHING",
                new { noteId, targets = note.Links.ToArray() }, tx);

        await tx.CommitAsync(ct);
        return (true, missing.Count);
    }

    /// <summary>
    /// Resolves [[Target]] to a note, the way Obsidian does for the common cases: by full vault path or by file name,
    /// preferring the shortest path. A hash join on normalized keys, so it stays fast on large vaults.
    /// Partial paths ([[Folder/Note]] for X/Folder/Note.md) fall back to a suffix match, only for links still unresolved.
    /// </summary>
    private static async Task ResolveLinksAsync(NpgsqlConnection conn)
    {
        await conn.ExecuteAsync("""
            WITH keys AS (
                SELECT id, length(path) AS len, lower(regexp_replace(path, '\.md$', '', 'i')) AS k FROM notes
                UNION ALL
                SELECT id, length(path), lower(regexp_replace(regexp_replace(path, '^.*/', ''), '\.md$', '', 'i')) FROM notes
            ),
            best AS (SELECT DISTINCT ON (k) k, id FROM keys ORDER BY k, len),
            resolved AS (
                SELECT l.src_note_id, l.target, b.id AS note_id
                FROM links l LEFT JOIN best b ON b.k = lower(regexp_replace(l.target, '\.md$', '', 'i'))
            )
            UPDATE links l SET target_note_id = r.note_id
            FROM resolved r
            WHERE l.src_note_id = r.src_note_id AND l.target = r.target
              AND l.target_note_id IS DISTINCT FROM r.note_id
            """, commandTimeout: 300);

        await conn.ExecuteAsync("""
            UPDATE links l SET target_note_id = (
                SELECT n.id FROM notes n
                WHERE lower(n.path) LIKE '%/' || lower(regexp_replace(l.target, '\.md$', '', 'i')) || '.md'
                ORDER BY length(n.path) LIMIT 1)
            WHERE l.target_note_id IS NULL AND position('/' in l.target) > 0
              AND (l.target !~* '\.[a-z0-9]{1,5}$' OR l.target ~* '\.md$')   -- skip image/PDF embeds
            """, commandTimeout: 300);
    }

    private sealed class EmbeddingRow
    {
        public string ContentHash { get; set; } = "";
        public Vector Embedding { get; set; } = null!;
    }
}
