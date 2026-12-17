using System.Globalization;
using System.Reflection;
using System.Text;
using Chess;

namespace AiRace.Core;

public enum ChessSide
{
    White,
    Black
}

public static class ChessSideExtensions
{
    public static ChessSide Other(this ChessSide side) => side == ChessSide.White ? ChessSide.Black : ChessSide.White;
    public static string Display(this ChessSide side) => side == ChessSide.White ? "White" : "Black";
}

public sealed record ChessMoveRecord(
    int Number,
    ChessSide Side,
    ModelSlot Slot,
    string ModelName,
    string Uci,
    string? San);

public sealed record ChessInvalidAttempt(
    ModelSlot Slot,
    string ModelName,
    string RawResponse,
    string Reason);

public sealed record ChessResult(string Text, ChessSide? Winner, string Reason);

/// <summary>
/// Thin wrapper around the chess rules library. Provides:
/// - UCI input validation/parsing
/// - legal-move application
/// - FEN / board text / legal UCI moves
/// - end-game detection
/// - Unicode board squares for the WPF view
/// </summary>
public sealed class ChessService
{
    private ChessBoard _board = new();
    private readonly List<ChessMoveRecord> _moves = new();

    public IReadOnlyList<ChessMoveRecord> Moves => _moves;
    public ChessSide SideToMove => _board.Turn == PieceColor.White ? ChessSide.White : ChessSide.Black;
    public string Fen => _board.ToFen();
    public string AsciiBoard => _board.ToAscii(false);
    public bool IsEndGame => _board.IsEndGame;

    public void Reset()
    {
        _board = new ChessBoard();
        _moves.Clear();
    }

    public IReadOnlyList<string> LegalUciMoves()
    {
        return _board.Moves(false, false)
            .Select(ToUci)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(u => u, StringComparer.Ordinal)
            .ToList();
    }

    public IReadOnlyList<SquareView> GetBoardSquares()
    {
        var squares = new List<SquareView>(64);
        // Board indexer [char file, short rank] with file a->h, rank 1->8.
        for (var rank = 8; rank >= 1; rank--)
        {
            for (var file = 'a'; file <= 'h'; file++)
            {
                var piece = _board[file, (short)rank];
                squares.Add(new SquareView(file.ToString() + rank.ToString(CultureInfo.InvariantCulture), ToUnicode(piece)));
            }
        }
        return squares;
    }

    public bool TryValidateUci(string? raw, out Move move, out string reason)
    {
        move = default!;
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            reason = "The response was empty.";
            return false;
        }

        var uci = raw.Trim();
        if (uci.Length is not (4 or 5))
        {
            reason = "Expected exactly one move in UCI format (4 or 5 characters, e.g. e2e4 or e7e8q).";
            return false;
        }

        var from = uci[..2];
        var to = uci.Substring(2, 2);
        if (!IsSquare(from) || !IsSquare(to))
        {
            reason = "The move did not use valid UCI square names (files a-h, ranks 1-8).";
            return false;
        }

        string? promo = uci.Length == 5 ? uci[4..].ToLowerInvariant() : null;
        if (promo != null && promo is not ("q" or "r" or "b" or "n"))
        {
            reason = "Promotion suffix must be q, r, b, or n.";
            return false;
        }

        try
        {
            var baseMove = new Move(from, to);
            var actual = promo == null ? baseMove : WithPromotion(baseMove, promo);
            if (!_board.IsValidMove(actual))
            {
                reason = "The move is not legal in the current position.";
                return false;
            }
            move = actual;
            return true;
        }
        catch (Exception ex) when (ex is ChessArgumentException or ArgumentException)
        {
            reason = "The move could not be parsed: " + ex.Message;
            return false;
        }
    }

    public bool TryApplyValidated(Move move, ModelSlot slot, string modelName, out ChessMoveRecord record)
    {
        record = default!;
        string? san = null;
        try
        {
            san = _board.ParseToSan(move);
        }
        catch
        {
            // SAN is optional for display; ignore failures.
        }

        var uci = ToUci(move);
        if (!_board.Move(move))
        {
            return false;
        }

        var number = (_moves.Count / 2) + 1;
        record = new ChessMoveRecord(number, move.Piece.Color == PieceColor.White ? ChessSide.White : ChessSide.Black, slot, modelName, uci, san);
        _moves.Add(record);
        return true;
    }

    public ChessResult? GetRuleBasedResult()
    {
        if (!_board.IsEndGame || _board.EndGame is null) return null;

        var type = _board.EndGame.EndgameType;
        var winner = _board.EndGame.WonSide == PieceColor.White ? ChessSide.White :
                     _board.EndGame.WonSide == PieceColor.Black ? ChessSide.Black : (ChessSide?)null;

        var text = type switch
        {
            EndgameType.Checkmate => winner.HasValue ? $"Checkmate — {winner.Value.Display()} wins." : "Checkmate.",
            EndgameType.Stalemate => "Stalemate — draw.",
            EndgameType.InsufficientMaterial => "Draw — insufficient material.",
            EndgameType.FiftyMoveRule => "Draw — fifty-move rule.",
            EndgameType.Repetition => "Draw — threefold repetition.",
            EndgameType.DrawDeclared => "Draw.",
            EndgameType.Resigned => winner.HasValue ? $"{winner.Value.Display()} resigned." : "Resignation.",
            EndgameType.Timeout => winner.HasValue ? $"{winner.Value.Display()} won on time." : "Timeout.",
            _ => $"Game ended ({type})."
        };

        return new ChessResult(text, winner, type.ToString());
    }

    private static bool IsSquare(string s) => s.Length == 2 && s[0] >= 'a' && s[0] <= 'h' && s[1] >= '1' && s[1] <= '8';

    private static Move WithPromotion(Move baseMove, string promo)
    {
        // Gera.Chess exposes PromotionType as an enum; construct the private Move(Move, PromotionType) overload.
        var promotionTypeName = "To" + promo[0].ToString().ToUpperInvariant() + promo[1..];
        var promotionType = Enum.Parse<PromotionType>(promotionTypeName, ignoreCase: true);
        var ctor = typeof(Move).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
            .First(c => c.GetParameters().Length == 2
                        && c.GetParameters()[0].ParameterType == typeof(Move)
                        && c.GetParameters()[1].ParameterType == typeof(PromotionType));
        return (Move)ctor.Invoke(new object[] { baseMove, promotionType })!;
    }

    private static string ToUci(Move move)
    {
        var uci = (move.OriginalPosition.ToString() ?? string.Empty) + (move.NewPosition.ToString() ?? string.Empty);
        if (move.IsPromotion && move.Promotion != null)
        {
            uci += char.ToLowerInvariant(move.Promotion.Type.AsChar);
        }
        return uci;
    }

    private static string ToUnicode(Piece? piece)
    {
        if (piece == null) return "·";
        var white = piece.Color == PieceColor.White;
        return piece.Type.Name switch
        {
            "King" => white ? "♔" : "♚",
            "Queen" => white ? "♕" : "♛",
            "Rook" => white ? "♖" : "♜",
            "Bishop" => white ? "♗" : "♝",
            "Knight" => white ? "♘" : "♞",
            "Pawn" => white ? "♙" : "♟",
            _ => "?"
        };
    }
}

public sealed record SquareView(string Square, string PieceSymbol);
