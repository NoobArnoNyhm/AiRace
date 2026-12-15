using System.Globalization;
using System.Text;

namespace AiRace.Core;

public sealed class ChatTranscriptStore : IChatTranscriptStore
{
    private readonly string _chatsDirectory;

    public ChatTranscriptStore(string chatsDirectory)
    {
        _chatsDirectory = chatsDirectory ?? throw new ArgumentNullException(nameof(chatsDirectory));
    }

    public string ChatsDirectory => _chatsDirectory;

    /// <summary>
    /// Creates the chats directory if needed and exclusively creates a new transcript file.
    /// Returns the full path. Throws IOException/UnauthorizedAccessException on failure.
    /// </summary>
    public string CreateTranscriptFile(DateTime localNow, string topic, string systemPrompt, string modelAName, string modelBName)
    {
        Directory.CreateDirectory(_chatsDirectory);

        var baseName = localNow.ToString("yyyy-MM-dd_HH_mm", CultureInfo.InvariantCulture);
        var header = BuildHeader(localNow, topic, systemPrompt, modelAName, modelBName);
        var headerBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(header);

        // Reserve with exclusive create so concurrent starts cannot overwrite an existing chat.
        for (var i = 1; i < 100000; i++)
        {
            var suffix = i == 1 ? string.Empty : "_" + i.ToString(CultureInfo.InvariantCulture);
            var fileName = baseName + suffix + ".txt";
            var fullPath = Path.Combine(_chatsDirectory, fileName);
            try
            {
                using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                stream.Write(headerBytes, 0, headerBytes.Length);
                stream.Flush(flushToDisk: true);
                return fullPath;
            }
            catch (IOException) when (File.Exists(fullPath))
            {
                // Collision for this minute/suffix; try next.
            }
        }

        throw new IOException($"Could not allocate a unique chat file name in '{_chatsDirectory}' for base name '{baseName}'.");
    }

    /// <summary>
    /// Appends a completed turn to the transcript file and flushes to disk.
    /// </summary>
    public void AppendTurn(string filePath, ConversationTurn turn)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path is required.", nameof(filePath));
        if (turn is null) throw new ArgumentNullException(nameof(turn));

        var entry = BuildTurnEntry(turn);
        // Append with explicit flush to ensure the write is durable before the next request.
        using var stream = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(entry);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    public static string BuildHeader(DateTime localNow, string topic, string systemPrompt, string modelAName, string modelBName)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== AI Conversation Race ===");
        sb.AppendLine($"Started (local): {localNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"Model A (speaks first): {modelAName}");
        sb.AppendLine($"Model B (speaks second): {modelBName}");
        sb.AppendLine();
        sb.AppendLine("Shared system prompt:");
        sb.AppendLine("<<<SYSTEM_PROMPT>>>");
        sb.AppendLine(systemPrompt ?? string.Empty);
        sb.AppendLine("<<<END_SYSTEM_PROMPT>>>");
        sb.AppendLine();
        sb.AppendLine("Original topic/statement:");
        sb.AppendLine("<<<TOPIC>>>");
        sb.AppendLine((topic ?? string.Empty).TrimEnd());
        sb.AppendLine("<<<END_TOPIC>>>");
        sb.AppendLine();
        sb.AppendLine("=== Transcript ===");
        sb.AppendLine();
        return sb.ToString();
    }

    public static string BuildTurnEntry(ConversationTurn turn)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{turn.Slot.Label()} ({turn.ModelName}):");
        sb.AppendLine(turn.Content ?? string.Empty);
        sb.AppendLine();
        sb.AppendLine("--------------------------------------------------");
        sb.AppendLine();
        return sb.ToString();
    }
}
