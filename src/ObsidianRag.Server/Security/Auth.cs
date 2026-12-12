using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using ObsidianRag.Server.Options;

namespace ObsidianRag.Server.Security;

public static class TokenHasher
{
    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static string NewToken() => "orag_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    public static string? ReadBearer(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
    }
}

/// <summary>Requires a valid, non-revoked API token on /mcp and /api.</summary>
public sealed class ApiTokenMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, NpgsqlDataSource db)
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments("/mcp") && !path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        var token = TokenHasher.ReadBearer(context.Request);
        if (token is { Length: > 0 })
        {
            await using var conn = await db.OpenConnectionAsync(context.RequestAborted);
            var id = await conn.ExecuteScalarAsync<long?>("""
                UPDATE api_tokens SET last_used_at = now()
                WHERE token_hash = @hash AND revoked_at IS NULL
                RETURNING id
                """, new { hash = TokenHasher.Hash(token) });
            if (id is not null)
            {
                context.Items["api_token_id"] = id;
                await next(context);
                return;
            }
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = "Bearer";
        await context.Response.WriteAsJsonAsync(new { error = "Missing or invalid bearer token." });
    }
}

/// <summary>Endpoint filter for /admin: compares against Security:AdminToken in constant time.</summary>
public sealed class AdminTokenFilter(IOptions<SecurityOptions> options) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var expected = options.Value.AdminToken;
        if (string.IsNullOrWhiteSpace(expected)) return Results.NotFound();

        var provided = TokenHasher.ReadBearer(context.HttpContext.Request);
        if (provided is null || !TokenHasher.FixedTimeEquals(provided, expected)) return Results.Unauthorized();
        return await next(context);
    }
}

public static class GitHubSignature
{
    /// <summary>Validates X-Hub-Signature-256 ("sha256=&lt;hex&gt;") over the raw request body.</summary>
    public static bool IsValid(string secret, ReadOnlySpan<byte> body, string? header)
    {
        if (string.IsNullOrEmpty(header) || !header.StartsWith("sha256=", StringComparison.Ordinal)) return false;
        var expected = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        return TokenHasher.FixedTimeEquals(expected, header.ToLowerInvariant());
    }
}
