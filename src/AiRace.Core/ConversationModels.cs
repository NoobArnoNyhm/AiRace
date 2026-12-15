namespace AiRace.Core;

public enum ModelSlot
{
    A,
    B
}

public static class ModelSlotExtensions
{
    public static string Label(this ModelSlot slot) => slot == ModelSlot.A ? "Model A" : "Model B";

    public static ModelSlot Other(this ModelSlot slot) => slot == ModelSlot.A ? ModelSlot.B : ModelSlot.A;
}

public sealed record ConversationTurn(ModelSlot Slot, string ModelName, string Content);

public sealed record ConversationSnapshot(
    string Topic,
    string SystemPrompt,
    string ModelAName,
    string ModelBName,
    IReadOnlyList<ConversationTurn> Turns);

public sealed record ContextUsage(
    ModelSlot Slot,
    string ModelName,
    int RequestNumber,
    int PromptChars,
    int EstimatedPromptTokens,
    int? PromptEvalCount,
    int? EvalCount)
{
    public string ToDisplayString()
    {
        var actual = PromptEvalCount.HasValue ? PromptEvalCount.Value.ToString() : "n/a";
        var eval = EvalCount.HasValue ? EvalCount.Value.ToString() : "n/a";
        return $"{Slot.Label()} ({ModelName}) req#{RequestNumber}: prompt ~{EstimatedPromptTokens} tok est. ({PromptChars} chars), " +
               $"Ollama prompt tokens: {actual}, output tokens: {eval}";
    }
}
