namespace AiRace.Core;

/// <summary>
/// Builds deterministic Ollama chat messages from a conversation snapshot.
/// The conversation is presented as a normal user/assistant chat so the model
/// experiences it as interacting with a human user (no "other AI/model" framing).
/// The same construction is used for both slots; only the perspective (which slot is "assistant") differs.
/// </summary>
public static class PromptBuilder
{
    public static IReadOnlyList<ChatMessage> BuildMessages(ConversationSnapshot snapshot, ModelSlot nextSpeaker)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        if (string.IsNullOrWhiteSpace(snapshot.Topic)) throw new ArgumentException("Topic is required.", nameof(snapshot));

        var messages = new List<ChatMessage>();
        if (!string.IsNullOrWhiteSpace(snapshot.SystemPrompt))
        {
            messages.Add(new ChatMessage { Role = "system", Content = snapshot.SystemPrompt });
        }

        // Present the topic as the initial user message. Prior turns are mapped so that
        // the next speaker sees its own previous messages as "assistant" and the other
        // participant's messages as "user" (i.e., a human).
        messages.Add(new ChatMessage { Role = "user", Content = snapshot.Topic.Trim() });

        foreach (var turn in snapshot.Turns)
        {
            var role = turn.Slot == nextSpeaker ? "assistant" : "user";
            messages.Add(new ChatMessage { Role = role, Content = turn.Content ?? string.Empty });
        }

        // If the last message would be from assistant (shouldn't happen in normal alternation),
        // add a small user nudge so the model responds. In normal A/B alternation this is not needed.
        if (messages.Count > 0 && string.Equals(messages[^1].Role, "assistant", StringComparison.Ordinal))
        {
            messages.Add(new ChatMessage { Role = "user", Content = "Please continue." });
        }

        return messages;
    }

    /// <summary>
    /// Estimates prompt size in characters (simple proxy for context usage).
    /// </summary>
    public static int EstimateCharCount(IReadOnlyList<ChatMessage> messages)
    {
        if (messages is null) return 0;
        var total = 0;
        foreach (var m in messages)
        {
            total += (m.Role?.Length ?? 0) + (m.Content?.Length ?? 0) + 8; // small overhead
        }
        return total;
    }

    /// <summary>
    /// Rough token estimate from characters. This is only an approximation.
    /// </summary>
    public static int EstimateTokensFromChars(int charCount)
    {
        if (charCount <= 0) return 0;
        // Rough heuristic: ~4 chars per token for English/mixed text.
        return (int)Math.Ceiling(charCount / 4.0);
    }
}
