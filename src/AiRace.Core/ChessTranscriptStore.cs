using System.Globalization;
using System.Text;

namespace AiRace.Core;

/// <summary>
/// Writes chess game logs using the same exclusive timestamped filename scheme as discussions.
/// </summary>
public sealed class ChessTranscriptStore
{
    private readonly string _directory;

    public ChessTranscriptStore(string directory)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
    }

    public string Directory => _directory;

    public string CreateGameFile(DateTime localNow, string whiteModel, string blackModel, string systemPrompt)
    {
        System.IO.Directory.CreateDirectory(_directory);
        var baseName = localNow.ToString("yyyy-MM-dd_HH_mm", CultureInfo.InvariantCulture);
        var header = BuildHeader(localNow, whiteModel, blackModel, systemPrompt);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(header);

        for (var i = 1; i < 100000; i++)
        {
            var suffix = i == 1 ? string.Empty : "_" + i.ToString(CultureInfo.InvariantCulture);
            var fullPath = Path.Combine(_directory, baseName + suffix + ".txt");
            try
            {
                using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
                return fullPath;
            }
            catch (IOException) when (File.Exists(fullPath))
            {
                // collision; try next suffix
            }
        }
        throw new IOException($"Could not allocate a unique chess game file name in '{_directory}'.");
    }

    public void AppendLine(string filePath, string line)
    {
        using var stream = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.WriteLine(line);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    public static string BuildHeader(DateTime localNow, string whiteModel, string blackModel, string systemPrompt)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== AI Conversation Race: Chess ===");
        sb.AppendLine($"Started (local): {localNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"White (Model A, moves first): {whiteModel}");
        sb.AppendLine($"Black (Model B, moves second): {blackModel}");
        sb.AppendLine();
        sb.AppendLine("Chess system prompt:");
        sb.AppendLine("<<<SYSTEM_PROMPT>>>");
        sb.AppendLine(systemPrompt ?? string.Empty);
        sb.AppendLine("<<<END_SYSTEM_PROMPT>>>");
        sb.AppendLine();
        sb.AppendLine("=== Game log ===");
        sb.AppendLine();
        return sb.ToString();
    }
}
