using System.Net;
using AiRace.Core;

namespace AiRace.Tests;

public class OllamaClientTests
{
    [Fact]
    public async Task GetModelNamesAsync_ReturnsNames()
    {
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            Assert.Equal("/api/tags", req.RequestUri!.AbsolutePath);
            var json = """{"models":[{"name":"llama3:latest"},{"name":"qwen2:7b"},{"name":"llama3:latest"}]}""";
            return Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, json));
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        var client = new OllamaClient(http);

        var names = await client.GetModelNamesAsync();

        Assert.Equal(new[] { "llama3:latest", "qwen2:7b" }, names);
    }

    [Fact]
    public async Task GetModelNamesAsync_EmptyList_ReturnsEmpty()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, """{"models":[]}""")));

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        var client = new OllamaClient(http);

        var names = await client.GetModelNamesAsync();

        Assert.Empty(names);
    }

    [Fact]
    public async Task GetModelNamesAsync_HttpError_Throws()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.InternalServerError, "boom")));

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        var client = new OllamaClient(http);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetModelNamesAsync());
        Assert.Contains("HTTP 500", ex.Message);
    }

    [Fact]
    public async Task GetModelNamesAsync_MalformedJson_Throws()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, "{not json")));

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        var client = new OllamaClient(http);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetModelNamesAsync());
        Assert.Contains("parse", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChatAsync_ReturnsContentAndTokenCounts_WhenDoneTrue()
    {
        var handler = new FakeHttpMessageHandler(async (req, _) =>
        {
            Assert.Equal("/api/chat", req.RequestUri!.AbsolutePath);
            var body = await req.Content!.ReadAsStringAsync();
            Assert.Contains("\"stream\":false", body);
            Assert.Contains("\"model\":\"m1\"", body);
            var json = """{"model":"m1","message":{"role":"assistant","content":"Hello there"},"done":true,"prompt_eval_count":123,"eval_count":45}""";
            return FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, json);
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        var client = new OllamaClient(http);

        var result = await client.ChatAsync("m1", new[] { new ChatMessage { Role = "user", Content = "hi" } });

        Assert.Equal("Hello there", result.Content);
        Assert.Equal(123, result.PromptEvalCount);
        Assert.Equal(45, result.EvalCount);
    }

    [Fact]
    public async Task ChatAsync_EmptyContent_Throws()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK,
                """{"model":"m1","message":{"role":"assistant","content":""},"done":true}""")));

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        var client = new OllamaClient(http);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ChatAsync("m1", new[] { new ChatMessage { Role = "user", Content = "hi" } }));
        Assert.Contains("empty response", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChatAsync_DoneFalse_Throws()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK,
                """{"model":"m1","message":{"role":"assistant","content":"partial"},"done":false}""")));

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        var client = new OllamaClient(http);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ChatAsync("m1", new[] { new ChatMessage { Role = "user", Content = "hi" } }));
        Assert.Contains("incomplete", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChatAsync_HttpError_Throws()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.BadRequest, """{"error":"model not found"}""")));

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        var client = new OllamaClient(http);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ChatAsync("missing", new[] { new ChatMessage { Role = "user", Content = "hi" } }));
        Assert.Contains("HTTP 400", ex.Message);
        Assert.Contains("model not found", ex.Message);
    }

    [Fact]
    public async Task ChatAsync_MalformedJson_Throws()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeHttpMessageHandler.JsonResponse(HttpStatusCode.OK, "nope")));

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434") };
        var client = new OllamaClient(http);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ChatAsync("m1", new[] { new ChatMessage { Role = "user", Content = "hi" } }));
    }
}
