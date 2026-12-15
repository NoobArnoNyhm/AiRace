namespace AiRace.Core;

public enum ConversationState
{
    Idle,
    Running,
    Stopping
}

public sealed record ConversationStartRequest(
    string Topic,
    string SystemPrompt,
    string ModelAName,
    string ModelBName);

public interface IConversationCallbacks
{
    void OnStateChanged(ConversationState state, string statusMessage);
    void OnTranscriptReset(string headerText);
    void OnTurnCompleted(ConversationTurn turn, string formattedEntry);
    void OnContextUsageUpdated(ContextUsage usage, ContextUsageTotals totals);
    void OnError(string message);
}

public sealed record ContextUsageTotals(
    int ModelAPromptTokensEstimated,
    int ModelBPromptTokensEstimated,
    int? ModelAPromptTokensActual,
    int? ModelBPromptTokensActual,
    int ModelARequests,
    int ModelBRequests);

public sealed class ConversationController
{
    private readonly OllamaClient _client;
    private readonly IChatTranscriptStore _store;
    private readonly Func<DateTime> _now;
    private readonly object _gate = new();

    private ConversationState _state = ConversationState.Idle;
    private CancellationTokenSource? _requestCts;
    private volatile bool _stopRequested;
    private Task? _runTask;

    public ConversationController(OllamaClient client, IChatTranscriptStore store, Func<DateTime>? now = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _now = now ?? (() => DateTime.Now);
    }

    public ConversationState State
    {
        get { lock (_gate) return _state; }
    }

    public bool IsRunning
    {
        get { lock (_gate) return _state != ConversationState.Idle; }
    }

    /// <summary>
    /// Starts a new conversation. Returns false if invalid or already running.
    /// The conversation runs asynchronously; observe callbacks for progress.
    /// </summary>
    public bool TryStart(ConversationStartRequest request, IConversationCallbacks callbacks, out string? error)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (callbacks is null) throw new ArgumentNullException(nameof(callbacks));

        var validationError = Validate(request);
        if (validationError != null)
        {
            error = validationError;
            return false;
        }

        lock (_gate)
        {
            if (_state != ConversationState.Idle)
            {
                error = "A conversation is already running.";
                return false;
            }

            _stopRequested = false;
            _requestCts = new CancellationTokenSource();
            _state = ConversationState.Running;
        }

        callbacks.OnStateChanged(ConversationState.Running, "Starting conversation...");

        _runTask = Task.Run(() => RunAsync(request, callbacks, _requestCts.Token));
        error = null;
        return true;
    }

    /// <summary>
    /// Requests a graceful stop. The in-flight request is not cancelled; the current
    /// response (if any) is saved and then the loop ends.
    /// </summary>
    public void RequestStop(IConversationCallbacks callbacks)
    {
        bool shouldStop;
        lock (_gate)
        {
            if (_state != ConversationState.Running)
            {
                return;
            }
            _state = ConversationState.Stopping;
            _stopRequested = true;
            shouldStop = true;
        }

        if (shouldStop)
        {
            callbacks.OnStateChanged(ConversationState.Stopping, "Stopping after the current response finishes and is saved...");
        }
    }

    /// <summary>
    /// Requests graceful stop for window close. Does not cancel in-flight HTTP.
    /// </summary>
    public void RequestStopForClose(IConversationCallbacks callbacks) => RequestStop(callbacks);

    /// <summary>
    /// Waits for the running conversation to finish. Used by tests / close handling.
    /// </summary>
    public Task WaitForCompletionAsync() => _runTask ?? Task.CompletedTask;

    private async Task RunAsync(ConversationStartRequest request, IConversationCallbacks callbacks, CancellationToken cancellationToken)
    {
        string? filePath = null;
        var transcript = new List<ConversationTurn>();
        var snapshotBase = new ConversationSnapshot(
            request.Topic.Trim(),
            request.SystemPrompt ?? string.Empty,
            request.ModelAName,
            request.ModelBName,
            transcript);

        var totalsAEst = 0;
        var totalsBEst = 0;
        var totalsAActual = 0;
        var totalsBActual = 0;
        var hasAActual = false;
        var hasBActual = false;
        var reqA = 0;
        var reqB = 0;

        try
        {
            var now = _now();
            filePath = _store.CreateTranscriptFile(now, snapshotBase.Topic, snapshotBase.SystemPrompt, snapshotBase.ModelAName, snapshotBase.ModelBName);
            var header = ChatTranscriptStore.BuildHeader(now, snapshotBase.Topic, snapshotBase.SystemPrompt, snapshotBase.ModelAName, snapshotBase.ModelBName);
            callbacks.OnTranscriptReset(header);

            var next = ModelSlot.A;
            while (true)
            {
                if (_stopRequested)
                {
                    TransitionToIdle(callbacks, "Stopped.");
                    return;
                }

                var nextModelName = next == ModelSlot.A ? snapshotBase.ModelAName : snapshotBase.ModelBName;
                callbacks.OnStateChanged(CurrentState(), $"Waiting for {next.Label()} ({nextModelName})...");

                var snapshot = snapshotBase with { Turns = transcript.ToList() };
                var messages = PromptBuilder.BuildMessages(snapshot, next);
                var promptChars = PromptBuilder.EstimateCharCount(messages);
                var promptTokensEst = PromptBuilder.EstimateTokensFromChars(promptChars);

                ChatResult result;
                try
                {
                    result = await _client.ChatAsync(nextModelName, messages, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !_stopRequested)
                {
                    // Only expected if we ever cancel for shutdown; treat as error unless stop was requested.
                    throw;
                }
                catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException or InvalidOperationException or IOException)
                {
                    var msg = ex is TaskCanceledException && !cancellationToken.IsCancellationRequested
                        ? $"Request to {next.Label()} ({nextModelName}) timed out. The configured timeout may be too short for this model. Error: {ex.Message}"
                        : $"Error while requesting {next.Label()} ({nextModelName}): {ex.Message}";
                    callbacks.OnError(msg);
                    TransitionToIdle(callbacks, msg);
                    return;
                }
                catch (Exception ex)
                {
                    var msg = $"Error while requesting {next.Label()} ({nextModelName}): {ex.Message}";
                    callbacks.OnError(msg);
                    TransitionToIdle(callbacks, msg);
                    return;
                }

                if (next == ModelSlot.A)
                {
                    reqA++;
                    totalsAEst += promptTokensEst;
                    if (result.PromptEvalCount.HasValue) { totalsAActual += result.PromptEvalCount.Value; hasAActual = true; }
                }
                else
                {
                    reqB++;
                    totalsBEst += promptTokensEst;
                    if (result.PromptEvalCount.HasValue) { totalsBActual += result.PromptEvalCount.Value; hasBActual = true; }
                }

                var usage = new ContextUsage(
                    next,
                    nextModelName,
                    next == ModelSlot.A ? reqA : reqB,
                    promptChars,
                    promptTokensEst,
                    result.PromptEvalCount,
                    result.EvalCount);
                var totals = new ContextUsageTotals(
                    totalsAEst,
                    totalsBEst,
                    hasAActual ? totalsAActual : null,
                    hasBActual ? totalsBActual : null,
                    reqA,
                    reqB);
                callbacks.OnContextUsageUpdated(usage, totals);

                // We have a completed response. If stop was requested while waiting, we still save/display it.
                var turn = new ConversationTurn(next, nextModelName, result.Content);
                var entry = ChatTranscriptStore.BuildTurnEntry(turn);

                try
                {
                    // filePath is guaranteed non-null here.
                    _store.AppendTurn(filePath!, turn);
                }
                catch (Exception ex)
                {
                    // Preserve existing file and already-saved messages. Show answer in UI but do not send to other model.
                    callbacks.OnTurnCompleted(turn, entry);
                    var msg = $"Response received from {next.Label()} ({nextModelName}) but could not be saved: {ex.Message}. The conversation was stopped and this response was NOT sent to the other model.";
                    callbacks.OnError(msg);
                    TransitionToIdle(callbacks, msg);
                    return;
                }

                transcript.Add(turn);
                callbacks.OnTurnCompleted(turn, entry);

                if (_stopRequested)
                {
                    TransitionToIdle(callbacks, $"Stopped after saving {next.Label()} ({nextModelName})'s response.");
                    return;
                }

                next = next.Other();
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation not used for graceful stop; treat as error.
            const string msg = "The conversation was cancelled.";
            callbacks.OnError(msg);
            TransitionToIdle(callbacks, msg);
        }
        catch (Exception ex)
        {
            var msg = $"Failed to start conversation: {ex.Message}";
            callbacks.OnError(msg);
            TransitionToIdle(callbacks, msg);
        }
    }

    private ConversationState CurrentState()
    {
        lock (_gate) return _state;
    }

    private void TransitionToIdle(IConversationCallbacks callbacks, string status)
    {
        lock (_gate)
        {
            _state = ConversationState.Idle;
            _stopRequested = false;
            _requestCts?.Dispose();
            _requestCts = null;
        }
        callbacks.OnStateChanged(ConversationState.Idle, status);
    }

    private static string? Validate(ConversationStartRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Topic)) return "Topic/statement is required.";
        if (string.IsNullOrWhiteSpace(request.ModelAName)) return "Model A must be selected.";
        if (string.IsNullOrWhiteSpace(request.ModelBName)) return "Model B must be selected.";
        return null;
    }
}
