# AI Conversation Race (WPF / .NET)

A simple Windows WPF desktop app that makes two user-selected Ollama models discuss a user-provided topic in alternating turns.

## What it does

- Loads available models from an Ollama server (`GET /api/tags`).
- Lets you pick **Model A (speaks first)** and **Model B (speaks second)**. Both can be the same model; turns are labeled with both slot and model name.
- Accepts a required topic/statement and an optional shared system prompt (sent unchanged to both models).
- Runs a sequential conversation loop: A -> B -> A -> B ...
- Keeps the full conversation history in the app and sends the full transcript on every request (no trimming/summarization by the app).
- Presents the conversation to each model as a normal user/assistant chat (so it feels like interacting with a human user, not "another AI").
- Shows an approximate context-usage estimate per request and cumulative totals per model (and uses Ollama token counts when the server reports them).
- Saves the transcript to a UTF-8 text file after every completed response.
- **Stop** is graceful: the in-flight response is not cancelled; it is displayed/saved, then the loop stops.
- Chess mode: a separate **Chess** tab where the two selected models play against each other. Model A plays White and moves first; Model B plays Black. The board and move list update on each legal UCI move. Invalid moves trigger a retry prompt to the same model; five invalid moves in a row for a turn forfeits the game. **Cancel** waits for the current response, records it if legal (or logs the invalid attempt), then stops without requesting another move.

## Requirements

- Windows (WPF app)
- .NET 10 SDK (LTS) or compatible SDK capable of building `net10.0-windows`
- An Ollama server reachable from the Windows machine

## Build

```powershell
dotnet build AiRace.slnx -c Release
```

Or build the app project directly:

```powershell
dotnet build src/AiRace/AiRace.csproj -c Release
```

## Run

```powershell
dotnet run --project src/AiRace/AiRace.csproj
```

The app reads `appsettings.json` (copied next to the executable on build). You can also place an `appsettings.json` in the working directory.

## Configuration (`appsettings.json`)

```json
{
  "OllamaBaseUrl": "http://localhost:11434",
  "RequestTimeoutSeconds": 1800
}
```

- `OllamaBaseUrl`: Base URL of the Ollama server **as reachable from Windows**. Default is `http://localhost:11434`.
  - If Ollama runs on the same Windows machine: `http://localhost:11434`.
  - If Ollama runs in Docker on the same machine and port 11434 is published: `http://localhost:11434`.
  - If Ollama runs on another machine/server: `http://<host-or-ip>:11434` (or the configured port).
  - Do **not** use Docker-internal hostnames like `http://host.docker.internal` unless that name resolves from Windows in your setup; use the address that works from the Windows host.
- `RequestTimeoutSeconds`: HTTP timeout for a single model response. Default is 1800 seconds (30 minutes). Large models can take a long time; too small a value will stop the conversation with a timeout error.

## Docker-hosted Ollama connectivity (Windows)

If Ollama is running in Docker Desktop, make sure the port is published to Windows, e.g.:

```powershell
docker run -d --name ollama -p 11434:11434 ollama/ollama
```

Then verify from Windows:

```powershell
curl http://localhost:11434/api/tags
```

If the app shows a connection error:
- Confirm Ollama is running (`docker ps`).
- Confirm port `11434` is mapped/published.
- Confirm `OllamaBaseUrl` in `appsettings.json` points to the correct host/port.
- If using a remote server, ensure firewall/network allows access.

## Chat files

- Discussion chats are saved under `chats/` in the application's base directory (next to the executable).
- Chess game logs are saved under `chats/chess/` using the same collision-safe timestamped naming.
- File name format: `YYYY-MM-DD_hh_mm.txt` (local 24-hour time).
- If a file already exists for the same minute, a suffix is added: `YYYY-MM-DD_hh_mm_2.txt`, `YYYY-MM-DD_hh_mm_3.txt`, etc. The existing file is never overwritten.
- Each file contains a header (local start time, model A/B mapping, shared system prompt, original topic) and then one entry per completed response.
- Writes are flushed before the next request. If saving fails, the conversation stops, the latest response is shown in the UI, and the error is reported (the unsaved response is not sent to the other model).
- Chess log entries include legal moves, invalid attempts, cancel, and the final result.

## Context/history limitation (important)

The app always sends the full conversation history it owns. However, Ollama/model context windows are finite, and server/model settings may truncate or reject large inputs. This can cause errors or degraded responses for long discussions.

- The app does **not** trim or summarize history.
- If Ollama returns a context-related error, the app surfaces it.
- You can adjust Ollama/model context settings (for example model/context configuration or Ollama options) as appropriate for your setup. See Ollama docs: https://docs.ollama.com/context-length

The app cannot reliably prove that the remote model actually processed every token of the full history unless the server exposes that information.

### Context usage display

The status area shows a per-request context estimate (chars and rough token estimate) and cumulative totals per model. When Ollama includes `prompt_eval_count` / `eval_count` in the response, those actual values are shown too. The token estimate is approximate (a simple chars-to-tokens heuristic), not an exact tokenizer count.

## Stop / close behavior

- **Stop**: requests a graceful stop. The current in-flight model request is not cancelled. When the response completes, it is displayed and saved, then no next request is started.
- If Stop is pressed while a completed response is being saved, the save finishes and no next request starts.
- Repeated Stop presses are ignored/disabled.
- **Window close while running/stopping**: the app keeps the window open, requests graceful stop, and closes automatically after the current response is saved (or after an error is reported).
- A real request/save failure is reported as an error (not as a successful stop).

## Automated tests

Tests use a fake HTTP handler and temporary directories (no real Ollama/model required):

```powershell
dotnet test tests/AiRace.Tests/AiRace.Tests.csproj -c Release
```

The tests cover model discovery parsing/errors, prompt/context construction (human-chat perspective, no model-identity leakage), alternating turns with full-history requests, file naming/collision handling, stop behavior, failure handling, chess UCI validation/checkmate detection, chess prompt construction, chess game alternation/retry/forfeit/cancel, and chess logging. Chess rules validation uses the `Gera.Chess` NuGet package.

## Manual smoke check (real Ollama)

1. Start Ollama and ensure at least two models are installed (or one model is enough; you can select the same model for both slots).
2. Set `OllamaBaseUrl` in `appsettings.json`.
3. Run the app, click **Refresh models**, select models, enter a topic, click **Start**.
4. Confirm turns alternate (A then B), UI stays responsive, and the chat file appears in `chats/`.
5. Confirm the context-usage line updates after each response.
6. Click **Stop** during generation and confirm the current response is saved and no next request starts.
7. Open the **Chess** tab, start a game, confirm board/moves update, and test Cancel and invalid-move retry behavior.

If the Ollama server is unavailable, this real integration check cannot be performed; automated tests still validate the request/loop/persistence logic.
