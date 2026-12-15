# Implementation Plan: AI Conversation Race

## Goal and scope

Build a simple Windows WPF application in C# where two user-selected Ollama models discuss a user-provided topic or statement in alternating turns. The application owns the conversation history, displays it, and saves it after every completed response. Both participating models are selected by the user from those available on the configured Ollama server.

Use a currently supported .NET LTS release, WPF, `HttpClient`, and `System.Text.Json`. Keep dependencies and architecture simple. There is no account system, database, scoring, or user input during a running discussion.

## Decisions and assumptions

- The first model selector is **Model A: speaks first**; the second is **Model B: speaks second**. Both may select the same Ollama model; label turns with both the slot and the model name.
- One user-provided system prompt is shared unchanged by both models. It may be empty; the topic must not be blank.
- Configure the Ollama base URL outside the UI, for example in a documented configuration file. Default to `http://localhost:11434`; this is the address as reached from Windows, not the Docker container's internal hostname. Document how to change it for a remote server or different port.
- Store conversations under `chats` in the application's base directory. Clearly report a permission error if this location is not writable.
- Use local time for the filename `YYYY-MM-DD_hh_mm.txt` (24-hour clock). If a file already exists for that minute, retain the first file and append `_2`, `_3`, etc. before `.txt`, for example `2026-12-15_19_24_2.txt`. Reserve the filename with exclusive create so concurrent starts cannot overwrite an existing chat.

## UI and state

Create one window containing:

1. Two model selectors populated from Ollama, explicitly marking which one speaks first.
2. A topic/statement field and a multiline system-prompt field.
3. A read-only, scrollable chat transcript showing the topic and each complete message with its slot and model name.
4. **Start** and **Stop** buttons and a short status/error display. A model-list refresh action is useful after a connection failure or model installation.

Load the model list asynchronously when the window opens and on refresh. Disable Start if the list is unavailable, either selection is missing, or the topic is blank. Explain connection errors and an empty model list instead of showing an apparently successful empty state. A refresh must not change active selections during a discussion.

Use explicit states:

| State | Topic, models, system prompt, Start | Stop | Behavior |
|---|---|---|---|
| Idle | Editable; Start enabled only when valid | Disabled | Models can be refreshed. |
| Running | Disabled | Enabled | Exactly one model request at a time. |
| Stopping | Disabled | Disabled | Show that the current answer and save are being completed. |

On normal stop or failure, return to Idle and preserve the visible transcript. A subsequent Start creates a new conversation and a new file, rather than appending to the previous discussion. Reset the visible transcript only after validation and successful creation of the new file.

## Ollama integration and shared context

1. Call `GET /api/tags` and populate both selectors from `models[].name`; send the selected name as returned. Handle HTTP errors, malformed responses, and an empty model list visibly.
2. Maintain a single application-owned ordered transcript: the original topic followed by complete model turns, each carrying its slot, actual selected model name, and text. Take a snapshot before each request.
3. Call `POST /api/chat` with the selected model, `stream: false`, and the same message construction for both models. If provided, send the shared prompt as the `system` message. Send one `user` message containing a neutral instruction to continue the discussion and a clearly delimited, chronological transcript with the original topic and every prior turn labeled by slot and model name. Do not tailor the prompt or reinterpret previous turns differently for either model. Only the `model` field changes between otherwise identical requests for the same transcript snapshot.
4. Read `message.content` only after a successful, complete response (`done: true`). Treat an empty or malformed response, HTTP error, or connection failure as an error; do not fabricate a turn or call the other model. Thinking traces are not conversation messages.
5. Append the completed turn to the shared transcript, display it, and save it successfully before dispatching the next request. Alternate A, B, A, B. Each new request contains all previously completed turns, including the immediately preceding one.

The application must never intentionally trim, summarize, or omit history. Full history in the HTTP request does not guarantee that Ollama can process it all: context windows are finite and server/model configuration may truncate inputs. Document this limitation and how to configure Ollama's context length; surface known context-length errors rather than silently dropping history. Do not claim that both models actually processed the complete history if the server does not expose a reliable way to verify this.

## Conversation lifecycle and persistence

On Start, snapshot the two model names, topic, and shared system prompt. Create `chats` if necessary, exclusively create a unique UTF-8 text file, and write a header containing the local start time, both slot/model mappings, the system prompt, and the original topic. Only then begin Model A's request. Keep the UI responsive using asynchronous I/O; no generation request should execute on the UI thread.

After each response, display and append a clearly separated entry such as:

```text
Model A (example-model:tag):
The complete response, including any line breaks.
```

Flush and close the write before starting the next request. Preserve the existing file and all previously saved messages on errors. If writing fails, stop the loop, retain the latest answer in the UI, clearly say that it could not be saved, and do not send it to the other model.

Stop is graceful: set a stop-requested flag without cancelling an in-flight HTTP request. Wait for the current complete response, display and save it, and then return to Idle without starting another request. If Stop is requested while a completed response is being saved, finish that save and do not start another request. Serialize state transitions and check the flag immediately before dispatching each request so a rapid Stop cannot start an extra turn. If there is no request in flight, stop after any pending save. An actual request or save failure ends the discussion with an error instead of being reported as a successful stop. Disable repeated Stop presses.

Do not impose a short generation timeout that breaks graceful stop for large models; use a documented, suitably long configurable timeout and surface a timeout as a failure. Define window-close behavior explicitly: while running or stopping, keep the window open and request graceful stop; allow closing after the current response and save complete, or after a reported error.

## Implementation sequence

1. Create the WPF project and configuration for the Ollama URL and request timeout. Add concise build/run and Docker connectivity instructions.
2. Implement typed Ollama request/response models and an async client for model discovery and non-streaming chat. Report errors with useful context.
3. Implement the transcript model and one deterministic context builder shared by both model slots.
4. Implement exclusive filename allocation and UTF-8 transcript writing. Start with a header and append one complete entry per response.
5. Implement the single sequential conversation loop, graceful stop, error handling, and state transitions.
6. Bind the WPF controls, transcript, validation, status, and button enabled states to that lifecycle. Keep all UI updates on the dispatcher.
7. Add focused automated tests and perform the manual checks below. Document configuration, file location, collision suffixes, context limits, and stop behavior.

## Verification and acceptance criteria

Use a fake HTTP handler/server and a temporary chat directory for deterministic tests; no installed model should be required for automated tests.

- Model discovery: both selectors receive the server's model names; empty lists, HTTP failures, and malformed JSON produce visible errors.
- Conversation: verify the exact initial system/topic content, A-first and B-second ordering, and three or more alternating turns. Capture requests and assert that each contains the complete prior transcript in the same representation, with identical shared system content and correct speaker labels, including when both slots use the same model.
- Persistence: verify a header exists before the first request, each successful turn is saved before the next request, multiline content is retained, and two starts within one minute create distinct files without overwriting.
- Stop: delay an in-flight response, press Stop, then complete the response; assert that it is displayed and saved and that no next request is made. Also cover Stop during saving and rapid repeated presses.
- Failures: test failed generation, invalid/empty response, timeout, and failed file creation or append. Verify no subsequent request is sent, existing content is retained, the UI returns to Idle, and the error is visible.
- UI: verify disabled inputs and Start during Running/Stopping, Stop availability, re-enabling after completion or error, and a fresh transcript/file on the next Start. Verify that closing during a request follows the documented graceful-stop behavior.
- Build the WPF application and manually run a short discussion against the user's Docker-hosted Ollama, checking model discovery, responsive UI, alternation, graceful stop, and the saved file. If the server is unavailable, report this integration check as not performed rather than claiming success.

## API references

- Ollama model discovery: https://docs.ollama.com/api/tags
- Ollama chat, including `stream: false`: https://docs.ollama.com/api/chat
- Ollama context length: https://docs.ollama.com/context-length
