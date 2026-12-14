using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Options;
using ObsidianRag.Server.Options;

namespace ObsidianRag.Server.Vault;

public enum ChangeKind { Added, Modified, Deleted, Renamed }

public sealed record FileChange(ChangeKind Kind, string Path, string? OldPath = null);

/// <summary>Thin wrapper over the git CLI for the vault clone on the volume.</summary>
public sealed class GitRepository(IOptions<VaultOptions> options, ILogger<GitRepository> logger)
{
    private readonly VaultOptions _options = options.Value;

    public string WorkTree => _options.LocalPath;

    /// <summary>Clones on first run, then fetches the configured branch. Returns the remote HEAD sha.</summary>
    public async Task<string> FetchAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.RepoUrl))
            throw new InvalidOperationException("Vault:RepoUrl is not configured.");

        if (Directory.Exists(Path.Combine(WorkTree, ".git")) &&
            (await RunAsync(ct, ["remote", "get-url", "origin"])).Trim() != _options.RepoUrl)
        {
            // Vault:RepoUrl changed: start over from a fresh clone. The old last_sha will not exist in it,
            // so the indexer runs a full sync and drops the notes of the previous repository.
            logger.LogWarning("Vault:RepoUrl changed; replacing the clone in {Path}", WorkTree);
            ClearWorkTree();
        }

        if (!Directory.Exists(Path.Combine(WorkTree, ".git")))
        {
            Directory.CreateDirectory(WorkTree);
            logger.LogInformation("Cloning vault branch {Branch} into {Path}", _options.Branch, WorkTree);
            await RunAsync(ct, AuthArgs(["clone", "--branch", _options.Branch, "--single-branch", _options.RepoUrl, "."]));
        }
        else
        {
            await RunAsync(ct, AuthArgs(["fetch", "--prune", "origin",
                $"+refs/heads/{_options.Branch}:refs/remotes/origin/{_options.Branch}"]));
        }

        return (await RunAsync(ct, ["rev-parse", $"refs/remotes/origin/{_options.Branch}"])).Trim();
    }

    public async Task CheckoutAsync(string sha, CancellationToken ct) =>
        await RunAsync(ct, ["reset", "--hard", "--quiet", sha]);

    public async Task<bool> CommitExistsAsync(string sha, CancellationToken ct)
    {
        try { await RunAsync(ct, ["cat-file", "-e", $"{sha}^{{commit}}"]); return true; }
        catch (GitException) { return false; }
    }

    public async Task<IReadOnlyList<FileChange>> DiffAsync(string fromSha, string toSha, CancellationToken ct) =>
        ParseNameStatus(await RunAsync(ct, ["diff", "--name-status", "-z", "-M", "--no-color", fromSha, toSha]));

    public async Task<IReadOnlyList<string>> ListFilesAsync(string sha, CancellationToken ct) =>
        (await RunAsync(ct, ["ls-tree", "-r", "-z", "--name-only", sha]))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);

    public async Task<DateTimeOffset> CommitTimeAsync(string sha, CancellationToken ct) =>
        DateTimeOffset.Parse((await RunAsync(ct, ["show", "-s", "--format=%cI", sha])).Trim(),
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Last commit time per path, from one pass over the history (used on full reindex).</summary>
    public async Task<Dictionary<string, DateTimeOffset>> LastModifiedAsync(string sha, CancellationToken ct)
    {
        var output = await RunAsync(ct, ["log", "--format=@@%cI", "--name-only", "--no-renames", sha]);
        var result = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        DateTimeOffset current = default;
        foreach (var line in output.Split('\n'))
        {
            if (line.StartsWith("@@")) current = DateTimeOffset.Parse(line[2..], System.Globalization.CultureInfo.InvariantCulture);
            else if (line.Length > 0) result.TryAdd(line, current);
        }
        return result;
    }

    public Task<string> ReadFileAsync(string path, CancellationToken ct) =>
        File.ReadAllTextAsync(Path.Combine(WorkTree, path), Encoding.UTF8, ct);

    /// <summary>Parses `git diff --name-status -z` output.</summary>
    public static IReadOnlyList<FileChange> ParseNameStatus(string output)
    {
        var parts = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var changes = new List<FileChange>();
        for (var i = 0; i < parts.Length; i++)
        {
            var status = parts[i];
            switch (status[0])
            {
                case 'A': changes.Add(new FileChange(ChangeKind.Added, parts[++i])); break;
                case 'M': case 'T': changes.Add(new FileChange(ChangeKind.Modified, parts[++i])); break;
                case 'D': changes.Add(new FileChange(ChangeKind.Deleted, parts[++i])); break;
                case 'R':
                    var oldPath = parts[++i];
                    changes.Add(new FileChange(ChangeKind.Renamed, parts[++i], oldPath));
                    break;
                case 'C': i++; changes.Add(new FileChange(ChangeKind.Added, parts[++i])); break;
                default: i++; break;
            }
        }
        return changes;
    }

    /// <summary>Empties the clone folder but keeps the folder itself, which may be a volume mount point.</summary>
    private void ClearWorkTree()
    {
        var root = new DirectoryInfo(WorkTree);
        foreach (var file in root.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            file.Attributes = FileAttributes.Normal;
        foreach (var dir in root.EnumerateDirectories()) dir.Delete(recursive: true);
        foreach (var file in root.EnumerateFiles()) file.Delete();
    }

    private string[] AuthArgs(string[] args)
    {
        if (string.IsNullOrWhiteSpace(_options.GitToken)) return args;
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"x-access-token:{_options.GitToken}"));
        return ["-c", $"http.extraHeader=Authorization: Basic {basic}", .. args];
    }

    private async Task<string> RunAsync(CancellationToken ct, string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = WorkTree,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.quotepath=false");
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var process = Process.Start(psi) ?? throw new GitException("Could not start git.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        if (process.ExitCode != 0)
        {
            // Never log the arguments: they may carry the auth header.
            var verb = args.FirstOrDefault(a => !a.StartsWith('-') && !a.StartsWith("http.")) ?? "?";
            throw new GitException($"git {verb} failed ({process.ExitCode}): {(await stderr).Trim()}");
        }
        return await stdout;
    }
}

public sealed class GitException(string message) : Exception(message);
