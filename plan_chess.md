# Implementation Plan: AI-vs-AI Chess Mode

## Goal and scope

Add a chess mode where two user-selected Ollama models play chess against each other. Reuse the existing Ollama configuration, model discovery, async UI patterns, and graceful-stop behavior. Keep the feature self-contained and simple: no online play, no human moves, no engine analysis, no PGN database.

Use the existing .NET/WPF solution (`AiRace.slnx`, `src/AiRace`, `src/AiRace.Core`, `tests/AiRace.Tests`). Prefer a small, well-known chess rules library for legal-move validation and board state rather than implementing chess rules by hand.

## Decisions and assumptions

- **View/layout**: add a new "Chess" view in the existing main window (e.g., a `TabControl` with `Discussion` and `Chess` tabs) so model selection and Ollama status/config remain shared. The Discussion tab keeps its current behavior unchanged.
- **Model roles**: the existing Model A selector is **White (moves first)** in chess mode; Model B is **Black (moves second)**. Both may select the same Ollama model; label moves by slot and model name.
- **Prompting**: both models receive the same chess system prompt (app-provided default, shown read-only or editable in the Chess view; default is sufficient). The prompt instructs them to play legal chess and respond with **only one move in UCI format** (examples: `e2e4`, `g8f6`, `e7e8q`, `e1g1`). No commentary, no SAN, no punctuation.
- **State shown to models (shared context)**: each request includes the full game context owned by the app: system prompt, side to move, starting position/FEN or current FEN, the complete move list in order (UCI, with move numbers), and a plain-text board representation. The app may also include the list of legal moves in UCI for the current position to reduce invalid outputs; this is the same for any model in that position. The full context is shared/sent again on every request (no trimming), as in discussion mode. Do not include "you are playing against another AI" / "Model A vs Model B" framing; present the opponent's moves as normal user messages and the model's own moves as assistant messages (same perspective mapping as the discussion feature).
- **Validity**: a move is valid only if it parses as UCI for the current position and is legal according to chess rules. Illegal/ambiguous/malformed responses are invalid.
- **Invalid-move retry**: when a move is invalid, the app does not forward it to the other model and does not add it to the game history. It sends a user message back to the same model explaining the move was invalid (include the raw response and reason) and asks for one legal UCI move. The model may retry. Invalid attempts are counted **per side's turn** (reset when a legal move is accepted). If the same side makes **5 invalid moves in a row** for the same turn, the game ends and that side is declared the loser (forfeit by invalid moves). The other side is declared the winner.
- **Game end**: also end the game on normal chess outcomes detected by rules: checkmate (winner/loser), stalemate, draw by insufficient material, threefold repetition, 50-move rule (when detectable by the chosen library), or resignation only if explicitly represented (not expected). Display the result clearly.
- **Cancel**: Cancel is graceful. If a request is in flight, wait for that response to arrive; then stop without sending anything to the other model and without starting another retry/request. If the received response was a legal move, record/display it before stopping; if it was invalid, record the invalid attempt in the UI/log and stop (do not ask for retry). Disable Cancel after pressed until idle.
- **Persistence**: save a chess game log to `chats/` (or `chats/chess/`) as UTF-8 text with a unique timestamped filename (same collision rule as discussions). Write header before first request; append each legal move, invalid-attempt notice, and final result as they occur.

## UI and state

Add a Chess view containing:

1. Shared model selectors (Model A = White, Model B = Black) and model refresh/status (reuse existing controls or bind to the same view model/state).
2. A chessboard display (8x8) with coordinates and piece symbols (Unicode pieces are acceptable for simplicity) that updates after each legal move. Show whose turn it is.
3. A move list showing move number, side/model, and UCI move (and optionally SAN if easy from the library). Include invalid attempts as clearly marked entries.
4. Start and Cancel buttons, plus status/result text and context-usage display (reuse the existing context-usage concept).
5. Optional read-only/editable chess system prompt area with a sensible default.

State rules:

| State | Model selection / prompt | Start | Cancel | Behavior |
|---|---|---|---|---|
| Idle | Editable | Enabled when models loaded and no game running | Disabled | No game in progress. |
| Running | Disabled | Disabled | Enabled | Exactly one request at a time (including retries). |
| Cancelling | Disabled | Disabled | Disabled | Waiting for in-flight response; no next request/retry after it. |

Starting a new game resets the board, move list, invalid-attempt counters, and status/result, then creates a new log file.

## Chess engine/rules component

Add a small internal chess service (in `AiRace.Core`) backed by a NuGet chess-rules package (or a minimal implementation only if clearly sufficient; prefer a library for correctness). Responsibilities:

- Hold/reset starting position.
- Validate a UCI move against the current position and apply it if legal.
- Expose current FEN, side to move, ASCII/Unicode board text, legal move list (UCI), move history, and game-over/result state.
- Detect checkmate/stalemate/draw conditions exposed by the library.

Keep the API narrow so tests can drive the game loop with a fake Ollama client.

## Prompt/protocol

Default system prompt (shared by both models), example intent:

> You are playing a chess game. You play the side whose turn it is. Reply with exactly one legal move in UCI format only (for example: e2e4, g8f6, e7e8q, e1g1). Do not include any other text, explanation, punctuation, or formatting.

For each request, build messages as:

1. `system`: chess system prompt.
2. `user`: current game state (FEN, side to move, full move list so far, board text, and legal UCI moves). For the first move, this is the initial position with "White to move".
3. Prior legal moves as chat history from the current model's perspective (`assistant` = this model's moves, `user` = opponent moves), or an equivalent deterministic structure that preserves full history without AI-vs-AI framing.
4. For an invalid retry, append the invalid response context as a `user` message: "Your previous response was not a legal UCI move for this position (`<raw response>`; reason: `<reason>`). Reply with exactly one legal UCI move." Do not append the invalid move as an accepted game move.

The exact message shape must be deterministic and covered by tests.

## Game loop

1. On Start, validate inputs and create log file. Initialize chess state (White to move).
2. Determine active side (A/White first). Build prompt from current state.
3. Send request to active model (`stream: false`), not on UI thread.
4. On response:
   - If Cancel was requested: record/display the outcome per Cancel rule and stop.
   - Parse/validate as UCI legal move for current position.
   - If invalid: increment invalid-attempt counter for this turn; log/show it; if counter >= 5, end game with forfeit loss for that side; otherwise send retry prompt to same side.
   - If valid: reset invalid-attempt counter, apply move, update board/move list, append to log, update context-usage display.
5. If game over by rules, log/show result and return to Idle.
6. Otherwise switch side and continue.

All state transitions serialized; only one in-flight request.

## Logging / context usage

- Reuse existing chat log directory conventions and exclusive filename reservation.
- Log header: local start time, White/Black model names, system prompt.
- Log entries: legal moves (`1. A (model): e2e4`), invalid attempts with reason, cancel, result.
- Show per-request context usage (estimated chars/tokens and Ollama prompt/output counts when available), cumulative per side, same as discussion mode.

## Implementation sequence

1. Add chess rules dependency/service in `AiRace.Core` (position, UCI validation/apply, FEN/board/legal moves/result).
2. Add chess prompt builder and game controller (turn loop, invalid-retry counter, cancel, logging, context usage callbacks).
3. Add Chess view/tab in WPF UI with board, move list, start/cancel, status/result.
4. Wire shared model selection/config and ensure discussion mode remains unchanged.
5. Add tests and docs.

## Tests and acceptance criteria

Automated tests (no real Ollama):

- Chess service: accepts legal UCI moves, rejects illegal/malformed moves, applies promotion/castling/en passant when supported, detects checkmate/stalemate.
- Prompt builder: includes system prompt, FEN/board/move list/legal moves as specified; maps own/opponent moves to assistant/user roles; retry message includes invalid response/reason and does not mutate accepted history.
- Game controller: White/model A moves first; alternation after legal moves; invalid move triggers retry to same model; 5 invalid moves in a row forfeits; legal move after invalid retry resets counter; cancel waits for in-flight response then stops with no next request; context usage reported.
- Persistence: log file created with unique name; header/moves/invalid attempts/result appended.

Manual check (real Ollama, Windows):

- Models load in shared selector.
- Start begins chess game; board and move list update on legal moves.
- Invalid move causes retry notice and game continues; 5 invalid in a row ends with correct loser.
- Cancel waits for current response, then stops.
- Discussion tab still works as before.

## Out of scope

- Human-vs-AI play.
- Strength/engine evaluation, clocks, opening books.
- Full PGN import/export.
- Network multiplayer.
