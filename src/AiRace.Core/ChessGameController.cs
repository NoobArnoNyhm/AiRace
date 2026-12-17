namespace AiRace.Core;

public enum ChessGameState
{
    Idle,
    Running,
    Cancelling
}

public sealed record ChessGameStartRequest(string WhiteModel, string BlackModel, string SystemPrompt);

public interface IChessGameCallbacks
{
    void OnStateChanged(ChessGameState state, string statusMessage);
    void OnGameReset(string board, IReadOnlyList<SquareView> squares, string fen);
    void OnMoveApplied(ChessMoveRecord move, string board, IReadOnlyList<SquareView> squares, string fen, IReadOnlyList<ChessMoveRecord> allMoves);
    void OnInvalidAttempt(ChessInvalidAttempt attempt, int consecutiveCount);
    void OnGameLogEntry(string entry);
    void OnResult(string message, string? loser);
    void OnContextUsageUpdated(ContextUsage usage, ContextUsageTotals totals);
    void OnError(string message);
}

public sealed class ChessGameController
{
    private readonly OllamaClient _client;
    private readonly ChessTranscriptStore _store;
    private readonly ChessService _chess = new();
    private readonly Func<DateTime> _now;
    private readonly object _gate = new();

    private ChessGameState _state = ChessGameState.Idle;
    private CancellationTokenSource? _cts;
    private volatile bool _cancelRequested;
    private Task? _runTask;

    public ChessGameController(OllamaClient client, ChessTranscriptStore store, Func<DateTime>? now = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _now = now ?? (() => DateTime.Now);
    }

    public ChessGameState State
    {
        get { lock (_gate) return _state; }
    }

    public bool IsRunning
    {
        get { lock (_gate) return _state != ChessGameState.Idle; }
    }

    public bool TryStart(ChessGameStartRequest request, IChessGameCallbacks callbacks, out string? error)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (callbacks is null) throw new ArgumentNullException(nameof(callbacks));

        if (string.IsNullOrWhiteSpace(request.WhiteModel) || string.IsNullOrWhiteSpace(request.BlackModel))
        {
            error = "Both chess models must be selected.";
            return false;
        }

        lock (_gate)
        {
            if (_state != ChessGameState.Idle)
            {
                error = "A chess game is already running.";
                return false;
            }
            _cancelRequested = false;
            _cts = new CancellationTokenSource();
            _state = ChessGameState.Running;
        }

        callbacks.OnStateChanged(ChessGameState.Running, "Starting chess game...");
        _runTask = Task.Run(() => RunAsync(request, callbacks, _cts!.Token));
        error = null;
        return true;
    }

    public void RequestCancel(IChessGameCallbacks callbacks)
    {
        lock (_gate)
        {
            if (_state != ChessGameState.Running) return;
            _state = ChessGameState.Cancelling;
            _cancelRequested = true;
        }
        callbacks.OnStateChanged(ChessGameState.Cancelling, "Cancelling after the current AI response arrives. No further moves will be requested.");
    }

    public Task WaitForCompletionAsync() => _runTask ?? Task.CompletedTask;

    private async Task RunAsync(ChessGameStartRequest request, IChessGameCallbacks callbacks, CancellationToken cancellationToken)
    {
        string? logPath = null;
        var systemPrompt = string.IsNullOrWhiteSpace(request.SystemPrompt) ? ChessPromptBuilder.DefaultSystemPrompt : request.SystemPrompt.Trim();

        var totalsAEst = 0;
        var totalsBEst = 0;
        var totalsAActual = 0;
        var totalsBActual = 0;
        var hasAActual = false;
        var hasBActual = false;
        var reqA = 0;
        var reqB = 0;

        var invalidA = 0;
        var invalidB = 0;
        ModelSlot activeSlot = ModelSlot.A; // White

        try
        {
            _chess.Reset();
            logPath = _store.CreateGameFile(_now(), request.WhiteModel, request.BlackModel, systemPrompt);
            callbacks.OnGameReset(_chess.AsciiBoard, _chess.GetBoardSquares(), _chess.Fen);
            WriteLog(callbacks, logPath, "Game started. White (Model A) moves first.");

            while (true)
            {
                if (_cancelRequested)
                {
                    StopAfterCancel(callbacks, "Chess game cancelled before requesting a move.", null, logPath);
                    return;
                }

                var activeModel = activeSlot == ModelSlot.A ? request.WhiteModel : request.BlackModel;
                callbacks.OnStateChanged(CurrentState(), $"Waiting for {activeSlot.Label()} ({activeModel}) — {(_chess.SideToMove == ChessSide.White ? "White" : "Black")} to move...");

                bool isRetry = activeSlot == ModelSlot.A ? invalidA > 0 : invalidB > 0;
                string? lastInvalidRaw = isRetry ? GetLastInvalidRaw(activeSlot) : null;
                string? lastInvalidReason = isRetry ? GetLastInvalidReason(activeSlot) : null;

                var messages = ChessPromptBuilder.BuildMessages(
                    systemPrompt,
                    _chess.Fen,
                    _chess.AsciiBoard,
                    _chess.LegalUciMoves(),
                    _chess.Moves,
                    activeSlot,
                    lastInvalidRaw,
                    lastInvalidReason);

                var chars = PromptBuilder.EstimateCharCount(messages);
                var estTokens = PromptBuilder.EstimateTokensFromChars(chars);

                ChatResult result;
                try
                {
                    result = await _client.ChatAsync(activeModel, messages, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException or InvalidOperationException or IOException)
                {
                    var msg = ex is TaskCanceledException && !cancellationToken.IsCancellationRequested
                        ? $"Chess request timed out for {activeSlot.Label()} ({activeModel}). The configured timeout may be too short. Error: {ex.Message}"
                        : $"Chess request failed for {activeSlot.Label()} ({activeModel}): {ex.Message}";
                    callbacks.OnError(msg);
                    WriteLog(callbacks, logPath, "ERROR: " + msg);
                    TransitionToIdle(callbacks, msg);
                    return;
                }
                catch (Exception ex)
                {
                    var msg = $"Chess request failed for {activeSlot.Label()} ({activeModel}): {ex.Message}";
                    callbacks.OnError(msg);
                    WriteLog(callbacks, logPath, "ERROR: " + msg);
                    TransitionToIdle(callbacks, msg);
                    return;
                }

                if (activeSlot == ModelSlot.A)
                {
                    reqA++;
                    totalsAEst += estTokens;
                    if (result.PromptEvalCount.HasValue) { totalsAActual += result.PromptEvalCount.Value; hasAActual = true; }
                }
                else
                {
                    reqB++;
                    totalsBEst += estTokens;
                    if (result.PromptEvalCount.HasValue) { totalsBActual += result.PromptEvalCount.Value; hasBActual = true; }
                }
                callbacks.OnContextUsageUpdated(
                    new ContextUsage(activeSlot, activeModel, activeSlot == ModelSlot.A ? reqA : reqB, chars, estTokens, result.PromptEvalCount, result.EvalCount),
                    new ContextUsageTotals(totalsAEst, totalsBEst, hasAActual ? totalsAActual : null, hasBActual ? totalsBActual : null, reqA, reqB));

                if (_cancelRequested)
                {
                    // Cancel: process this response, but do not send anything else to the other AI.
                    if (_chess.TryValidateUci(result.Content, out var cancelledMove, out var cancelledReason))
                    {
                        if (_chess.TryApplyValidated(cancelledMove, activeSlot, activeModel, out var cancelledRecord))
                        {
                            callbacks.OnMoveApplied(cancelledRecord, _chess.AsciiBoard, _chess.GetBoardSquares(), _chess.Fen, _chess.Moves);
                            WriteLog(callbacks, logPath, FormatMove(cancelledRecord));
                        }
                    }
                    else
                    {
                        var attempt = new ChessInvalidAttempt(activeSlot, activeModel, result.Content, cancelledReason);
                        callbacks.OnInvalidAttempt(attempt, activeSlot == ModelSlot.A ? invalidA + 1 : invalidB + 1);
                        WriteLog(callbacks, logPath, FormatInvalid(attempt));
                    }
                    StopAfterCancel(callbacks, "Chess game cancelled after the current response; no further moves requested.", null, logPath);
                    return;
                }

                if (!_chess.TryValidateUci(result.Content, out var move, out var reason))
                {
                    var attempt = new ChessInvalidAttempt(activeSlot, activeModel, result.Content, reason);
                    if (activeSlot == ModelSlot.A) invalidA++; else invalidB++;
                    var count = activeSlot == ModelSlot.A ? invalidA : invalidB;
                    _lastInvalidBySlot[activeSlot] = (attempt.RawResponse, attempt.Reason);
                    callbacks.OnInvalidAttempt(attempt, count);
                    WriteLog(callbacks, logPath, FormatInvalid(attempt));

                    if (count >= 5)
                    {
                        var loser = activeSlot.Label() + " (" + activeModel + ")";
                        var resultText = $"Game over: {loser} made 5 invalid moves in a row and loses by forfeit.";
                        callbacks.OnResult(resultText, loser);
                        WriteLog(callbacks, logPath, "RESULT: " + resultText);
                        TransitionToIdle(callbacks, resultText);
                        return;
                    }

                    // Stay with same side/model and ask for a retry.
                    continue;
                }

                if (!_chess.TryApplyValidated(move, activeSlot, activeModel, out var record))
                {
                    var msg = $"Could not apply the legal move reported by {activeSlot.Label()} ({activeModel}).";
                    callbacks.OnError(msg);
                    WriteLog(callbacks, logPath, "ERROR: " + msg);
                    TransitionToIdle(callbacks, msg);
                    return;
                }

                if (activeSlot == ModelSlot.A) invalidA = 0; else invalidB = 0;
                _lastInvalidBySlot[activeSlot] = null;

                callbacks.OnMoveApplied(record, _chess.AsciiBoard, _chess.GetBoardSquares(), _chess.Fen, _chess.Moves);
                WriteLog(callbacks, logPath, FormatMove(record));

                var ruleResult = _chess.GetRuleBasedResult();
                if (ruleResult != null)
                {
                    callbacks.OnResult(ruleResult.Text, ruleResult.Winner?.Display());
                    WriteLog(callbacks, logPath, "RESULT: " + ruleResult.Text);
                    TransitionToIdle(callbacks, ruleResult.Text);
                    return;
                }

                activeSlot = activeSlot.Other();
            }
        }
        catch (Exception ex)
        {
            var msg = $"Failed to start chess game: {ex.Message}";
            callbacks.OnError(msg);
            WriteLog(callbacks, logPath, "ERROR: " + msg);
            TransitionToIdle(callbacks, msg);
        }
    }

    private readonly Dictionary<ModelSlot, (string Raw, string Reason)?> _lastInvalidBySlot = new();

    private string? GetLastInvalidRaw(ModelSlot slot) => _lastInvalidBySlot.TryGetValue(slot, out var v) && v.HasValue ? v.Value.Raw : null;
    private string? GetLastInvalidReason(ModelSlot slot) => _lastInvalidBySlot.TryGetValue(slot, out var v) && v.HasValue ? v.Value.Reason : null;

    private ChessGameState CurrentState()
    {
        lock (_gate) return _state;
    }

    private void WriteLog(IChessGameCallbacks callbacks, string? logPath, string entry)
    {
        if (logPath == null) return;
        try { _store.AppendLine(logPath, entry); }
        catch (Exception ex) { callbacks.OnError("Chess log write failed: " + ex.Message); }
        callbacks.OnGameLogEntry(entry);
    }

    private void StopAfterCancel(IChessGameCallbacks callbacks, string message, string? loser, string? logPath)
    {
        WriteLog(callbacks, logPath, "CANCEL: " + message);
        TransitionToIdle(callbacks, message);
    }

    private void TransitionToIdle(IChessGameCallbacks callbacks, string status)
    {
        lock (_gate)
        {
            _state = ChessGameState.Idle;
            _cancelRequested = false;
            _cts?.Dispose();
            _cts = null;
        }
        callbacks.OnStateChanged(ChessGameState.Idle, status);
    }

    private static string FormatMove(ChessMoveRecord m)
    {
        var prefix = m.Number + (m.Side == ChessSide.White ? "." : "...");
        var san = string.IsNullOrWhiteSpace(m.San) ? string.Empty : $" ({m.San})";
        return $"{prefix} {m.Slot.Label()} ({m.ModelName}): {m.Uci}{san}";
    }

    private static string FormatInvalid(ChessInvalidAttempt a) =>
        $"INVALID {a.Slot.Label()} ({a.ModelName}): '{a.RawResponse}' — {a.Reason}";
}
