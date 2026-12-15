using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using AiRace.Core;

namespace AiRace.Tests;

public class ConversationControllerTests
{
    private sealed record CapturedRequest(string Model, string Body, JsonDocument Json);

    private sealed class TestCallbacks : IConversationCallbacks
    {
        public readonly ConcurrentQueue<ConversationState> States = new();
        public readonly ConcurrentQueue<string> Statuses = new();
        public readonly ConcurrentQueue<ConversationTurn> Turns = new();
        public readonly ConcurrentQueue<string> Errors = new();
        public readonly ConcurrentQueue<ContextUsage> Usages = new();
        public ContextUsageTotals? LastTotals;
        public string? Header;
        public readonly TaskCompletionSource<bool> IdleTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnStateChanged(ConversationState state, string statusMessage)
        {
            States.Enqueue(state);
            Statuses.Enqueue(statusMessage);
            if (state == ConversationState.Idle)
                IdleTcs.TrySetResult(true);
        }

        public void OnTranscriptReset(string headerText) => Header = headerText;

        public void OnTurnCompleted(ConversationTurn turn, string formattedEntry) => Turns.Enqueue(turn);

        public void OnContextUsageUpdated(ContextUsage usage, ContextUsageTotals totals)
        {
            Usages.Enqueue(usage);
            LastTotals = totals;
        }

        public void OnError(string message) => Errors.Enqueue(message);
    }

    private static (OllamaClient client, List<CapturedRequest> captured) CreateClient(
        Func<int, CapturedRequest, Task<HttpResponseMessage>> responder)
    {
        var captured = new List<CapturedRequest>();
        var count = 0;
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            var body = await req.Content!.ReadAsStringAsync(ct);
            var json = JsonDocument.Parse(body);
            var cap = new CapturedRequest(json.RootElement.GetProperty("model").GetString()!, body, json);
            lock (captured) captured.Add(cap);
            var idx = Interlocked.Increment(ref count) - 1;
            return await responder(idx, cap);
        });
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        return (new OllamaClient(http), captured);
    }

    private static HttpResponseMessage OkChat(string model, string content, int? promptEvalCount = null, int? evalCount = null)
    {
        var json = JsonSerializer.Serialize(new
        {
            model,
            message = new { role = "assistant", content },
            done = true,
            prompt_eval_count = promptEvalCount,
            eval_count = evalCount
        });
        return FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, json);
    }

    [Fact]
    public async Task Conversation_AlternatesAndSendsFullHistory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChatTranscriptStore(dir);
            var (client, captured) = CreateClient((idx, req) =>
            {
                return Task.FromResult(OkChat(req.Model, $"reply-{idx + 1}", promptEvalCount: 100 + idx * 50, evalCount: 20 + idx));
            });

            // Stop after 3 turns by using a store wrapper? Easier: use callbacks + manual stop request from inside responder isn't possible.
            // Instead use controller and stop after seeing 3 turns via polling.
            var controller = new ConversationController(client, store, () => new DateTime(2026, 12, 15, 10, 0, 0));
            var cb = new TestCallbacks();
            var request = new ConversationStartRequest("My topic", "My system prompt", "model-a", "model-b");

            Assert.True(controller.TryStart(request, cb, out var err));
            Assert.Null(err);

            // Wait until 3 turns saved
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (cb.Turns.Count < 3 && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            // Request stop; but a 4th request may already be in flight. To make deterministic, use a blocking responder.
            controller.RequestStop(cb);
            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.IdleTcs.Task, Task.Delay(2000));

            Assert.Equal(ConversationState.Idle, controller.State);
            Assert.True(cb.Turns.Count >= 3);

            var turns = cb.Turns.ToArray();
            Assert.Equal(ModelSlot.A, turns[0].Slot);
            Assert.Equal("model-a", turns[0].ModelName);
            Assert.Equal("reply-1", turns[0].Content);
            Assert.Equal(ModelSlot.B, turns[1].Slot);
            Assert.Equal("model-b", turns[1].ModelName);
            Assert.Equal(ModelSlot.A, turns[2].Slot);

            // Verify requests
            Assert.True(captured.Count >= 3);
            // Request 1: model A, contains topic and system, no prior turns; presented as normal chat
            Assert.Equal("model-a", captured[0].Model);
            var req0Msgs = captured[0].Json.RootElement.GetProperty("messages");
            Assert.Equal("system", req0Msgs[0].GetProperty("role").GetString());
            Assert.Equal("My system prompt", req0Msgs[0].GetProperty("content").GetString());
            Assert.Equal("user", req0Msgs[1].GetProperty("role").GetString());
            Assert.Equal("My topic", req0Msgs[1].GetProperty("content").GetString());
            // No AI-identity leakage in the prompt
            var all0 = string.Join("\n", req0Msgs.EnumerateArray().Select(m => m.GetProperty("content").GetString()));
            Assert.DoesNotContain("Model A", all0);
            Assert.DoesNotContain("Model B", all0);
            Assert.DoesNotContain("other AI", all0, StringComparison.OrdinalIgnoreCase);

            // Request 2: model B, contains reply-1 as a user message (other participant)
            Assert.Equal("model-b", captured[1].Model);
            var req1Msgs = captured[1].Json.RootElement.GetProperty("messages").EnumerateArray().ToList();
            Assert.Equal("system", req1Msgs[0].GetProperty("role").GetString());
            Assert.Equal("user", req1Msgs[1].GetProperty("role").GetString()); // topic
            Assert.Equal("user", req1Msgs[2].GetProperty("role").GetString()); // A's reply seen as user by B
            Assert.Equal("reply-1", req1Msgs[2].GetProperty("content").GetString());
            var all1 = string.Join("\n", req1Msgs.Select(m => m.GetProperty("content").GetString()));
            Assert.DoesNotContain("Model A", all1);
            Assert.DoesNotContain("Model B", all1);

            // Request 3: model A, contains reply-1 (assistant, own) and reply-2 (user, other)
            Assert.Equal("model-a", captured[2].Model);
            var req2Msgs = captured[2].Json.RootElement.GetProperty("messages").EnumerateArray().ToList();
            Assert.Equal("user", req2Msgs[1].GetProperty("role").GetString()); // topic
            Assert.Equal("assistant", req2Msgs[2].GetProperty("role").GetString()); // A's own first reply
            Assert.Equal("reply-1", req2Msgs[2].GetProperty("content").GetString());
            Assert.Equal("user", req2Msgs[3].GetProperty("role").GetString()); // B's reply
            Assert.Equal("reply-2", req2Msgs[3].GetProperty("content").GetString());

            // File was created and contains header + turns
            var files = Directory.GetFiles(dir, "*.txt");
            Assert.Single(files);
            var saved = File.ReadAllText(files[0]);
            Assert.Contains("My topic", saved);
            Assert.Contains("My system prompt", saved);
            Assert.Contains("Model A (model-a):", saved);
            Assert.Contains("reply-1", saved);
            Assert.Contains("Model B (model-b):", saved);
            Assert.Contains("reply-2", saved);

            // Context usage reported
            Assert.True(cb.Usages.Count >= 3);
            var lastTotals = cb.LastTotals;
            Assert.NotNull(lastTotals);
            Assert.True(lastTotals!.ModelARequests >= 2);
            Assert.True(lastTotals.ModelBRequests >= 1);
            Assert.True(lastTotals.ModelAPromptTokensEstimated > 0);
            Assert.True(lastTotals.ModelBPromptTokensEstimated > 0);
            // Actual token totals should match the sum of prompt_eval_count for captured requests by slot.
            var expectedA = captured.Where((c, i) => i % 2 == 0).Select((c, i) => 100 + (i * 2) * 50).Sum();
            var expectedB = captured.Where((c, i) => i % 2 == 1).Select((c, i) => 100 + (i * 2 + 1) * 50).Sum();
            // But easier: compute from captured indices.
            int sumA = 0, sumB = 0;
            for (int i = 0; i < captured.Count; i++)
            {
                if (i % 2 == 0) sumA += 100 + i * 50;
                else sumB += 100 + i * 50;
            }
            Assert.Equal(sumA, lastTotals.ModelAPromptTokensActual);
            Assert.Equal(sumB, lastTotals.ModelBPromptTokensActual);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Conversation_SameModel_UsesSameMessagesExceptNextSpeaker()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChatTranscriptStore(dir);
            var (client, captured) = CreateClient((idx, req) => Task.FromResult(OkChat(req.Model, $"r{idx + 1}")));
            var controller = new ConversationController(client, store, () => new DateTime(2026, 12, 15, 10, 0, 0));
            var cb = new TestCallbacks();
            var request = new ConversationStartRequest("Topic", "Sys", "same-model", "same-model");

            controller.TryStart(request, cb, out _);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (cb.Turns.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(20);
            controller.RequestStop(cb);
            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.IdleTcs.Task, Task.Delay(2000));

            Assert.True(captured.Count >= 2);
            // Both requests use same model name
            Assert.Equal("same-model", captured[0].Model);
            Assert.Equal("same-model", captured[1].Model);
            // System prompts identical
            var sys0 = captured[0].Json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
            var sys1 = captured[1].Json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
            Assert.Equal(sys0, sys1);

            // Messages are presented as normal chat (no model labels). 
            // First request: system + topic
            var req0Msgs = captured[0].Json.RootElement.GetProperty("messages").EnumerateArray().ToList();
            Assert.Equal("user", req0Msgs[1].GetProperty("role").GetString());
            Assert.Equal("Topic", req0Msgs[1].GetProperty("content").GetString());
            // Second request: system + topic + A's first reply as "user" from B's perspective
            var req1Msgs = captured[1].Json.RootElement.GetProperty("messages").EnumerateArray().ToList();
            Assert.Equal("user", req1Msgs[1].GetProperty("role").GetString());
            Assert.Equal("user", req1Msgs[2].GetProperty("role").GetString()); // B sees A's message as user
            Assert.Equal("r1", req1Msgs[2].GetProperty("content").GetString());
            // No identity leakage
            var all = string.Join("\n", req0Msgs.Concat(req1Msgs).Select(m => m.GetProperty("content").GetString()));
            Assert.DoesNotContain("Model A", all);
            Assert.DoesNotContain("Model B", all);
            Assert.DoesNotContain("same-model", all);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Stop_DuringInFlightRequest_SavesResponseAndDoesNotSendNext()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChatTranscriptStore(dir);
            var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var (client, captured) = CreateClient(async (idx, req) =>
            {
                if (idx == 0)
                {
                    await releaseFirst.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    return OkChat(req.Model, "delayed-reply");
                }
                return OkChat(req.Model, "should-not-happen");
            });

            var controller = new ConversationController(client, store, () => new DateTime(2026, 12, 15, 10, 0, 0));
            var cb = new TestCallbacks();
            controller.TryStart(new ConversationStartRequest("Topic", "", "a", "b"), cb, out _);

            // Wait until request is in flight
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (captured.Count < 1 && DateTime.UtcNow < deadline) await Task.Delay(20);
            Assert.Single(captured);

            controller.RequestStop(cb);
            // Release the response after stop requested
            releaseFirst.SetResult(true);

            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.IdleTcs.Task, Task.Delay(2000));

            // Only one request was made total
            Assert.Single(captured);
            // The response was saved/displayed
            var turns = cb.Turns.ToArray();
            Assert.Single(turns);
            Assert.Equal("delayed-reply", turns[0].Content);

            var saved = File.ReadAllText(Directory.GetFiles(dir, "*.txt").Single());
            Assert.Contains("delayed-reply", saved);
            Assert.Contains("Stopped after saving", cb.Statuses.ToArray().Last(s => s.Contains("Stopped", StringComparison.OrdinalIgnoreCase)));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Stop_BeforeFirstRequest_StartsNoRequest()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            // Use a slow store creation? Easier to use a custom store that blocks on create.
            var blockingStore = new BlockingCreateStore(dir);
            var (client, captured) = CreateClient((idx, req) => Task.FromResult(OkChat(req.Model, "nope")));

            var controller = new ConversationController(client, blockingStore, () => new DateTime(2026, 12, 15, 10, 0, 0));
            var cb = new TestCallbacks();
            controller.TryStart(new ConversationStartRequest("Topic", "", "a", "b"), cb, out _);

            // Wait until create is blocked
            await blockingStore.CreateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            controller.RequestStop(cb);
            blockingStore.ReleaseCreate.SetResult(true);

            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.IdleTcs.Task, Task.Delay(2000));

            Assert.Empty(captured);
            Assert.Equal(ConversationState.Idle, controller.State);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class BlockingCreateStore : IChatTranscriptStore
    {
        private readonly ChatTranscriptStore _inner;
        public TaskCompletionSource<bool> CreateStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseCreate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public BlockingCreateStore(string dir) { _inner = new ChatTranscriptStore(dir); }
        public string ChatsDirectory => _inner.ChatsDirectory;
        public string CreateTranscriptFile(DateTime localNow, string topic, string systemPrompt, string modelAName, string modelBName)
        {
            CreateStarted.TrySetResult(true);
            ReleaseCreate.Task.Wait(TimeSpan.FromSeconds(5));
            return _inner.CreateTranscriptFile(localNow, topic, systemPrompt, modelAName, modelBName);
        }
        public void AppendTurn(string filePath, ConversationTurn turn) => _inner.AppendTurn(filePath, turn);
    }

    [Fact]
    public async Task HttpError_StopsAndPreservesSavedMessages()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChatTranscriptStore(dir);
            var (client, captured) = CreateClient((idx, req) =>
            {
                if (idx == 0) return Task.FromResult(OkChat(req.Model, "ok-1"));
                return Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.InternalServerError, "fail"));
            });

            var controller = new ConversationController(client, store, () => new DateTime(2026, 12, 15, 10, 0, 0));
            var cb = new TestCallbacks();
            controller.TryStart(new ConversationStartRequest("Topic", "", "a", "b"), cb, out _);

            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.IdleTcs.Task, Task.Delay(2000));

            Assert.Equal(ConversationState.Idle, controller.State);
            Assert.Single(cb.Turns.ToArray()); // first turn saved
            Assert.NotEmpty(cb.Errors.ToArray());
            Assert.Contains(cb.Errors.ToArray(), e => e.Contains("HTTP 500"));

            // No third request after failure
            Assert.Equal(2, captured.Count);

            var saved = File.ReadAllText(Directory.GetFiles(dir, "*.txt").Single());
            Assert.Contains("ok-1", saved);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidResponse_StopsAndDoesNotSendToOtherModel()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChatTranscriptStore(dir);
            var (client, captured) = CreateClient((idx, req) =>
            {
                if (idx == 0) return Task.FromResult(OkChat(req.Model, "ok-1"));
                // invalid/empty response
                return Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK,
                    """{"model":"b","message":{"role":"assistant","content":""},"done":true}"""));
            });

            var controller = new ConversationController(client, store, () => new DateTime(2026, 12, 15, 10, 0, 0));
            var cb = new TestCallbacks();
            controller.TryStart(new ConversationStartRequest("Topic", "", "a", "b"), cb, out _);

            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.IdleTcs.Task, Task.Delay(2000));

            Assert.Equal(2, captured.Count); // first ok, second invalid, no third
            Assert.Single(cb.Turns.ToArray());
            Assert.Contains(cb.Errors.ToArray(), e => e.Contains("empty response", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SaveFailure_Stops_DoesNotSendToOtherModel_ShowsError()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FailingAppendStore(dir, failOnAppendNumber: 1);
            var (client, captured) = CreateClient((idx, req) => Task.FromResult(OkChat(req.Model, $"reply-{idx + 1}")));

            var controller = new ConversationController(client, store, () => new DateTime(2026, 12, 15, 10, 0, 0));
            var cb = new TestCallbacks();
            controller.TryStart(new ConversationStartRequest("Topic", "", "a", "b"), cb, out _);

            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.IdleTcs.Task, Task.Delay(2000));

            Assert.Single(captured); // no next request
            Assert.Single(cb.Turns.ToArray()); // shown in UI
            Assert.Equal("reply-1", cb.Turns.ToArray()[0].Content);
            Assert.Contains(cb.Errors.ToArray(), e => e.Contains("could not be saved", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(cb.Errors.ToArray(), e => e.Contains("NOT sent", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ConversationState.Idle, controller.State);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class FailingAppendStore : IChatTranscriptStore
    {
        private readonly ChatTranscriptStore _inner;
        private readonly int _failOnAppendNumber;
        private int _appendCount;
        public FailingAppendStore(string dir, int failOnAppendNumber) { _inner = new ChatTranscriptStore(dir); _failOnAppendNumber = failOnAppendNumber; }
        public string ChatsDirectory => _inner.ChatsDirectory;
        public string CreateTranscriptFile(DateTime localNow, string topic, string systemPrompt, string modelAName, string modelBName)
            => _inner.CreateTranscriptFile(localNow, topic, systemPrompt, modelAName, modelBName);
        public void AppendTurn(string filePath, ConversationTurn turn)
        {
            var n = Interlocked.Increment(ref _appendCount);
            if (n == _failOnAppendNumber) throw new IOException("disk full (simulated)");
            _inner.AppendTurn(filePath, turn);
        }
    }

    [Fact]
    public async Task FileCreationFailure_ReportsErrorAndDoesNotRequestModel()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CreateFailStore(dir);
            var (client, captured) = CreateClient((idx, req) => Task.FromResult(OkChat(req.Model, "nope")));
            var controller = new ConversationController(client, store, () => new DateTime(2026, 12, 15, 10, 0, 0));
            var cb = new TestCallbacks();

            controller.TryStart(new ConversationStartRequest("Topic", "", "a", "b"), cb, out _);
            await controller.WaitForCompletionAsync();
            await Task.WhenAny(cb.IdleTcs.Task, Task.Delay(2000));

            Assert.Empty(captured);
            Assert.Contains(cb.Errors.ToArray(), e => e.Contains("Failed to start conversation"));
            Assert.Equal(ConversationState.Idle, controller.State);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class CreateFailStore : IChatTranscriptStore
    {
        public CreateFailStore(string dir) { ChatsDirectory = dir; }
        public string ChatsDirectory { get; }
        public string CreateTranscriptFile(DateTime localNow, string topic, string systemPrompt, string modelAName, string modelBName)
            => throw new UnauthorizedAccessException("no permission (simulated)");
        public void AppendTurn(string filePath, ConversationTurn turn) => throw new NotImplementedException();
    }
}
