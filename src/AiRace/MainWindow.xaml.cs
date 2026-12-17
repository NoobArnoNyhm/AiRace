using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using AiRace.Core;

namespace AiRace;

public sealed class ChessSquareDisplay
{
    public string Square { get; set; } = string.Empty;
    public string PieceSymbol { get; set; } = string.Empty;
    public Color SquareColor { get; set; }
}

public partial class MainWindow : Window, IConversationCallbacks, IChessGameCallbacks
{
    private readonly AppSettings _settings;
    private readonly OllamaClient _client;
    private readonly ChatTranscriptStore _store;
    private readonly ChessTranscriptStore _chessStore;
    private readonly ConversationController _controller;
    private readonly ChessGameController _chessController;
    private readonly HttpClient _httpClient;
    private bool _isClosingAfterStop;
    private bool _isClosingAfterChessCancel;
    private bool _modelsLoaded;

    public MainWindow()
    {
        InitializeComponent();

        _settings = LoadSettings();
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(_settings.OllamaBaseUrl.TrimEnd('/')),
            Timeout = TimeSpan.FromSeconds(Math.Max(5, _settings.RequestTimeoutSeconds))
        };
        _client = new OllamaClient(_httpClient);

        var chatsDir = Path.Combine(AppContext.BaseDirectory, "chats");
        _store = new ChatTranscriptStore(chatsDir);
        _chessStore = new ChessTranscriptStore(Path.Combine(chatsDir, "chess"));
        _controller = new ConversationController(_client, _store);
        _chessController = new ChessGameController(_client, _chessStore);

        ChessSystemPromptTextBox.Text = ChessPromptBuilder.DefaultSystemPrompt;
        RenderChessBoard(Array.Empty<SquareView>());

        StatusTextBlock.Text = $"Ready. Ollama: {_settings.OllamaBaseUrl}. Chats: {_store.ChatsDirectory}. Refreshing models...";
        Loaded += async (_, _) => await LoadModelsAsync();
        UpdateUiState();
    }

    private static AppSettings LoadSettings()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "appsettings.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json")
        };

        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var json = File.ReadAllText(path);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
                if (settings != null)
                {
                    if (string.IsNullOrWhiteSpace(settings.OllamaBaseUrl))
                        settings.OllamaBaseUrl = "http://localhost:11434";
                    if (settings.RequestTimeoutSeconds <= 0)
                        settings.RequestTimeoutSeconds = 1800;
                    return settings;
                }
            }
            catch
            {
                // Fall back to defaults.
            }
        }
        return new AppSettings();
    }

    private bool AnyModeBusy => _controller.IsRunning || _chessController.IsRunning;

    private async Task LoadModelsAsync()
    {
        if (AnyModeBusy)
        {
            SetStatus("Cannot refresh models while a discussion or chess game is running.");
            return;
        }

        try
        {
            SetBusyStatus("Loading models from Ollama...");
            RefreshModelsButton.IsEnabled = false;
            StartButton.IsEnabled = false;
            ChessStartButton.IsEnabled = false;

            var models = await _client.GetModelNamesAsync();

            if (models.Count == 0)
            {
                _modelsLoaded = false;
                ModelAComboBox.ItemsSource = Array.Empty<string>();
                ModelBComboBox.ItemsSource = Array.Empty<string>();
                ModelAComboBox.SelectedItem = null;
                ModelBComboBox.SelectedItem = null;
                SetStatus("No models were returned by Ollama. Install a model on the server and click Refresh models. " +
                          $"Server: {_settings.OllamaBaseUrl}");
            }
            else
            {
                var prevA = ModelAComboBox.SelectedItem as string;
                var prevB = ModelBComboBox.SelectedItem as string;

                ModelAComboBox.ItemsSource = models;
                ModelBComboBox.ItemsSource = models;
                ModelAComboBox.SelectedItem = models.Contains(prevA ?? string.Empty) ? prevA : models[0];
                ModelBComboBox.SelectedItem = models.Contains(prevB ?? string.Empty) ? prevB : (models.Count > 1 ? models[1] : models[0]);

                _modelsLoaded = true;
                SetStatus($"Loaded {models.Count} model(s) from {_settings.OllamaBaseUrl}. Chats: {_store.ChatsDirectory}. Chess logs: {_chessStore.Directory}");
            }
        }
        catch (Exception ex)
        {
            _modelsLoaded = false;
            ModelAComboBox.ItemsSource = Array.Empty<string>();
            ModelBComboBox.ItemsSource = Array.Empty<string>();
            ModelAComboBox.SelectedItem = null;
            ModelBComboBox.SelectedItem = null;
            SetStatus("Failed to load models from Ollama. " +
                      $"Check that Ollama is running and the configured URL is reachable from Windows. " +
                      $"URL: {_settings.OllamaBaseUrl}. Error: {ex.Message}");
        }
        finally
        {
            UpdateUiState();
        }
    }

    private async void RefreshModelsButton_Click(object sender, RoutedEventArgs e) => await LoadModelsAsync();

    private void TopicTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateUiState();

    private void ModelSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateUiState();

    private void ModeTabControl_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        UpdateUiState();
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        var topic = TopicTextBox.Text?.Trim() ?? string.Empty;
        var systemPrompt = SystemPromptTextBox.Text ?? string.Empty;
        var modelA = ModelAComboBox.SelectedItem as string;
        var modelB = ModelBComboBox.SelectedItem as string;

        if (!CanStartMode(modelA, modelB, out var error, chessMode: false))
        {
            SetStatus(error!);
            UpdateUiState();
            return;
        }

        var request = new ConversationStartRequest(topic, systemPrompt, modelA!, modelB!);
        if (!_controller.TryStart(request, this, out error))
        {
            SetStatus(error ?? "Could not start conversation.");
            UpdateUiState();
            return;
        }
        UpdateUiState();
    }

    private void ChessStartButton_Click(object sender, RoutedEventArgs e)
    {
        var modelA = ModelAComboBox.SelectedItem as string;
        var modelB = ModelBComboBox.SelectedItem as string;

        if (!CanStartMode(modelA, modelB, out var error, chessMode: true))
        {
            SetStatus(error!);
            UpdateUiState();
            return;
        }

        var request = new ChessGameStartRequest(modelA!, modelB!, ChessSystemPromptTextBox.Text ?? string.Empty);
        if (!_chessController.TryStart(request, this, out error))
        {
            SetStatus(error ?? "Could not start chess game.");
            UpdateUiState();
            return;
        }

        ChessMovesTextBox.Clear();
        UpdateUiState();
    }

    private bool CanStartMode(string? modelA, string? modelB, out string? error, bool chessMode)
    {
        if (!_modelsLoaded)
        {
            error = "Cannot start: models are not loaded. Refresh models after confirming Ollama is reachable.";
            return false;
        }
        if (AnyModeBusy)
        {
            error = "Cannot start: another discussion or chess game is already running.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(modelA) || string.IsNullOrWhiteSpace(modelB))
        {
            error = "Cannot start: select both Model A and Model B.";
            return false;
        }
        if (!chessMode && string.IsNullOrWhiteSpace(TopicTextBox.Text))
        {
            error = "Cannot start: topic/statement is required.";
            return false;
        }
        error = null;
        return true;
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.State != ConversationState.Running) return;
        StopButton.IsEnabled = false;
        _controller.RequestStop(this);
        UpdateUiState();
    }

    private void ChessCancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_chessController.State != ChessGameState.Running) return;
        ChessCancelButton.IsEnabled = false;
        _chessController.RequestCancel(this);
        UpdateUiState();
    }

    private void UpdateUiState()
    {
        var state = _controller.State;
        var chessState = _chessController.State;
        var anyBusy = AnyModeBusy;
        var idle = !anyBusy;
        var running = state == ConversationState.Running;

        StateTextBlock.Text = $"State: {state}";
        ChessStateTextBlock.Text = $"Chess state: {chessState}";

        TopicTextBox.IsEnabled = state == ConversationState.Idle && !_chessController.IsRunning;
        SystemPromptTextBox.IsEnabled = state == ConversationState.Idle && !_chessController.IsRunning;
        ChessSystemPromptTextBox.IsEnabled = chessState == ChessGameState.Idle && !_controller.IsRunning;

        ModelAComboBox.IsEnabled = idle;
        ModelBComboBox.IsEnabled = idle;
        RefreshModelsButton.IsEnabled = idle;

        var selected = ModelAComboBox.SelectedItem is string && ModelBComboBox.SelectedItem is string;
        StartButton.IsEnabled = state == ConversationState.Idle && !_chessController.IsRunning
            && _modelsLoaded && selected && !string.IsNullOrWhiteSpace(TopicTextBox.Text);
        ChessStartButton.IsEnabled = chessState == ChessGameState.Idle && !_controller.IsRunning
            && _modelsLoaded && selected;

        StopButton.IsEnabled = running;
        ChessCancelButton.IsEnabled = chessState == ChessGameState.Running;
    }

    private void SetStatus(string message)
    {
        if (Dispatcher.CheckAccess()) StatusTextBlock.Text = message;
        else Dispatcher.Invoke(() => StatusTextBlock.Text = message);
    }

    private void SetBusyStatus(string message) => StatusTextBlock.Text = message;

    // ---- IConversationCallbacks ----

    public void OnStateChanged(ConversationState state, string statusMessage)
    {
        Dispatcher.Invoke(() =>
        {
            StateTextBlock.Text = $"State: {state}";
            StatusTextBlock.Text = statusMessage;
            UpdateUiState();
            if (_isClosingAfterStop && state == ConversationState.Idle)
            {
                _isClosingAfterStop = false;
                Close();
            }
            else if (_isClosingAfterChessCancel && state == ConversationState.Idle && !_chessController.IsRunning)
            {
                _isClosingAfterChessCancel = false;
                Close();
            }
        });
    }

    public void OnTranscriptReset(string headerText)
    {
        Dispatcher.Invoke(() =>
        {
            TranscriptTextBox.Clear();
            TranscriptTextBox.AppendText(headerText);
            TranscriptTextBox.AppendText(Environment.NewLine);
            TranscriptTextBox.ScrollToEnd();
            ContextUsageTextBlock.Text = NoUsageText;
        });
    }

    public void OnTurnCompleted(ConversationTurn turn, string formattedEntry)
    {
        Dispatcher.Invoke(() =>
        {
            TranscriptTextBox.AppendText(formattedEntry);
            TranscriptTextBox.ScrollToEnd();
        });
    }

    public void OnContextUsageUpdated(ContextUsage usage, ContextUsageTotals totals)
    {
        Dispatcher.Invoke(() =>
        {
            var aActual = totals.ModelAPromptTokensActual.HasValue ? totals.ModelAPromptTokensActual.Value.ToString() : "n/a";
            var bActual = totals.ModelBPromptTokensActual.HasValue ? totals.ModelBPromptTokensActual.Value.ToString() : "n/a";
            ContextUsageTextBlock.Text =
                $"Context usage (estimate): " +
                $"Model A: reqs={totals.ModelARequests}, total prompt est.={totals.ModelAPromptTokensEstimated} tok, Ollama prompt total={aActual}. " +
                $"Model B: reqs={totals.ModelBRequests}, total prompt est.={totals.ModelBPromptTokensEstimated} tok, Ollama prompt total={bActual}. " +
                $"Last: {usage.ToDisplayString()} (token counts are approximate; Ollama prompt_eval_count is used when reported).";
        });
    }

    public void OnError(string message)
    {
        Dispatcher.Invoke(() =>
        {
            StatusTextBlock.Text = message;
            TranscriptTextBox.AppendText("[ERROR] " + message + Environment.NewLine + Environment.NewLine);
            TranscriptTextBox.ScrollToEnd();
        });
    }

    // ---- IChessGameCallbacks ----

    public void OnStateChanged(ChessGameState state, string statusMessage)
    {
        Dispatcher.Invoke(() =>
        {
            ChessStateTextBlock.Text = $"Chess state: {state}";
            StatusTextBlock.Text = statusMessage;
            UpdateUiState();
            if (_isClosingAfterChessCancel && state == ChessGameState.Idle && !_controller.IsRunning)
            {
                _isClosingAfterChessCancel = false;
                Close();
            }
        });
    }

    public void OnGameReset(string board, IReadOnlyList<SquareView> squares, string fen)
    {
        Dispatcher.Invoke(() =>
        {
            ChessMovesTextBox.Clear();
            RenderChessBoard(squares);
            ChessTurnTextBlock.Text = "White to move. Chess game started.";
            ContextUsageTextBlock.Text = NoUsageText;
        });
    }

    public void OnMoveApplied(ChessMoveRecord move, string board, IReadOnlyList<SquareView> squares, string fen, IReadOnlyList<ChessMoveRecord> allMoves)
    {
        Dispatcher.Invoke(() =>
        {
            RenderChessBoard(squares);
            ChessTurnTextBlock.Text = $"Last move: {move.Number}{(move.Side == ChessSide.White ? "." : "...")} {move.Uci} ({move.Slot.Label()}, {move.ModelName})";

            ChessMovesTextBox.AppendText(FormatMoveForView(move) + Environment.NewLine);
            ChessMovesTextBox.ScrollToEnd();
        });
    }

    public void OnInvalidAttempt(ChessInvalidAttempt attempt, int consecutiveCount)
    {
        Dispatcher.Invoke(() =>
        {
            ChessMovesTextBox.AppendText($"INVALID ({consecutiveCount}/5) {attempt.Slot.Label()} ({attempt.ModelName}): '{attempt.RawResponse}' — {attempt.Reason}" + Environment.NewLine);
            ChessMovesTextBox.ScrollToEnd();
        });
    }

    public void OnGameLogEntry(string entry)
    {
        Dispatcher.Invoke(() => StatusTextBlock.Text = entry);
    }

    public void OnResult(string message, string? loser)
    {
        Dispatcher.Invoke(() =>
        {
            ChessMovesTextBox.AppendText(Environment.NewLine + "RESULT: " + message + Environment.NewLine);
            ChessMovesTextBox.ScrollToEnd();
            ChessTurnTextBlock.Text = message;
            StatusTextBlock.Text = message;
        });
    }

    private static string NoUsageText => "Context usage: (no requests yet). Estimates are approximate; Ollama token counts shown when reported.";

    private void UpdateContextUsage(ContextUsage usage, ContextUsageTotals totals)
    {
        Dispatcher.Invoke(() =>
        {
            var aActual = totals.ModelAPromptTokensActual.HasValue ? totals.ModelAPromptTokensActual.Value.ToString() : "n/a";
            var bActual = totals.ModelBPromptTokensActual.HasValue ? totals.ModelBPromptTokensActual.Value.ToString() : "n/a";
            ContextUsageTextBlock.Text =
                $"Context usage (estimate): " +
                $"Model A: reqs={totals.ModelARequests}, total prompt est.={totals.ModelAPromptTokensEstimated} tok, Ollama prompt total={aActual}. " +
                $"Model B: reqs={totals.ModelBRequests}, total prompt est.={totals.ModelBPromptTokensEstimated} tok, Ollama prompt total={bActual}. " +
                $"Last: {usage.ToDisplayString()} (token counts are approximate; Ollama prompt_eval_count is used when reported).";
        });
    }

    private static string FormatMoveForView(ChessMoveRecord m)
    {
        var prefix = m.Number + (m.Side == ChessSide.White ? "." : "...");
        var san = string.IsNullOrWhiteSpace(m.San) ? string.Empty : $" ({m.San})";
        return $"{prefix} {m.Slot.Label()} ({m.ModelName}): {m.Uci}{san}";
    }

    private void RenderChessBoard(IReadOnlyList<SquareView> squares)
    {
        var list = new List<ChessSquareDisplay>();
        for (var i = 0; i < 64; i++)
        {
            var sq = i < squares.Count ? squares[i] : new SquareView(string.Empty, string.Empty);
            var fileIndex = i % 8;
            var rankIndex = i / 8;
            var light = (fileIndex + rankIndex) % 2 == 0;
            list.Add(new ChessSquareDisplay
            {
                Square = sq.Square,
                PieceSymbol = string.IsNullOrWhiteSpace(sq.PieceSymbol) ? string.Empty : sq.PieceSymbol,
                SquareColor = light ? Colors.SandyBrown : Colors.Brown
            });
        }
        ChessBoardItemsControl.ItemsSource = list;
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!AnyModeBusy) return;

        e.Cancel = true;

        if (_chessController.IsRunning)
        {
            _isClosingAfterChessCancel = true;
            StatusTextBlock.Text = "Window close requested. Waiting for the current chess AI response, then the game will stop before closing...";
            ChessCancelButton.IsEnabled = false;
            _chessController.RequestCancel(this);
        }
        else if (_controller.IsRunning)
        {
            _isClosingAfterStop = true;
            StatusTextBlock.Text = "Window close requested. Waiting for the current response to finish and be saved before closing...";
            StopButton.IsEnabled = false;
            _controller.RequestStopForClose(this);
        }

        UpdateUiState();
        await Task.CompletedTask;
    }

    protected override void OnClosed(EventArgs e)
    {
        _httpClient.Dispose();
        base.OnClosed(e);
    }
}
