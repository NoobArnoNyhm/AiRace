using System.IO;
using System.Text.Json;
using AiRace.Core;

namespace AiRace.Infrastructure;

public static class AppSettingsLoader
{
    public static AppSettings Load()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "appsettings.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json")
        };

        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var json = File.ReadAllText(path);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
                if (settings != null)
                {
                    if (string.IsNullOrWhiteSpace(settings.OllamaBaseUrl))
                        settings.OllamaBaseUrl = "http://localhost:11434";
                    if (settings.RequestTimeoutSeconds <= 0)
                        settings.RequestTimeoutSeconds = 1800;
                    return settings;
                }
            }
            catch
            {
                // Fall back to defaults.
            }
        }

        return new AppSettings();
    }
}
