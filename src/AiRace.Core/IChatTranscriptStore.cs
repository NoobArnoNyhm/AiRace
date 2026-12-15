namespace AiRace.Core;

public interface IChatTranscriptStore
{
    string ChatsDirectory { get; }
    string CreateTranscriptFile(DateTime localNow, string topic, string systemPrompt, string modelAName, string modelBName);
    void AppendTurn(string filePath, ConversationTurn turn);
}
