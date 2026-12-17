using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using AiRace.Core;

namespace AiRace.Tests;

public class ChessGameControllerTests
{
    private sealed record Captured(string Model, JsonDocument Body);

    private sealed class Callbacks : IChessGameCallbacks
    {
        public readonly ConcurrentQueue<ChessGameState> States = new();
        public readonly ConcurrentQueue<ChessMoveRecord> Moves = new();
        public readonly ConcurrentQueue<ChessInvalidAttempt> Invalids = new();
        public readonly ConcurrentQueue<string> Results = new();
        public readonly ConcurrentQueue<string> Errors = new();
        public readonly ConcurrentQueue<string> Logs = new();
        public readonly TaskCompletionSource<bool> Idle = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnStateChanged(ChessGameState state, string statusMessage)
        {
            States.Enqueue(state);
            if (state == ChessGameState.Idle) Idle.TrySetResult(true);
        }
        public void OnGameReset(string board, IReadOnlyList<SquareView> squares, string fen) { }
        public void OnMoveApplied(ChessMoveRecord move, string board, IReadOnlyList<SquareView> squares, string fen, IReadOnlyList<ChessMoveRecord> allMoves) => Moves.Enqueue(move);
        public void OnInvalidAttempt(ChessInvalidAttempt attempt, int consecutiveCount) => Invalids.Enqueue(attempt);
        public void OnGameLogEntry(string entry) => Logs.Enqueue(entry);
        public void OnResult(string message, string? loser) => Results.Enqueue(message);
        public void OnContextUsageUpdated(ContextUsage usage, ContextUsageTotals totals) { }
        public void OnError(string message) => Errors.Enqueue(message);
    }

    private static (OllamaClient client, List<Captured> captured) CreateClient(
        Func<int, Captured, Task<HttpResponseMessage>> responder)
    {
        var captured = new List<Captured>();
        var count = 0;
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            var body = await req.Content!.ReadAsStringAsync(ct);
            var json = JsonDocument.Parse(body);
            var cap = new Captured(json.RootElement.GetProperty("model").GetString()!, json);
            lock (captured) captured.Add(cap);
            return await responder(Interlocked.Increment(ref count) - 1, cap);
        });
        return (new OllamaClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") }), captured);
    }

    private static HttpResponseMessage Chat(string content)
    {
        var json = JsonSerializer.Serialize(new
        {
            model = "x",
            message = new { role = "assistant", content },
            done = true,
            prompt_eval_count = 100,
            eval_count = 5
        });
        return FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, json);
    }

    [Fact]
    public async Task ChessGame_WhiteStartsAndAlternates()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChessTranscriptStore(dir);
            var (client, captured) = CreateClient((idx, _) => Task.FromResult(Chat(idx switch { 0 => "e2e4", 1 => "e7e5", 2 => "g1f3", _ => "b8c6" })));
            var controller = new ChessGameController(client, store, () => new DateTime(2026, 12, 17, 10, 0, 0));
            var cb = new Callbacks();

            controller.TryStart(new ChessGameStartRequest("white-model", "black-model", ""), cb, out var error);
            Assert.Null(error);

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (captured.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(20);
            // Let the second response be fully processed and saved before cancelling.
            var movesDeadline = DateTime.UtcNow.AddSeconds(2);
            while (cb.Moves.Count < 2 && DateTime.UtcNow < movesDeadline) await Task.Delay(20);
            controller.RequestCancel(cb);
            await controller.WaitForCompletionAsync();
            // There may be a third in-flight request depending on timing; wait briefly for capture/log stability.
            var settleDeadline = DateTime.UtcNow.AddSeconds(1);
            while (captured.Count < 3 && DateTime.UtcNow < settleDeadline) await Task.Delay(20);
            await Task.WhenAny(cb.Idle.Task, Task.Delay(2000));

            Assert.Equal(ChessGameState.Idle, controller.State);
            Assert.True(cb.Moves.Count >= 2);

            Assert.Equal("white-model", captured[0].Model);
            Assert.Equal("black-model", captured[1].Model);
            // A third request may race with cancellation; if present it must be White.
            if (captured.Count > 2)
                Assert.Equal("white-model", captured[2].Model);

            Assert.Equal("e2e4", cb.Moves.ToArray()[0].Uci);
            Assert.Equal(ChessSide.White, cb.Moves.ToArray()[0].Side);
            Assert.Equal("e7e5", cb.Moves.ToArray()[1].Uci);
            Assert.Equal(ChessSide.Black, cb.Moves.ToArray()[1].Side);

            // Wait until both applied moves are flushed to log (cancel may have stopped a third request).
            var logDeadline = DateTime.UtcNow.AddSeconds(2);
            string log;
            while (true)
            {
                log = File.ReadAllText(Directory.GetFiles(dir, "*.txt").Single());
                if (log.Contains("e2e4") && log.Contains("e7e5")) break;
                if (DateTime.UtcNow > logDeadline) break;
                await Task.Delay(20);
            }
            Assert.Contains("White (Model A, moves first): white-model", log);
            Assert.True(log.Contains("e2e4"), log);
            Assert.True(log.Contains("e7e5"), log);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task ChessGame_InvalidMoveRetriesSameModel_AndFiveInvalidForfeits()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChessTranscriptStore(dir);
            var (client, captured) = CreateClient((idx, _) => Task.FromResult(Chat("bad")));
            var controller = new ChessGameController(client, store, () => new DateTime(2026, 12, 17, 10, 0, 0));
            var cb = new Callbacks();

            controller.TryStart(new ChessGameStartRequest("white-model", "black-model", ""), cb, out _);
            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.Idle.Task, Task.Delay(2000));

            Assert.Equal(ChessGameState.Idle, controller.State);
            Assert.Equal(5, captured.Count);
            Assert.All(captured, c => Assert.Equal("white-model", c.Model)); // same model retried
            Assert.Equal(5, cb.Invalids.Count);
            var result = cb.Results.ToArray().Last();
            Assert.Contains("5 invalid moves", result);
            Assert.Contains("Model A", result);
            Assert.Contains("loses", result);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task ChessGame_CancelWaitsForCurrentResponseThenStops()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChessTranscriptStore(dir);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var (client, captured) = CreateClient(async (idx, _) =>
            {
                if (idx == 0)
                {
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    return Chat("e2e4");
                }
                return Chat("e7e5");
            });

            var controller = new ChessGameController(client, store, () => new DateTime(2026, 12, 17, 10, 0, 0));
            var cb = new Callbacks();
            controller.TryStart(new ChessGameStartRequest("white-model", "black-model", ""), cb, out _);

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (captured.Count < 1 && DateTime.UtcNow < deadline) await Task.Delay(20);
            controller.RequestCancel(cb);
            release.SetResult(true);

            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.Idle.Task, Task.Delay(2000));

            Assert.Single(captured); // no request sent to black
            Assert.Single(cb.Moves.ToArray()); // current response recorded
            Assert.Equal("e2e4", cb.Moves.ToArray()[0].Uci);
            Assert.Equal(ChessGameState.Idle, controller.State);
            Assert.Contains(cb.Logs.ToArray(), l => l.StartsWith("CANCEL"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task ChessGame_RetryMessageIncludesInvalidResponseReason()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChessTranscriptStore(dir);
            var (client, captured) = CreateClient((idx, _) => Task.FromResult(Chat(idx == 0 ? "nonsense" : "e2e4")));
            var controller = new ChessGameController(client, store, () => new DateTime(2026, 12, 17, 10, 0, 0));
            var cb = new Callbacks();

            controller.TryStart(new ChessGameStartRequest("white-model", "black-model", ""), cb, out _);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (captured.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(20);
            controller.RequestCancel(cb);
            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.Idle.Task, Task.Delay(2000));

            Assert.True(captured.Count >= 2);
            var retryBody = captured[1].Body.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!;
            Assert.Contains("nonsense", retryBody);
            Assert.Contains("not a legal UCI move", retryBody);
            Assert.Single(cb.Moves.ToArray());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
