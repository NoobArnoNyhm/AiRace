using System.Windows.Media;

namespace AiRace.Models;

public sealed class ChessSquareDisplay
{
    public string Square { get; init; } = string.Empty;
    public string PieceSymbol { get; init; } = string.Empty;
    public Color SquareColor { get; init; }
}
