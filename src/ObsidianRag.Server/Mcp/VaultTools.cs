using System.ComponentModel;
using ModelContextProtocol.Server;
using ObsidianRag.Server.Search;

namespace ObsidianRag.Server.Mcp;

[McpServerToolType]
public sealed class VaultTools(VaultQueryService vault)
{
    [McpServerTool(Name = "search_notes", Title = "Search the Obsidian vault", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Searches the user's Obsidian vault (their second brain) and returns the most relevant passages with note path and heading. " +
                 "Use it before answering anything that may depend on the user's own notes. Follow up with get_note for full context.")]
    public Task<IReadOnlyList<SearchHit>> SearchNotes(
        [Description("Natural-language question or keywords, in any language (notes are mostly Portuguese).")] string query,
        [Description("Number of passages to return, 1-50. Default 8.")] int limit = 8,
        [Description("hybrid (default, best), semantic (meaning only) or keyword (exact words, supports \"quoted phrases\" and -exclusions).")] string mode = "hybrid",
        [Description("Only notes with any of these tags, without '#'.")] string[]? tags = null,
        [Description("Only notes inside this folder (vault-relative, e.g. 'Projects/Work').")] string? folder = null,
        [Description("Only notes modified on or after this ISO-8601 date.")] DateTimeOffset? since = null,
        CancellationToken ct = default)
    {
        var searchMode = Enum.TryParse<SearchMode>(mode, ignoreCase: true, out var m) ? m : SearchMode.Hybrid;
        return vault.SearchAsync(query, limit, searchMode, new SearchFilters(tags, folder, since), ct);
    }

    [McpServerTool(Name = "get_note", Title = "Read a note", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns the full Markdown of a note, with its tags, modification date, outgoing [[links]] and backlinks.")]
    public async Task<object> GetNote(
        [Description("Vault-relative path including .md, as returned by search_notes or list_notes.")] string path,
        CancellationToken ct = default) =>
        (object?)await vault.GetNoteAsync(path, ct) ?? new { error = $"Note not found: {path}" };

    [McpServerTool(Name = "get_note_links", Title = "Note links and backlinks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns a note's outgoing [[wikilinks]] (resolved to paths when they exist) and the notes linking to it. Use it to walk the knowledge graph.")]
    public async Task<object> GetNoteLinks(
        [Description("Vault-relative path including .md.")] string path,
        CancellationToken ct = default) =>
        (object?)await vault.GetLinksAsync(path, ct) ?? new { error = $"Note not found: {path}" };

    [McpServerTool(Name = "list_notes", Title = "List notes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists notes (path, title, tags, modified date), optionally inside a folder or with a tag.")]
    public Task<IReadOnlyList<NoteSummary>> ListNotes(
        [Description("Vault-relative folder, e.g. 'Areas/Health'.")] string? folder = null,
        [Description("Tag without '#'.")] string? tag = null,
        [Description("Maximum notes, 1-500. Default 100.")] int limit = 100,
        CancellationToken ct = default) =>
        vault.ListNotesAsync(folder, tag, limit, ct);

    [McpServerTool(Name = "recent_notes", Title = "Recently modified notes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the most recently modified notes. Useful for 'what was I working on' questions.")]
    public Task<IReadOnlyList<NoteSummary>> RecentNotes(
        [Description("Number of notes, 1-100. Default 20.")] int limit = 20,
        CancellationToken ct = default) =>
        vault.RecentNotesAsync(limit, ct);

    [McpServerTool(Name = "list_tags", Title = "List tags", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists every tag in the vault with how many notes use it.")]
    public Task<IReadOnlyList<TagCount>> ListTags(CancellationToken ct = default) =>
        vault.ListTagsAsync(ct);
}
