using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using ObsidianRag.Server.Options;

namespace ObsidianRag.Server.Data;

public static class ConnectionStrings
{
    /// <summary>
    /// Accepts either an Npgsql connection string or a postgres:// URL, which is what Railway puts in DATABASE_URL.
    /// </summary>
    public static string Normalize(string value)
    {
        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return value;

        var uri = new Uri(value);
        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
        };
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase) && kv.Length == 2 &&
                Enum.TryParse<SslMode>(kv[1], true, out var ssl))
                builder.SslMode = ssl;
        }
        return builder.ConnectionString;
    }
}

/// <summary>Creates the schema on startup. Idempotent; guarded by an advisory lock.</summary>
public sealed class SchemaMigrator(NpgsqlDataSource db, IOptions<EmbeddingOptions> embeddings, ILogger<SchemaMigrator> logger)
{
    private const long LockKey = 7_311_001;

    public async Task MigrateAsync(CancellationToken ct)
    {
        var dims = embeddings.Value.Dimensions;
        if (dims is < 1 or > 2000)
            throw new InvalidOperationException("Embeddings:Dimensions must be between 1 and 2000 (pgvector HNSW limit).");

        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("SELECT pg_advisory_lock(@LockKey)", new { LockKey });
        try
        {
            await conn.ExecuteAsync("CREATE EXTENSION IF NOT EXISTS vector");
            await conn.ReloadTypesAsync();

            var existingDims = await conn.ExecuteScalarAsync<int?>("""
                SELECT a.atttypmod FROM pg_attribute a
                WHERE a.attrelid = to_regclass('chunks') AND a.attname = 'embedding'
                """);
            if (existingDims is { } d && d != dims)
                throw new InvalidOperationException(
                    $"The chunks table stores {d}-dimension vectors but Embeddings:Dimensions is {dims}. " +
                    "Drop the chunks table (DROP TABLE chunks; UPDATE sync_state SET last_sha = NULL;) to reindex with the new model.");

            await conn.ExecuteAsync(Schema.Replace("{DIMS}", dims.ToString()));

            // Vectors from different models (e.g. fake -> openai) are not comparable, and chunks reuse vectors by
            // content hash, so a model change must start the index over.
            var options = embeddings.Value;
            var model = $"{options.Provider}|{options.BaseUrl}|{options.Model}|{dims}".ToLowerInvariant();
            var storedModel = await conn.ExecuteScalarAsync<string?>("SELECT embedding_model FROM sync_state WHERE id = 1");
            if (storedModel is not null && storedModel != model)
            {
                logger.LogWarning("Embedding model changed ({Old} -> {New}); clearing the index for a full reindex", storedModel, model);
                await conn.ExecuteAsync("TRUNCATE notes CASCADE; UPDATE sync_state SET last_sha = NULL WHERE id = 1");
            }
            if (storedModel != model)
                await conn.ExecuteAsync("UPDATE sync_state SET embedding_model = @model WHERE id = 1", new { model });

            logger.LogInformation("Database schema ready ({Dims}-dimension embeddings)", dims);
        }
        finally
        {
            await conn.ExecuteAsync("SELECT pg_advisory_unlock(@LockKey)", new { LockKey });
        }
    }

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS notes (
            id           bigserial PRIMARY KEY,
            path         text NOT NULL UNIQUE,
            title        text NOT NULL,
            folder       text NOT NULL,
            frontmatter  jsonb NOT NULL DEFAULT '{}',
            tags         text[] NOT NULL DEFAULT '{}',
            content      text NOT NULL,
            content_hash text NOT NULL,
            modified_at  timestamptz NOT NULL,
            indexed_at   timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX IF NOT EXISTS notes_tags_idx ON notes USING gin (tags);
        CREATE INDEX IF NOT EXISTS notes_modified_idx ON notes (modified_at DESC);

        CREATE TABLE IF NOT EXISTS chunks (
            id           bigserial PRIMARY KEY,
            note_id      bigint NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            ordinal      int NOT NULL,
            heading_path text NOT NULL,
            content      text NOT NULL,
            content_hash text NOT NULL,
            embedding    vector({DIMS}) NOT NULL,
            tsv          tsvector GENERATED ALWAYS AS
                         (to_tsvector('portuguese'::regconfig, heading_path || ' ' || content)) STORED
        );
        CREATE INDEX IF NOT EXISTS chunks_note_idx ON chunks (note_id);
        CREATE INDEX IF NOT EXISTS chunks_hash_idx ON chunks (content_hash);
        CREATE INDEX IF NOT EXISTS chunks_tsv_idx ON chunks USING gin (tsv);
        CREATE INDEX IF NOT EXISTS chunks_embedding_idx ON chunks USING hnsw (embedding vector_cosine_ops);

        CREATE TABLE IF NOT EXISTS links (
            src_note_id    bigint NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            target         text NOT NULL,
            target_note_id bigint REFERENCES notes(id) ON DELETE SET NULL,
            PRIMARY KEY (src_note_id, target)
        );
        CREATE INDEX IF NOT EXISTS links_target_note_idx ON links (target_note_id);

        CREATE TABLE IF NOT EXISTS sync_state (
            id             int PRIMARY KEY DEFAULT 1 CHECK (id = 1),
            last_sha       text,
            last_synced_at timestamptz,
            last_error     text,
            last_error_at  timestamptz
        );
        ALTER TABLE sync_state ADD COLUMN IF NOT EXISTS embedding_model text;
        INSERT INTO sync_state (id) VALUES (1) ON CONFLICT DO NOTHING;

        CREATE TABLE IF NOT EXISTS api_tokens (
            id           bigserial PRIMARY KEY,
            name         text NOT NULL,
            token_hash   text NOT NULL UNIQUE,
            scopes       text[] NOT NULL DEFAULT '{read}',
            created_at   timestamptz NOT NULL DEFAULT now(),
            last_used_at timestamptz,
            revoked_at   timestamptz
        );
        """;
}
