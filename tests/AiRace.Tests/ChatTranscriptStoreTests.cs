using AiRace.Core;

namespace AiRace.Tests;

public class ChatTranscriptStoreTests
{
    [Fact]
    public void CreateTranscriptFile_WritesHeaderAndReservesUniqueNames()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChatTranscriptStore(dir);
            var now = new DateTime(2026, 12, 15, 19, 24, 5);

            var path1 = store.CreateTranscriptFile(now, "My topic", "My system", "model-a", "model-b");
            var path2 = store.CreateTranscriptFile(now, "My topic 2", "My system 2", "model-a", "model-b");

            Assert.True(File.Exists(path1));
            Assert.True(File.Exists(path2));
            Assert.NotEqual(path1, path2);
            Assert.Equal(Path.Combine(dir, "2026-12-15_19_24.txt"), path1);
            Assert.Equal(Path.Combine(dir, "2026-12-15_19_24_2.txt"), path2);

            var content1 = File.ReadAllText(path1);
            Assert.Contains("=== AI Conversation Race ===", content1);
            Assert.Contains("Started (local): 2026-12-15 19:24:05", content1);
            Assert.Contains("Model A (speaks first): model-a", content1);
            Assert.Contains("Model B (speaks second): model-b", content1);
            Assert.Contains("My system", content1);
            Assert.Contains("My topic", content1);
            Assert.Contains("=== Transcript ===", content1);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AppendTurn_PreservesMultilineContent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AiRaceTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChatTranscriptStore(dir);
            var now = new DateTime(2026, 1, 2, 3, 4, 5);
            var path = store.CreateTranscriptFile(now, "Topic", "", "a", "b");

            var turn = new ConversationTurn(ModelSlot.A, "a", "line1\nline2\r\nline3");
            store.AppendTurn(path, turn);

            var content = File.ReadAllText(path);
            Assert.Contains("Model A (a):", content);
            Assert.Contains("line1\nline2\r\nline3", content);
            Assert.Contains("--------------------------------------------------", content);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
