using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using System.Text;
using ObsidianRag.Server.Data;
using ObsidianRag.Server.Security;
using ObsidianRag.Server.Vault;

namespace ObsidianRag.Tests;

public class MarkdownParserTests
{
    private const string Note = """
        ---
        title: Plano de Estudos
        tags: [estudo, "dotnet"]
        updated: 2026-11-30
        ---
        # Ignorado como título porque o frontmatter tem title

        Intro com #ideia e link para [[Outra Nota]] e [[Pasta/Alvo#Seção|apelido]].

        ## Seção A
        Texto A. Uma URL http://x.com/#ancora não é tag. `#codigo` também não.

        ```
        # comentário dentro do bloco de código
        #naoetag [[NaoELink]]
        ```

        ### Sub A1
        Texto A1 ![[imagem.png]]

        ## Seção B
        Texto B #ideia
        """;

    [Fact]
    public void Parses_frontmatter_title_tags_and_date()
    {
        var note = MarkdownParser.Parse("Estudos/Plano.md", Note);

        Assert.Equal("Plano de Estudos", note.Title);
        Assert.Equal(["dotnet", "estudo", "ideia"], note.Tags);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), note.DeclaredDate);
        Assert.False(note.Excluded);
    }

    [Fact]
    public void Collects_wikilinks_but_not_inside_code()
    {
        var note = MarkdownParser.Parse("x.md", Note);
        Assert.Equal(["Outra Nota", "Pasta/Alvo", "imagem.png"], note.Links);
    }

    [Fact]
    public void Builds_heading_trail_and_ignores_headings_in_code_fences()
    {
        var note = MarkdownParser.Parse("x.md", Note);
        var headings = note.Sections.Select(s => s.HeadingPath).ToList();

        Assert.Equal(
            [
                "Ignorado como título porque o frontmatter tem title",
                "Ignorado como título porque o frontmatter tem title > Seção A",
                "Ignorado como título porque o frontmatter tem title > Seção A > Sub A1",
                "Ignorado como título porque o frontmatter tem title > Seção B",
            ],
            headings);
        Assert.Contains("# comentário dentro do bloco de código", note.Sections[1].Body);
    }

    [Fact]
    public void Title_falls_back_to_first_h1_then_file_name()
    {
        Assert.Equal("Cabeçalho", MarkdownParser.Parse("a/Arquivo.md", "# Cabeçalho\ntexto").Title);
        Assert.Equal("Arquivo", MarkdownParser.Parse("a/Arquivo.md", "só texto").Title);
    }

    [Fact]
    public void Rag_false_marks_note_as_excluded()
    {
        Assert.True(MarkdownParser.Parse("d.md", "---\nrag: false\n---\n# Diário\nsegredo").Excluded);
    }

    [Fact]
    public void Broken_frontmatter_keeps_the_body()
    {
        var note = MarkdownParser.Parse("b.md", "---\ntags: [unclosed\n---\n# Título\ncorpo");
        Assert.Equal("Título", note.Title);
        Assert.Single(note.Sections);
    }

    [Fact]
    public void Excalidraw_keeps_only_text_elements()
    {
        const string drawing = """
            ---
            excalidraw-plugin: parsed
            tags: [excalidraw]
            ---
            ==⚠  Switch to EXCALIDRAW VIEW ==

            # Excalidraw Data

            ## Text Elements
            Arquitetura RAG ^aB3dE5fG

            Postgres + pgvector ^Xy12zW9q

            ## Embedded Files
            abc: [[imagem.png]]

            %%
            ## Drawing
            ```compressed-json
            N4KAkARALgngDgUwgLgAQQQwM4AsCWAJgcEgAXlJBkb
            ```
            %%
            """;
        var note = MarkdownParser.Parse("Z2/Excalidraw/Drawing 1.excalidraw.md", drawing);

        Assert.DoesNotContain("compressed-json", note.Content);
        Assert.DoesNotContain("N4KAkA", note.Content);
        Assert.DoesNotContain("^aB3dE5fG", note.Content);
        Assert.Contains("Arquitetura RAG", note.Content);
        Assert.Equal(["excalidraw"], note.Tags);
        Assert.Single(note.Sections);
        Assert.Equal("Text Elements", note.Sections[0].HeadingPath);
        Assert.Empty(note.Links);
    }

    [Fact]
    public void Handles_crlf_and_bom()
    {
        var note = MarkdownParser.Parse("w.md", "﻿---\r\ntags: windows\r\n---\r\n# Nota\r\ncorpo #tag2\r\n");
        Assert.Equal(["tag2", "windows"], note.Tags);
        Assert.Equal("Nota", note.Title);
    }
}

public class ChunkerTests
{
    [Fact]
    public void One_chunk_per_section_with_context_prefix()
    {
        var note = MarkdownParser.Parse("P/Nota.md", "---\ntags: [a]\n---\n# Nota\nintro\n## Parte\ncorpo");
        var chunks = Chunker.Split(note);

        Assert.Equal(2, chunks.Count);
        Assert.Equal("Nota > Parte", chunks[1].HeadingPath);
        Assert.StartsWith("Nota: Nota\nCaminho: P/Nota.md\nSeção: Nota > Parte\nTags: a\n", chunks[1].EmbeddingInput.Replace("\r\n", "\n"));
        Assert.EndsWith("corpo", chunks[1].EmbeddingInput);
    }

    [Fact]
    public void Long_sections_split_by_paragraph_under_the_limit()
    {
        var paragraphs = Enumerable.Range(0, 30).Select(i => $"Parágrafo {i} " + new string('x', 200));
        var note = MarkdownParser.Parse("l.md", "# Longa\n" + string.Join("\n\n", paragraphs));
        var chunks = Chunker.Split(note, maxChars: 1000);

        Assert.True(chunks.Count > 5);
        Assert.All(chunks, c => Assert.True(c.Text.Length <= 1000));
        Assert.Contains("Parágrafo 29", chunks[^1].Text);
    }

    [Fact]
    public void Giant_paragraph_is_hard_split()
    {
        var note = MarkdownParser.Parse("g.md", string.Join(' ', Enumerable.Repeat("palavra", 1000)));
        var chunks = Chunker.Split(note, maxChars: 500);
        Assert.All(chunks, c => Assert.True(c.Text.Length <= 500));
        Assert.Equal(1000, chunks.Sum(c => c.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length));
    }

    [Fact]
    public void Hash_is_stable_and_content_sensitive()
    {
        var a = Chunker.Split(MarkdownParser.Parse("n.md", "# N\ntexto"));
        var b = Chunker.Split(MarkdownParser.Parse("n.md", "# N\ntexto"));
        var c = Chunker.Split(MarkdownParser.Parse("n.md", "# N\ntexto alterado"));
        Assert.Equal(a[0].Hash, b[0].Hash);
        Assert.NotEqual(a[0].Hash, c[0].Hash);
    }
}

public class PathFilterTests
{
    private readonly PathFilter _filter = new(["private/", "Arquivo Morto/"]);

    [Theory]
    [InlineData("Projetos/Nota.md", true)]
    [InlineData("Nota.MD", true)]
    [InlineData("imagem.png", false)]
    [InlineData(".obsidian/workspace.md", false)]
    [InlineData("Pasta/.trash/x.md", false)]
    [InlineData("private/senha.md", false)]
    [InlineData("PRIVATE/senha.md", false)]
    [InlineData("Arquivo Morto/velho.md", false)]
    [InlineData("Projetos/private/ok.md", true)]
    public void Filters_paths(string path, bool expected) => Assert.Equal(expected, _filter.IsIndexable(path));
}

public class GitDiffParserTests
{
    [Fact]
    public void Parses_name_status_z_output()
    {
        var output = "M\0a.md\0A\0Pasta/Nova Nota.md\0D\0velha.md\0R087\0de.md\0para.md\0";
        var changes = GitRepository.ParseNameStatus(output);

        Assert.Equal(
            [
                new FileChange(ChangeKind.Modified, "a.md"),
                new FileChange(ChangeKind.Added, "Pasta/Nova Nota.md"),
                new FileChange(ChangeKind.Deleted, "velha.md"),
                new FileChange(ChangeKind.Renamed, "para.md", "de.md"),
            ],
            changes);
    }
}

public class McpContractTests
{
    [Fact]
    public void Registers_six_read_only_tools_with_schemas()
    {
        var services = new ServiceCollection();
        services.AddMcpServer().WithTools<ObsidianRag.Server.Mcp.VaultTools>();
        using var provider = services.BuildServiceProvider();
        var tools = provider.GetServices<McpServerTool>()
            .ToDictionary(t => t.ProtocolTool.Name);

        Assert.Equal(
            ["get_note", "get_note_links", "list_notes", "list_tags", "recent_notes", "search_notes"],
            tools.Keys.Order());
        Assert.All(tools.Values, t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));

        var schema = tools["search_notes"].ProtocolTool.InputSchema.GetRawText();
        Assert.Contains("\"query\"", schema);
        Assert.Contains("\"since\"", schema);
        Assert.Contains("\"required\":[\"query\"]", schema.Replace(" ", ""));
    }
}

public class SecurityTests
{
    [Fact]
    public void GitHub_signature_validates_hmac_of_body()
    {
        var body = Encoding.UTF8.GetBytes("{\"ref\":\"refs/heads/main\"}");
        var signature = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("s3cret"), body));

        Assert.True(GitHubSignature.IsValid("s3cret", body, signature));
        Assert.False(GitHubSignature.IsValid("wrong", body, signature));
        Assert.False(GitHubSignature.IsValid("s3cret", body, null));
        Assert.False(GitHubSignature.IsValid("s3cret", body, "sha1=abc"));
    }

    [Fact]
    public void New_tokens_are_unique_and_hash_deterministically()
    {
        var t1 = TokenHasher.NewToken();
        Assert.StartsWith("orag_", t1);
        Assert.NotEqual(t1, TokenHasher.NewToken());
        Assert.Equal(TokenHasher.Hash(t1), TokenHasher.Hash(t1));
    }

    [Fact]
    public void Railway_database_url_becomes_npgsql_connection_string()
    {
        var cs = ConnectionStrings.Normalize("postgresql://postgres:p%40ss@db.railway.internal:5432/railway?sslmode=disable");
        Assert.Contains("Host=db.railway.internal", cs);
        Assert.Contains("Database=railway", cs);
        Assert.Contains("Username=postgres", cs);
        Assert.Contains("Password=p@ss", cs);
        Assert.Contains("SSL Mode=Disable", cs);
        Assert.Equal("Host=x", ConnectionStrings.Normalize("Host=x"));
    }
}
