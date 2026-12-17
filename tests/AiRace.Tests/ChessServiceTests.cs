using AiRace.Core;

namespace AiRace.Tests;

public class ChessServiceTests
{
    [Fact]
    public void ChessService_ValidatesAndAppliesUciMoves()
    {
        var service = new ChessService();
        Assert.Equal(ChessSide.White, service.SideToMove);
        Assert.Contains("e2e4", service.LegalUciMoves());

        Assert.True(service.TryValidateUci("e2e4", out var m1, out _));
        Assert.True(service.TryApplyValidated(m1, ModelSlot.A, "a", out var r1));
        Assert.Equal("e2e4", r1.Uci);
        Assert.Equal(ChessSide.White, r1.Side);
        Assert.Equal(ChessSide.Black, service.SideToMove);

        Assert.True(service.TryValidateUci("e7e5", out var m2, out _));
        Assert.True(service.TryApplyValidated(m2, ModelSlot.B, "b", out var r2));
        Assert.Equal("e7e5", r2.Uci);
        Assert.Equal(ChessSide.Black, r2.Side);
        Assert.Equal(2, service.Moves.Count);
    }

    [Theory]
    [InlineData("e2e5")]
    [InlineData("g1f4")]
    [InlineData("not a move")]
    [InlineData("")]
    [InlineData("e2e4q")]
    public void ChessService_RejectsInvalidMoves(string raw)
    {
        var service = new ChessService();
        Assert.False(service.TryValidateUci(raw, out _, out var reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void ChessService_ResetRestoresInitialPosition()
    {
        var service = new ChessService();
        service.TryValidateUci("e2e4", out var m, out _);
        service.TryApplyValidated(m, ModelSlot.A, "a", out _);
        Assert.Single(service.Moves);

        service.Reset();
        Assert.Empty(service.Moves);
        Assert.Equal(ChessSide.White, service.SideToMove);
        Assert.Contains("e2e4", service.LegalUciMoves());
    }

    [Fact]
    public void ChessService_DetectsCheckmate()
    {
        var service = new ChessService();
        // Fool's mate: f3 e5, g4 Qh4#
        foreach (var uci in new[] { "f2f3", "e7e5", "g2g4", "d8h4" })
        {
            Assert.True(service.TryValidateUci(uci, out var m, out var reason), reason);
            Assert.True(service.TryApplyValidated(m, uci.Length > 0 && char.IsUpper(uci[0]) ? ModelSlot.B : (service.SideToMove == ChessSide.White ? ModelSlot.A : ModelSlot.B), "x", out _));
        }

        var result = service.GetRuleBasedResult();
        Assert.NotNull(result);
        Assert.Contains("Checkmate", result!.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ChessSide.Black, result.Winner);
    }
}
