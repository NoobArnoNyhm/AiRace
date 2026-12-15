using System.Text.Json.Serialization;

namespace AiRace.Core;

public sealed record TagsResponse
{
    [JsonPropertyName("models")]
    public List<ModelInfo>? Models { get; init; }
}

public sealed record ModelInfo
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }
}

public sealed record ChatRequest
{
    [JsonPropertyName("model")]
    public required string Model { get; init; }

    [JsonPropertyName("messages")]
    public required List<ChatMessage> Messages { get; init; }

    [JsonPropertyName("stream")]
    public bool Stream { get; init; }
}

public sealed record ChatMessage
{
    [JsonPropertyName("role")]
    public required string Role { get; init; }

    [JsonPropertyName("content")]
    public required string Content { get; init; }
}

public sealed record ChatResponse
{
    [JsonPropertyName("model")]
    public string? Model { get; init; }

    [JsonPropertyName("message")]
    public ChatResponseMessage? Message { get; init; }

    [JsonPropertyName("done")]
    public bool Done { get; init; }

    [JsonPropertyName("error")]
    public string? Error { get; init; }

    [JsonPropertyName("prompt_eval_count")]
    public int? PromptEvalCount { get; init; }

    [JsonPropertyName("eval_count")]
    public int? EvalCount { get; init; }
}

public sealed record ChatResponseMessage
{
    [JsonPropertyName("role")]
    public string? Role { get; init; }

    [JsonPropertyName("content")]
    public string? Content { get; init; }
}

public sealed record ChatResult
{
    public required string Content { get; init; }
    /// <summary>Number of prompt tokens evaluated (context/input tokens), when reported by Ollama.</summary>
    public int? PromptEvalCount { get; init; }
    /// <summary>Number of response tokens generated, when reported by Ollama.</summary>
    public int? EvalCount { get; init; }
}
