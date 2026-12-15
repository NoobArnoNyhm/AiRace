using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using AiRace.Core;

namespace AiRace;

public partial class MainWindow : Window, IConversationCallbacks
{
    private readonly AppSettings _settings;
    private readonly OllamaClient _client;
    private readonly ChatTranscriptStore _store;
    private readonly ConversationController _controller;
    private readonly HttpClient _httpClient;
    private bool _isClosingAfterStop;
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
        _controller = new ConversationController(_client, _store);

        StatusTextBlock.Text = $"Ready. Ollama: {_settings.OllamaBaseUrl}. Chats: {_store.ChatsDirectory}. Refreshing models...";
        Loaded += async (_, _) => await LoadModelsAsync();
        UpdateUiState();
    }

    private static AppSettings LoadSettings()
    {
        // Look for appsettings.json next to the executable first, then in working directory.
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
                // Fall back to defaults; surface later via status.
            }
        }

        return new AppSettings();
    }

    private async Task LoadModelsAsync()
    {
        if (_controller.IsRunning)
        {
            SetStatus("Cannot refresh models while a discussion is running.");
            return;
        }

        try
        {
            SetBusyStatus("Loading models from Ollama...");
            RefreshModelsButton.IsEnabled = false;
            StartButton.IsEnabled = false;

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
                // Preserve selections if possible (not during running, but defensive).
                var prevA = ModelAComboBox.SelectedItem as string;
                var prevB = ModelBComboBox.SelectedItem as string;

                ModelAComboBox.ItemsSource = models;
                ModelBComboBox.ItemsSource = models;

                ModelAComboBox.SelectedItem = models.Contains(prevA ?? string.Empty) ? prevA : models[0];
                ModelBComboBox.SelectedItem = models.Contains(prevB ?? string.Empty) ? prevB : (models.Count > 1 ? models[1] : models[0]);

                _modelsLoaded = true;
                SetStatus($"Loaded {models.Count} model(s) from {_settings.OllamaBaseUrl}. Chats will be saved to: {_store.ChatsDirectory}");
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
            RefreshModelsButton.IsEnabled = !_controller.IsRunning;
            UpdateUiState();
        }
    }

    private async void RefreshModelsButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadModelsAsync();
    }

    private void TopicTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateUiState();
    }

    private void ModelSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        UpdateUiState();
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        var topic = TopicTextBox.Text?.Trim() ?? string.Empty;
        var systemPrompt = SystemPromptTextBox.Text ?? string.Empty;
        var modelA = ModelAComboBox.SelectedItem as string;
        var modelB = ModelBComboBox.SelectedItem as string;

        if (!_modelsLoaded)
        {
            SetStatus("Cannot start: models are not loaded. Refresh models after confirming Ollama is reachable.");
            return;
        }
        if (string.IsNullOrWhiteSpace(modelA) || string.IsNullOrWhiteSpace(modelB))
        {
            SetStatus("Cannot start: select both Model A and Model B.");
            return;
        }
        if (string.IsNullOrWhiteSpace(topic))
        {
            SetStatus("Cannot start: topic/statement is required.");
            return;
        }

        var request = new ConversationStartRequest(topic, systemPrompt, modelA, modelB);
        if (!_controller.TryStart(request, this, out var error))
        {
            SetStatus(error ?? "Could not start conversation.");
            UpdateUiState();
            return;
        }

        UpdateUiState();
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.State != ConversationState.Running) return;
        StopButton.IsEnabled = false;
        _controller.RequestStop(this);
        UpdateUiState();
    }

    private void UpdateUiState()
    {
        var state = _controller.State;
        StateTextBlock.Text = $"State: {state}";

        var idle = state == ConversationState.Idle;
        var running = state == ConversationState.Running;

        TopicTextBox.IsEnabled = idle;
        SystemPromptTextBox.IsEnabled = idle;
        ModelAComboBox.IsEnabled = idle;
        ModelBComboBox.IsEnabled = idle;
        RefreshModelsButton.IsEnabled = idle;

        StartButton.IsEnabled = idle && _modelsLoaded
            && ModelAComboBox.SelectedItem is string
            && ModelBComboBox.SelectedItem is string
            && !string.IsNullOrWhiteSpace(TopicTextBox.Text);

        StopButton.IsEnabled = running;
    }

    private void SetStatus(string message)
    {
        if (Dispatcher.CheckAccess())
        {
            StatusTextBlock.Text = message;
        }
        else
        {
            Dispatcher.Invoke(() => StatusTextBlock.Text = message);
        }
    }

    private void SetBusyStatus(string message)
    {
        StatusTextBlock.Text = message;
    }

    // IConversationCallbacks - may be called from background thread.
    public void OnStateChanged(ConversationState state, string statusMessage)
    {
        Dispatcher.Invoke(() =>
        {
            StateTextBlock.Text = $"State: {state}";
            StatusTextBlock.Text = statusMessage;
            UpdateUiState();

            // If we were closing and the conversation finished, close now.
            if (_isClosingAfterStop && state == ConversationState.Idle)
            {
                _isClosingAfterStop = false;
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
            ContextUsageTextBlock.Text = "Context usage: (no requests yet). Estimates are approximate; Ollama token counts shown when reported.";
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
                $"Model A: reqs={totals.ModelARequests}, current/last prompt~{(usage.Slot == ModelSlot.A ? usage.EstimatedPromptTokens : 0)} tok (see last), total prompt est.={totals.ModelAPromptTokensEstimated} tok, Ollama prompt total={aActual}. " +
                $"Model B: reqs={totals.ModelBRequests}, total prompt est.={totals.ModelBPromptTokensEstimated} tok, Ollama prompt total={bActual}. " +
                $"Last: {usage.ToDisplayString()} (token counts are approximate; Ollama prompt_eval_count is used when reported).";
        });
    }

    public void OnError(string message)
    {
        Dispatcher.Invoke(() =>
        {
            StatusTextBlock.Text = message;
            // Also append a visible marker to transcript for context.
            TranscriptTextBox.AppendText("[ERROR] " + message + Environment.NewLine + Environment.NewLine);
            TranscriptTextBox.ScrollToEnd();
        });
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_controller.IsRunning)
        {
            return;
        }

        // Graceful stop: keep window open, request stop, close after completion.
        e.Cancel = true;
        if (_isClosingAfterStop)
        {
            // Already stopping/closing; just wait.
            return;
        }

        _isClosingAfterStop = true;
        StatusTextBlock.Text = "Window close requested. Waiting for the current response to finish and be saved before closing...";
        StopButton.IsEnabled = false;
        _controller.RequestStopForClose(this);
        UpdateUiState();

        // Safety: if it never completes (shouldn't happen), don't deadlock the UI.
        // The OnStateChanged handler will close when idle.
        await Task.CompletedTask;
    }

    protected override void OnClosed(EventArgs e)
    {
        _httpClient.Dispose();
        base.OnClosed(e);
    }
}
