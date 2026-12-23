namespace ObsidianRag.Server.Options;

public sealed class VaultOptions
{
    public const string Section = "Vault";

    /// <summary>HTTPS URL of the vault repository, e.g. https://github.com/user/vault.git (or file:///path for local dev).</summary>
    public string RepoUrl { get; set; } = "";

    public string Branch { get; set; } = "main";

    /// <summary>Where the clone lives. On Railway this sits on the mounted volume.</summary>
    public string LocalPath { get; set; } = "/data/vault";

    /// <summary>Fine-grained GitHub token with Contents: read-only. Sent as a header, never written to disk.</summary>
    public string? GitToken { get; set; }

    /// <summary>Path prefixes (relative to the vault root) that are never indexed. Hidden folders (.obsidian, .trash, .git) are always skipped.</summary>
    public string[] Exclude { get; set; } = ["private/"];

    /// <summary>Fallback sync interval, in minutes, for missed webhooks. 0 disables it.</summary>
    public int SyncIntervalMinutes { get; set; } = 720;
}

public sealed class EmbeddingOptions
{
    public const string Section = "Embeddings";

    /// <summary>"openai" for any OpenAI-compatible /embeddings endpoint (OpenAI, Voyage, TEI), or "fake" for local tests.</summary>
    public string Provider { get; set; } = "openai";

    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    public string? ApiKey { get; set; }

    public string Model { get; set; } = "text-embedding-3-small";

    /// <summary>Must match the model's output size. Changing it requires a full reindex.</summary>
    public int Dimensions { get; set; } = 1536;

    public int BatchSize { get; set; } = 64;

    /// <summary>Voyage only: "document". Leave empty for OpenAI, which rejects unknown fields.</summary>
    public string? InputTypeDocument { get; set; }

    /// <summary>Voyage only: "query".</summary>
    public string? InputTypeQuery { get; set; }
}

public sealed class SecurityOptions
{
    public const string Section = "Security";

    /// <summary>Protects /admin/*. When empty, admin endpoints are disabled.</summary>
    public string? AdminToken { get; set; }

    /// <summary>GitHub webhook secret. When empty, the webhook endpoint is disabled.</summary>
    public string? WebhookSecret { get; set; }

    public int RequestsPerMinute { get; set; } = 120;
}
