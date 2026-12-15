namespace AiRace.Core;

public sealed class AppSettings
{
    public string OllamaBaseUrl { get; set; } = "http://localhost:11434";
    /// <summary>
    /// HTTP request timeout in seconds. Generation can take a long time for large models.
    /// </summary>
    public int RequestTimeoutSeconds { get; set; } = 1800;
}
