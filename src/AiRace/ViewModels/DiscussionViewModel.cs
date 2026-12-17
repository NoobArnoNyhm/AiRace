using AiRace.Core;
using AiRace.Infrastructure;

namespace AiRace.ViewModels;

public sealed class DiscussionViewModel : ObservableObject, IConversationCallbacks
{
    private readonly MainWindowViewModel _shell;
    private readonly ConversationController _controller;
    private readonly IUiDispatcher _dispatcher;

    private string _topic = string.Empty;
    private string _systemPrompt = string.Empty;
    private string _transcript = string.Empty;
    private ConversationState _state = ConversationState.Idle;
    private string _stateText = "State: Idle";
    private bool _closeRequested;

    public DiscussionViewModel(MainWindowViewModel shell, OllamaClient client, ChatTranscriptStore store, IUiDispatcher dispatcher)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _controller = new ConversationController(client, store);
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        StartCommand = new RelayCommand(Start, CanStart);
        StopCommand = new RelayCommand(Stop, () => State == ConversationState.Running);
    }

    public ConversationState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                StateText = $"State: {value}";
                OnPropertyChanged(nameof(IsRunning));
                _shell.RaiseCommandStates();
            }
        }
    }

    public bool IsRunning => State != ConversationState.Idle;
    public bool CanEditInputs => !IsRunning && !_shell.Chess.IsRunning;

    public string StateText
    {
        get => _stateText;
        private set => SetProperty(ref _stateText, value);
    }

    public string Topic
    {
        get => _topic;
        set
        {
            if (SetProperty(ref _topic, value))
            {
                _shell.RaiseCommandStates();
            }
        }
    }

    public string SystemPrompt
    {
        get => _systemPrompt;
        set => SetProperty(ref _systemPrompt, value);
    }

    public string Transcript
    {
        get => _transcript;
        set => SetProperty(ref _transcript, value);
    }

    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }

    public void NotifyCommandStateChanged()
    {
        StartCommand.RaiseCanExecuteChanged();
        StopCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanEditInputs));
    }

    private bool CanStart()
    {
        return !_shell.IsBusy
               && _shell.ModelsLoaded
               && !string.IsNullOrWhiteSpace(_shell.SelectedModelA)
               && !string.IsNullOrWhiteSpace(_shell.SelectedModelB)
               && !string.IsNullOrWhiteSpace(Topic);
    }

    private void Start()
    {
        if (!_shell.CanStartShared(out var error))
        {
            _shell.StatusText = error!;
            return;
        }
        if (string.IsNullOrWhiteSpace(Topic))
        {
            _shell.StatusText = "Cannot start: topic/statement is required.";
            return;
        }

        var request = new ConversationStartRequest(Topic.Trim(), SystemPrompt, _shell.SelectedModelA!, _shell.SelectedModelB!);
        if (!_controller.TryStart(request, this, out error))
        {
            _shell.StatusText = error ?? "Could not start conversation.";
            return;
        }
    }

    private void Stop()
    {
        if (State != ConversationState.Running) return;
        _controller.RequestStop(this);
        NotifyCommandStateChanged();
    }

    public bool RequestStopForClose()
    {
        if (!IsRunning) return false;
        _closeRequested = true;
        _controller.RequestStopForClose(this);
        return true;
    }

    public void OnStateChanged(ConversationState state, string statusMessage)
    {
        _dispatcher.Invoke(() =>
        {
            State = state;
            _shell.StatusText = statusMessage;
            if (state == ConversationState.Idle && _closeRequested)
            {
                _closeRequested = false;
                _shell.IsClosing = false;
                CloseRequested?.Invoke();
            }
        });
    }

    public void OnTranscriptReset(string headerText)
    {
        _dispatcher.Invoke(() =>
        {
            Transcript = headerText + Environment.NewLine;
            _shell.ContextUsageText = MainWindowViewModel.NoUsageText;
        });
    }

    public void OnTurnCompleted(ConversationTurn turn, string formattedEntry)
    {
        _dispatcher.Invoke(() =>
        {
            Transcript += formattedEntry;
        });
    }

    public void OnContextUsageUpdated(ContextUsage usage, ContextUsageTotals totals)
    {
        _dispatcher.Invoke(() => _shell.UpdateContextUsage(usage, totals));
    }

    public void OnError(string message)
    {
        _dispatcher.Invoke(() =>
        {
            _shell.StatusText = message;
            Transcript += "[ERROR] " + message + Environment.NewLine + Environment.NewLine;
        });
    }

    public event Action? CloseRequested;
}
