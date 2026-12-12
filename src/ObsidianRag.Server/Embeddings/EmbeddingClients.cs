using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using ObsidianRag.Server.Options;

namespace ObsidianRag.Server.Embeddings;

public enum EmbeddingPurpose { Document, Query }

public interface IEmbeddingClient
{
    int Dimensions { get; }
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken ct);
}

/// <summary>
/// Any OpenAI-compatible POST {BaseUrl}/embeddings endpoint: OpenAI, Voyage AI, Hugging Face TEI, Ollama, etc.
/// </summary>
public sealed class OpenAiCompatibleEmbeddingClient(HttpClient http, IOptions<EmbeddingOptions> options, ILogger<OpenAiCompatibleEmbeddingClient> logger)
    : IEmbeddingClient
{
    private readonly EmbeddingOptions _options = options.Value;

    public int Dimensions => _options.Dimensions;

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken ct)
    {
        var results = new List<float[]>(inputs.Count);
        foreach (var batch in inputs.Chunk(Math.Max(1, _options.BatchSize)))
            results.AddRange(await EmbedBatchAsync(batch, purpose, ct));
        return results;
    }

    private async Task<IReadOnlyList<float[]>> EmbedBatchAsync(string[] batch, EmbeddingPurpose purpose, CancellationToken ct)
    {
        var inputType = purpose == EmbeddingPurpose.Query ? _options.InputTypeQuery : _options.InputTypeDocument;
        var body = new EmbeddingRequest(_options.Model, batch, string.IsNullOrWhiteSpace(inputType) ? null : inputType);
        var url = _options.BaseUrl.TrimEnd('/') + "/embeddings";

        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
            if (!string.IsNullOrWhiteSpace(_options.ApiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

            using var response = await http.SendAsync(request, ct);
            var retryable = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
            if (retryable && attempt < 6)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
                logger.LogWarning("Embedding API returned {Status}; retrying in {Delay}s", (int)response.StatusCode, delay.TotalSeconds);
                await Task.Delay(delay, ct);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Embedding API returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");

            var payload = await response.Content.ReadFromJsonAsync<EmbeddingResponse>(ct)
                ?? throw new InvalidOperationException("Empty embedding response.");
            var vectors = payload.Data.OrderBy(d => d.Index).Select(d => d.Embedding).ToList();
            if (vectors.Count != batch.Length)
                throw new InvalidOperationException($"Expected {batch.Length} embeddings, got {vectors.Count}.");
            if (vectors.Any(v => v.Length != _options.Dimensions))
                throw new InvalidOperationException(
                    $"Model {_options.Model} returned {vectors[0].Length} dimensions but Embeddings:Dimensions is {_options.Dimensions}.");
            return vectors;
        }
    }

    private sealed record EmbeddingRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] string[] Input,
        [property: JsonPropertyName("input_type"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InputType);

    private sealed record EmbeddingResponse([property: JsonPropertyName("data")] List<EmbeddingItem> Data);

    private sealed record EmbeddingItem(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("embedding")] float[] Embedding);
}

/// <summary>
/// Deterministic hashed bag-of-words vectors. Only for local development and tests without an API key:
/// it matches shared words, not meaning.
/// </summary>
public sealed class FakeEmbeddingClient(IOptions<EmbeddingOptions> options) : IEmbeddingClient
{
    public int Dimensions => options.Value.Dimensions;

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken ct)
    {
        IReadOnlyList<float[]> vectors = inputs.Select(Embed).ToList();
        return Task.FromResult(vectors);
    }

    private float[] Embed(string text)
    {
        var vector = new float[Dimensions];
        foreach (var word in text.ToLowerInvariant().Split((char[])[' ', '\n', '\t', '.', ',', ':', ';', '!', '?', '(', ')', '[', ']', '#'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var hash = MD5.HashData(Encoding.UTF8.GetBytes(word));
            vector[BitConverter.ToUInt32(hash, 0) % (uint)Dimensions] += 1f;
        }
        var norm = MathF.Sqrt(vector.Sum(v => v * v));
        if (norm > 0) for (var i = 0; i < vector.Length; i++) vector[i] /= norm;
        else vector[0] = 1f;
        return vector;
    }
}
