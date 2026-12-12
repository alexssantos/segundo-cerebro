using System.Threading.RateLimiting;
using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using ObsidianRag.Server.Api;
using ObsidianRag.Server.Data;
using ObsidianRag.Server.Embeddings;
using ObsidianRag.Server.Indexing;
using ObsidianRag.Server.Mcp;
using ObsidianRag.Server.Options;
using ObsidianRag.Server.Search;
using ObsidianRag.Server.Security;
using ObsidianRag.Server.Vault;
using Pgvector.Dapper;

var builder = WebApplication.CreateBuilder(args);

// Railway injects PORT; locally Kestrel's defaults apply.
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Services.Configure<VaultOptions>(builder.Configuration.GetSection(VaultOptions.Section));
builder.Services.Configure<EmbeddingOptions>(builder.Configuration.GetSection(EmbeddingOptions.Section));
builder.Services.Configure<SecurityOptions>(builder.Configuration.GetSection(SecurityOptions.Section));

// Database: DATABASE_URL (Railway reference variable) or ConnectionStrings:Postgres.
var connectionString = builder.Configuration["DATABASE_URL"] ?? builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("Set DATABASE_URL or ConnectionStrings__Postgres.");
var dataSourceBuilder = new NpgsqlDataSourceBuilder(ConnectionStrings.Normalize(connectionString));
if (dataSourceBuilder.ConnectionStringBuilder.CommandTimeout == 30) // Npgsql default; keep any explicit value
    dataSourceBuilder.ConnectionStringBuilder.CommandTimeout = 120;
dataSourceBuilder.UseVector();
builder.Services.AddSingleton(dataSourceBuilder.Build());
DefaultTypeMap.MatchNamesWithUnderscores = true;
SqlMapper.AddTypeHandler(new VectorTypeHandler());

// Vault + indexing.
builder.Services.AddSingleton(sp => new PathFilter(sp.GetRequiredService<IOptions<VaultOptions>>().Value.Exclude));
builder.Services.AddSingleton<GitRepository>();
builder.Services.AddSingleton<SchemaMigrator>();
builder.Services.AddScoped<VaultIndexer>();
builder.Services.AddSingleton<SyncQueue>();
builder.Services.AddHostedService<SyncWorker>();

// Embeddings.
if (builder.Configuration[$"{EmbeddingOptions.Section}:Provider"]?.Equals("fake", StringComparison.OrdinalIgnoreCase) == true)
    builder.Services.AddSingleton<IEmbeddingClient, FakeEmbeddingClient>();
else
    builder.Services.AddHttpClient<IEmbeddingClient, OpenAiCompatibleEmbeddingClient>(c => c.Timeout = TimeSpan.FromSeconds(120));

builder.Services.AddScoped<VaultQueryService>();

// MCP over Streamable HTTP. Stateless: no sessions to lose on redeploys, and every request is authenticated.
builder.Services.AddMcpServer(o => o.ServerInfo = new() { Name = "obsidian-rag", Version = "1.0.0" })
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<VaultTools>();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("api", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Request.Headers.Authorization.ToString(),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = context.RequestServices.GetRequiredService<IOptions<SecurityOptions>>().Value.RequestsPerMinute,
            Window = TimeSpan.FromMinutes(1),
        }));
});
builder.Services.AddOpenApi();

var app = builder.Build();

await app.Services.GetRequiredService<SchemaMigrator>().MigrateAsync(app.Lifetime.ApplicationStopping);
// The vector type may have been created just now; make the pool pick it up.
await app.Services.GetRequiredService<NpgsqlDataSource>().ReloadTypesAsync();

app.UseRateLimiter();
app.UseMiddleware<ApiTokenMiddleware>();

app.MapGet("/health", async (NpgsqlDataSource db) =>
{
    await using var conn = await db.OpenConnectionAsync();
    await conn.ExecuteScalarAsync<int>("SELECT 1");
    return Results.Ok(new { status = "ok" });
}).ExcludeFromDescription();

app.MapOpenApi();
app.MapVaultApi();
app.MapWebhook();
app.MapAdmin();
app.MapMcp("/mcp").RequireRateLimiting("api");

app.Run();

public partial class Program;
