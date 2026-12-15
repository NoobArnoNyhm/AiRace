using AiRace.Core;

namespace AiRace.Tests;

public class PromptBuilderTests
{
    [Fact]
    public void BuildMessages_PresentsConversationAsHumanChat_NoModelLabels()
    {
        var snapshot = new ConversationSnapshot(
            Topic: "  Is AI useful?  ",
            SystemPrompt: "Be concise.",
            ModelAName: "model-a:latest",
            ModelBName: "model-b:latest",
            Turns: Array.Empty<ConversationTurn>());

        var messages = PromptBuilder.BuildMessages(snapshot, ModelSlot.A);

        Assert.Equal(2, messages.Count);
        Assert.Equal("system", messages[0].Role);
        Assert.Equal("Be concise.", messages[0].Content);
        Assert.Equal("user", messages[1].Role);
        Assert.Equal("Is AI useful?", messages[1].Content);

        // Must not leak "other AI/model" framing.
        var all = string.Join("\n", messages.Select(m => m.Content));
        Assert.DoesNotContain("Model A", all);
        Assert.DoesNotContain("Model B", all);
        Assert.DoesNotContain("other AI", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("speaks first", all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildMessages_OmitsSystem_WhenEmpty()
    {
        var snapshot = new ConversationSnapshot("Topic", "", "a", "b", Array.Empty<ConversationTurn>());

        var messages = PromptBuilder.BuildMessages(snapshot, ModelSlot.A);

        Assert.Single(messages);
        Assert.Equal("user", messages[0].Role);
        Assert.Equal("Topic", messages[0].Content);
    }

    [Fact]
    public void BuildMessages_MapsTurnsFromNextSpeakerPerspective()
    {
        var turns = new List<ConversationTurn>
        {
            new(ModelSlot.A, "model-a:latest", "First answer"),
            new(ModelSlot.B, "model-b:latest", "Second answer\nwith lines"),
            new(ModelSlot.A, "model-a:latest", "Third answer")
        };
        var snapshot = new ConversationSnapshot("Topic", "System", "model-a:latest", "model-b:latest", turns);

        // For Model B: A's turns look like user, B's own turn looks like assistant.
        var forB = PromptBuilder.BuildMessages(snapshot, ModelSlot.B);
        Assert.Equal("system", forB[0].Role);
        Assert.Equal("user", forB[1].Role);      // topic
        Assert.Equal("Topic", forB[1].Content);
        Assert.Equal("user", forB[2].Role);      // A turn
        Assert.Equal("First answer", forB[2].Content);
        Assert.Equal("assistant", forB[3].Role); // B's own turn
        Assert.Equal("Second answer\nwith lines", forB[3].Content);
        Assert.Equal("user", forB[4].Role);      // A turn
        Assert.Equal("Third answer", forB[4].Content);

        // For Model A: A's turns are assistant, B's are user.
        var forA = PromptBuilder.BuildMessages(snapshot, ModelSlot.A);
        Assert.Equal("assistant", forA[2].Role); // A
        Assert.Equal("user", forA[3].Role);      // B
        Assert.Equal("assistant", forA[4].Role); // A
    }

    [Fact]
    public void BuildMessages_SameModel_StillUsesRolePerspectiveOnly()
    {
        var turns = new List<ConversationTurn>
        {
            new(ModelSlot.A, "same", "hello")
        };
        var snapshot = new ConversationSnapshot("Topic", "System", "same", "same", turns);

        var forA = PromptBuilder.BuildMessages(snapshot, ModelSlot.A);
        var forB = PromptBuilder.BuildMessages(snapshot, ModelSlot.B);

        // Same content, different role mapping for the existing turn.
        Assert.Equal("assistant", forA[2].Role);
        Assert.Equal("user", forB[2].Role);
        Assert.Equal(forA[2].Content, forB[2].Content);

        // No model names/slot labels leak into messages.
        var all = string.Join("\n", forA.Concat(forB).Select(m => m.Content));
        Assert.DoesNotContain("same", all); // model name shouldn't appear (topic/system don't contain it)
        Assert.DoesNotContain("Model A", all);
        Assert.DoesNotContain("Model B", all);
    }

    [Fact]
    public void EstimateCharCount_AndTokens_AreReasonable()
    {
        var msgs = new List<ChatMessage>
        {
            new() { Role = "user", Content = "1234" }
        };
        var chars = PromptBuilder.EstimateCharCount(msgs);
        Assert.True(chars >= 4);
        var tokens = PromptBuilder.EstimateTokensFromChars(chars);
        Assert.True(tokens >= 1);
    }
}
