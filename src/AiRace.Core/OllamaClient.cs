using System.Net.Http.Json;
using System.Text.Json;

namespace AiRace.Core;

public sealed class OllamaClient
{
    private readonly HttpClient _httpClient;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public OllamaClient(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<IReadOnlyList<string>> GetModelNamesAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync("/api/tags", cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Failed to load models from /api/tags (HTTP {(int)response.StatusCode}): {TrimForError(body)}");
        }

        TagsResponse? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<TagsResponse>(body, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Failed to parse /api/tags response: {ex.Message}. Body: {TrimForError(body)}", ex);
        }

        var names = (parsed?.Models ?? new List<ModelInfo>())
            .Select(m => m.Name?.Trim())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return names;
    }

    public async Task<ChatResult> ChatAsync(string model, IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("Model is required.", nameof(model));
        if (messages is null || messages.Count == 0) throw new ArgumentException("At least one message is required.", nameof(messages));

        var request = new ChatRequest
        {
            Model = model,
            Messages = messages.ToList(),
            Stream = false
        };

        using var response = await _httpClient.PostAsJsonAsync("/api/chat", request, JsonOptions, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Chat request failed for model '{model}' (HTTP {(int)response.StatusCode}): {TrimForError(body)}");
        }

        ChatResponse? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ChatResponse>(body, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Failed to parse /api/chat response for model '{model}': {ex.Message}. Body: {TrimForError(body)}", ex);
        }

        if (!string.IsNullOrWhiteSpace(parsed?.Error))
        {
            throw new InvalidOperationException($"Ollama returned an error for model '{model}': {parsed!.Error}");
        }

        if (parsed is null || !parsed.Done)
        {
            throw new InvalidOperationException($"Ollama returned an incomplete response for model '{model}' (done=false or missing). Body: {TrimForError(body)}");
        }

        var content = parsed.Message?.Content;
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException($"Ollama returned an empty response for model '{model}'. Body: {TrimForError(body)}");
        }

        return new ChatResult
        {
            Content = content,
            PromptEvalCount = parsed.PromptEvalCount,
            EvalCount = parsed.EvalCount
        };
    }

    private static string TrimForError(string? body)
    {
        if (string.IsNullOrEmpty(body)) return "<empty>";
        const int max = 500;
        var trimmed = body.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max] + "...";
    }
}
