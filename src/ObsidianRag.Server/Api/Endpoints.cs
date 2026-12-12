using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Npgsql;
using ObsidianRag.Server.Indexing;
using ObsidianRag.Server.Options;
using ObsidianRag.Server.Search;
using ObsidianRag.Server.Security;

namespace ObsidianRag.Server.Api;

public static class Endpoints
{
    public static void MapVaultApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").WithTags("Vault").RequireRateLimiting("api");

        api.MapGet("/search", (VaultQueryService vault, string q, int? k, string? mode, string? tags, string? folder,
                DateTimeOffset? since, CancellationToken ct) =>
            vault.SearchAsync(q, k ?? 8,
                Enum.TryParse<SearchMode>(mode, true, out var m) ? m : SearchMode.Hybrid,
                new SearchFilters(tags?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), folder, since), ct));

        api.MapGet("/note", async (VaultQueryService vault, string path, CancellationToken ct) =>
            await vault.GetNoteAsync(path, ct) is { } note ? Results.Ok(note) : Results.NotFound());

        api.MapGet("/links", async (VaultQueryService vault, string path, CancellationToken ct) =>
            await vault.GetLinksAsync(path, ct) is { } links ? Results.Ok(links) : Results.NotFound());

        api.MapGet("/notes", (VaultQueryService vault, string? folder, string? tag, int? limit, CancellationToken ct) =>
            vault.ListNotesAsync(folder, tag, limit ?? 100, ct));

        api.MapGet("/recent", (VaultQueryService vault, int? limit, CancellationToken ct) =>
            vault.RecentNotesAsync(limit ?? 20, ct));

        api.MapGet("/tags", (VaultQueryService vault, CancellationToken ct) => vault.ListTagsAsync(ct));
    }

    public static void MapWebhook(this WebApplication app)
    {
        app.MapPost("/hooks/github", async (HttpRequest request, SyncQueue queue, IOptions<SecurityOptions> security,
            IOptions<VaultOptions> vault, ILoggerFactory loggers) =>
        {
            var secret = security.Value.WebhookSecret;
            if (string.IsNullOrWhiteSpace(secret)) return Results.NotFound();

            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer);
            if (!GitHubSignature.IsValid(secret, buffer.GetBuffer().AsSpan(0, (int)buffer.Length),
                    request.Headers["X-Hub-Signature-256"]))
                return Results.Unauthorized();

            var log = loggers.CreateLogger("Webhook");
            var gitHubEvent = request.Headers["X-GitHub-Event"].ToString();
            var delivery = request.Headers["X-GitHub-Delivery"].ToString();

            if (gitHubEvent == "ping") return Results.Ok(new { pong = true });
            if (gitHubEvent != "push") return Results.Accepted(value: new { ignored = $"event {gitHubEvent}" });

            using var json = JsonDocument.Parse(buffer.ToArray());
            var gitRef = json.RootElement.TryGetProperty("ref", out var r) ? r.GetString() : null;
            if (gitRef != $"refs/heads/{vault.Value.Branch}")
                return Results.Accepted(value: new { ignored = $"ref {gitRef}" });

            log.LogInformation("Push webhook {Delivery} for {Ref}; sync queued", delivery, gitRef);
            queue.Request($"webhook {delivery}");
            return Results.Accepted(value: new { queued = true });
        }).WithTags("Webhook").DisableAntiforgery();
    }

    public static void MapAdmin(this WebApplication app)
    {
        var admin = app.MapGroup("/admin").WithTags("Admin").AddEndpointFilter<AdminTokenFilter>();

        admin.MapPost("/tokens", async (NpgsqlDataSource db, [FromBody] CreateTokenRequest body) =>
        {
            var token = TokenHasher.NewToken();
            await using var conn = await db.OpenConnectionAsync();
            var id = await conn.ExecuteScalarAsync<long>(
                "INSERT INTO api_tokens (name, token_hash, scopes) VALUES (@Name, @hash, @scopes) RETURNING id",
                new { body.Name, hash = TokenHasher.Hash(token), scopes = new[] { "read" } });
            return Results.Ok(new { id, body.Name, token, note = "Store this token now; it is not shown again." });
        });

        admin.MapGet("/tokens", async (NpgsqlDataSource db) =>
        {
            await using var conn = await db.OpenConnectionAsync();
            return await conn.QueryAsync(
                "SELECT id, name, scopes, created_at, last_used_at, revoked_at FROM api_tokens ORDER BY id");
        });

        admin.MapDelete("/tokens/{id:long}", async (NpgsqlDataSource db, long id) =>
        {
            await using var conn = await db.OpenConnectionAsync();
            var revoked = await conn.ExecuteAsync(
                "UPDATE api_tokens SET revoked_at = now() WHERE id = @id AND revoked_at IS NULL", new { id });
            return revoked == 1 ? Results.NoContent() : Results.NotFound();
        });

        admin.MapPost("/reindex", (SyncQueue queue, bool? full) =>
        {
            queue.Request("admin", full ?? false);
            return Results.Accepted(value: new { queued = true, full = full ?? false });
        });

        admin.MapGet("/status", async (NpgsqlDataSource db) =>
        {
            await using var conn = await db.OpenConnectionAsync();
            return await conn.QuerySingleAsync("""
                SELECT s.last_sha, s.last_synced_at, s.last_error, s.last_error_at,
                       (SELECT count(*) FROM notes) AS notes, (SELECT count(*) FROM chunks) AS chunks
                FROM sync_state s WHERE s.id = 1
                """);
        });
    }

    public sealed record CreateTokenRequest(string Name);
}
