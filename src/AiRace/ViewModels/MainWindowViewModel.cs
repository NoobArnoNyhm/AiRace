using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using AiRace.Core;
using AiRace.Infrastructure;

namespace AiRace.ViewModels;

public sealed class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly OllamaClient _client;
    private readonly IUiDispatcher _dispatcher;

    private string? _selectedModelA;
    private string? _selectedModelB;
    private string _statusText;
    private string _contextUsageText = NoUsageText;
    private bool _modelsLoaded;
    private bool _isClosing;

    public MainWindowViewModel(AppSettings settings, IUiDispatcher dispatcher)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(settings.OllamaBaseUrl.TrimEnd('/')),
            Timeout = TimeSpan.FromSeconds(Math.Max(5, settings.RequestTimeoutSeconds))
        };
        _client = new OllamaClient(_httpClient);

        var chatsDir = Path.Combine(AppContext.BaseDirectory, "chats");
        DiscussionStore = new ChatTranscriptStore(chatsDir);
        ChessStore = new ChessTranscriptStore(Path.Combine(chatsDir, "chess"));

        Discussion = new DiscussionViewModel(this, _client, DiscussionStore, _dispatcher);
        Chess = new ChessViewModel(this, _client, ChessStore, _dispatcher);

        RefreshModelsCommand = new AsyncRelayCommand(LoadModelsAsync, () => !IsBusy);
        _statusText = $"Ready. Ollama: {settings.OllamaBaseUrl}. Chats: {DiscussionStore.ChatsDirectory}. Refreshing models...";
    }

    public AppSettings Settings { get; }
    public ChatTranscriptStore DiscussionStore { get; }
    public ChessTranscriptStore ChessStore { get; }
    public DiscussionViewModel Discussion { get; }
    public ChessViewModel Chess { get; }

    public ObservableCollection<string> Models { get; } = new();

    public string? SelectedModelA
    {
        get => _selectedModelA;
        set
        {
            if (SetProperty(ref _selectedModelA, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public string? SelectedModelB
    {
        get => _selectedModelB;
        set
        {
            if (SetProperty(ref _selectedModelB, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string ContextUsageText
    {
        get => _contextUsageText;
        set => SetProperty(ref _contextUsageText, value);
    }

    public bool ModelsLoaded
    {
        get => _modelsLoaded;
        private set
        {
            if (SetProperty(ref _modelsLoaded, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public bool IsBusy => Discussion.IsRunning || Chess.IsRunning;
    public bool CanSelectModels => !IsBusy;

    public bool IsClosing
    {
        get => _isClosing;
        set => SetProperty(ref _isClosing, value);
    }

    public AsyncRelayCommand RefreshModelsCommand { get; }

    public static string NoUsageText =>
        "Context usage: (no requests yet). Estimates are approximate; Ollama token counts shown when reported.";

    public void RaiseCommandStates()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanSelectModels));
        RefreshModelsCommand.RaiseCanExecuteChanged();
        Discussion.NotifyCommandStateChanged();
        Chess.NotifyCommandStateChanged();
    }

    public async Task InitializeAsync() => await LoadModelsAsync();

    public async Task LoadModelsAsync()
    {
        if (IsBusy)
        {
            StatusText = "Cannot refresh models while a discussion or chess game is running.";
            return;
        }

        try
        {
            StatusText = "Loading models from Ollama...";
            ModelsLoaded = false;
            RaiseCommandStates();

            var models = await _client.GetModelNamesAsync();

            if (models.Count == 0)
            {
                Models.Clear();
                SelectedModelA = null;
                SelectedModelB = null;
                ModelsLoaded = false;
                StatusText = "No models were returned by Ollama. Install a model on the server and click Refresh models. " +
                             $"Server: {Settings.OllamaBaseUrl}";
            }
            else
            {
                var prevA = SelectedModelA;
                var prevB = SelectedModelB;

                Models.Clear();
                foreach (var model in models) Models.Add(model);

                SelectedModelA = models.Contains(prevA ?? string.Empty) ? prevA : models[0];
                SelectedModelB = models.Contains(prevB ?? string.Empty) ? prevB : (models.Count > 1 ? models[1] : models[0]);

                ModelsLoaded = true;
                StatusText = $"Loaded {models.Count} model(s) from {Settings.OllamaBaseUrl}. Chats: {DiscussionStore.ChatsDirectory}. Chess logs: {ChessStore.Directory}";
            }
        }
        catch (Exception ex)
        {
            Models.Clear();
            SelectedModelA = null;
            SelectedModelB = null;
            ModelsLoaded = false;
            StatusText = "Failed to load models from Ollama. " +
                         $"Check that Ollama is running and the configured URL is reachable from Windows. " +
                         $"URL: {Settings.OllamaBaseUrl}. Error: {ex.Message}";
        }
        finally
        {
            RaiseCommandStates();
        }
    }

    public void UpdateContextUsage(ContextUsage usage, ContextUsageTotals totals)
    {
        var aActual = totals.ModelAPromptTokensActual.HasValue ? totals.ModelAPromptTokensActual.Value.ToString() : "n/a";
        var bActual = totals.ModelBPromptTokensActual.HasValue ? totals.ModelBPromptTokensActual.Value.ToString() : "n/a";
        ContextUsageText =
            $"Context usage (estimate): " +
            $"Model A: reqs={totals.ModelARequests}, total prompt est.={totals.ModelAPromptTokensEstimated} tok, Ollama prompt total={aActual}. " +
            $"Model B: reqs={totals.ModelBRequests}, total prompt est.={totals.ModelBPromptTokensEstimated} tok, Ollama prompt total={bActual}. " +
            $"Last: {usage.ToDisplayString()} (token counts are approximate; Ollama prompt_eval_count is used when reported).";
    }

    public bool CanStartShared(out string? error)
    {
        if (!ModelsLoaded)
        {
            error = "Cannot start: models are not loaded. Refresh models after confirming Ollama is reachable.";
            return false;
        }
        if (IsBusy)
        {
            error = "Cannot start: another discussion or chess game is already running.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(SelectedModelA) || string.IsNullOrWhiteSpace(SelectedModelB))
        {
            error = "Cannot start: select both Model A and Model B.";
            return false;
        }
        error = null;
        return true;
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
