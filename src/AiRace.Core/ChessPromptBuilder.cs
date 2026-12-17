using System.Text;

namespace AiRace.Core;

/// <summary>
/// Builds deterministic messages for a chess turn. The request is presented as a
/// normal user/assistant chat (the model plays itself; the other side appears as user).
/// </summary>
public static class ChessPromptBuilder
{
    public const string DefaultSystemPrompt =
        "You are playing a chess game. You play the side whose turn it is. " +
        "Reply with exactly one legal move in UCI format only (for example: e2e4, g8f6, e7e8q, e1g1). " +
        "Do not include any other text, explanation, punctuation, or formatting.";

    public static IReadOnlyList<ChatMessage> BuildMessages(
        string systemPrompt,
        string fen,
        string boardText,
        IReadOnlyList<string> legalUciMoves,
        IReadOnlyList<ChessMoveRecord> moves,
        ModelSlot activeSlot,
        string? invalidRawResponse,
        string? invalidReason)
    {
        var messages = new List<ChatMessage>
        {
            new() { Role = "system", Content = string.IsNullOrWhiteSpace(systemPrompt) ? DefaultSystemPrompt : systemPrompt },
            new() { Role = "user", Content = BuildStateMessage(fen, boardText, legalUciMoves, moves) }
        };

        foreach (var move in moves)
        {
            var role = move.Slot == activeSlot ? "assistant" : "user";
            messages.Add(new ChatMessage { Role = role, Content = move.Uci });
        }

        if (invalidRawResponse != null)
        {
            messages.Add(new ChatMessage
            {
                Role = "user",
                Content = $"Your previous response was not a legal UCI move for this position (`{invalidRawResponse}`; reason: {invalidReason}). " +
                          "Reply with exactly one legal UCI move."
            });
        }

        return messages;
    }

    private static string BuildStateMessage(
        string fen,
        string boardText,
        IReadOnlyList<string> legalUciMoves,
        IReadOnlyList<ChessMoveRecord> moves)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Current chess game state:");
        sb.AppendLine($"FEN: {fen}");
        sb.AppendLine("Board (rank 8 to 1):");
        sb.AppendLine(boardText.TrimEnd());
        sb.AppendLine();
        sb.AppendLine("Moves played so far (UCI, chronological):");
        if (moves.Count == 0)
        {
            sb.AppendLine("(none; the game has just started)");
        }
        else
        {
            foreach (var m in moves)
            {
                sb.AppendLine($"{m.Number}{(m.Side == ChessSide.White ? "." : "...")} {m.Uci}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("Legal UCI moves in the current position:");
        sb.AppendLine(legalUciMoves.Count == 0 ? "(none)" : string.Join(" ", legalUciMoves));
        sb.AppendLine();
        sb.Append("Reply with exactly one legal UCI move from that list and nothing else.");
        return sb.ToString();
    }
}
