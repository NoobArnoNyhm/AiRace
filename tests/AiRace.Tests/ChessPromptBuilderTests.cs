using AiRace.Core;

namespace AiRace.Tests;

public class ChessPromptBuilderTests
{
    [Fact]
    public void BuildMessages_IncludesSystemStateAndLegalMoves()
    {
        var moves = new[]
        {
            new ChessMoveRecord(1, ChessSide.White, ModelSlot.A, "model-a", "e2e4", "e4"),
            new ChessMoveRecord(1, ChessSide.Black, ModelSlot.B, "model-b", "e7e5", "e5")
        };
        var msgs = ChessPromptBuilder.BuildMessages("SYS", "FEN", "BOARD", new[] { "g1f3", "b1c3" }, moves, ModelSlot.A, null, null);

        Assert.Equal(4, msgs.Count); // system, state, own move (assistant), opponent's move (as user)
        Assert.Equal("system", msgs[0].Role);
        Assert.Equal("SYS", msgs[0].Content);
        Assert.Equal("user", msgs[1].Role);
        Assert.Contains("FEN: FEN", msgs[1].Content);
        Assert.Contains("BOARD", msgs[1].Content);
        Assert.Contains("g1f3 b1c3", msgs[1].Content);
        Assert.Contains("1. e2e4", msgs[1].Content);
        Assert.Contains("1... e7e5", msgs[1].Content);
        Assert.Equal("assistant", msgs[2].Role); // own (A) move
        Assert.Equal("e2e4", msgs[2].Content);
        Assert.Equal("user", msgs[3].Role); // opponent (B) seen as user by A
        Assert.Equal("e7e5", msgs[3].Content);
    }

    [Fact]
    public void BuildMessages_MapsOwnMovesToAssistantAndOpponentToUser()
    {
        var moves = new[]
        {
            new ChessMoveRecord(1, ChessSide.White, ModelSlot.A, "a", "e2e4", "e4"),
            new ChessMoveRecord(1, ChessSide.Black, ModelSlot.B, "b", "e7e5", "e5"),
            new ChessMoveRecord(2, ChessSide.White, ModelSlot.A, "a", "g1f3", "Nf3")
        };

        var forA = ChessPromptBuilder.BuildMessages("SYS", "FEN", "BOARD", Array.Empty<string>(), moves, ModelSlot.A, null, null);
        Assert.Equal("assistant", forA[2].Role); // A's e2e4
        Assert.Equal("user", forA[3].Role);      // B's e7e5
        Assert.Equal("assistant", forA[4].Role); // A's g1f3

        var forB = ChessPromptBuilder.BuildMessages("SYS", "FEN", "BOARD", Array.Empty<string>(), moves, ModelSlot.B, null, null);
        Assert.Equal("user", forB[2].Role);      // A's e2e4
        Assert.Equal("assistant", forB[3].Role); // B's e7e5
        Assert.Equal("user", forB[4].Role);      // A's g1f3
    }

    [Fact]
    public void BuildMessages_RetryIncludesInvalidResponseAndReason()
    {
        var msgs = ChessPromptBuilder.BuildMessages("SYS", "FEN", "BOARD", new[] { "e2e4" }, Array.Empty<ChessMoveRecord>(), ModelSlot.A, "blah", "not uci");

        var last = msgs[^1];
        Assert.Equal("user", last.Role);
        Assert.Contains("blah", last.Content);
        Assert.Contains("not uci", last.Content);
        Assert.Contains("exactly one legal UCI move", last.Content);
    }

    [Fact]
    public void BuildMessages_UsesDefaultSystemPromptWhenBlank()
    {
        var msgs = ChessPromptBuilder.BuildMessages("", "FEN", "BOARD", Array.Empty<string>(), Array.Empty<ChessMoveRecord>(), ModelSlot.A, null, null);
        Assert.Equal(ChessPromptBuilder.DefaultSystemPrompt, msgs[0].Content);
        Assert.Contains("UCI", msgs[0].Content);
    }
}
