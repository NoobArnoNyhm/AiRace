using System.Collections.ObjectModel;
using System.Windows.Media;
using AiRace.Core;
using AiRace.Infrastructure;
using AiRace.Models;

namespace AiRace.ViewModels;

public sealed class ChessViewModel : ObservableObject, IChessGameCallbacks
{
    private readonly MainWindowViewModel _shell;
    private readonly ChessGameController _controller;
    private readonly IUiDispatcher _dispatcher;

    private string _systemPrompt = ChessPromptBuilder.DefaultSystemPrompt;
    private string _movesLog = string.Empty;
    private string _turnText = "White to move. Chess game not started.";
    private ChessGameState _state = ChessGameState.Idle;
    private string _stateText = "Chess state: Idle";
    private bool _closeRequested;

    public ChessViewModel(MainWindowViewModel shell, OllamaClient client, ChessTranscriptStore store, IUiDispatcher dispatcher)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _controller = new ChessGameController(client, store);
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        StartCommand = new RelayCommand(Start, CanStart);
        CancelCommand = new RelayCommand(Cancel, () => State == ChessGameState.Running);
        RenderBoard(Array.Empty<SquareView>());
    }

    public ObservableCollection<ChessSquareDisplay> Squares { get; } = new();

    public ChessGameState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                StateText = $"Chess state: {value}";
                OnPropertyChanged(nameof(IsRunning));
                _shell.RaiseCommandStates();
            }
        }
    }

    public bool IsRunning => State != ChessGameState.Idle;
    public bool CanEditInputs => !IsRunning && !_shell.Discussion.IsRunning;

    public string StateText
    {
        get => _stateText;
        private set => SetProperty(ref _stateText, value);
    }

    public string SystemPrompt
    {
        get => _systemPrompt;
        set => SetProperty(ref _systemPrompt, value);
    }

    public string MovesLog
    {
        get => _movesLog;
        set => SetProperty(ref _movesLog, value);
    }

    public string TurnText
    {
        get => _turnText;
        set => SetProperty(ref _turnText, value);
    }

    public RelayCommand StartCommand { get; }
    public RelayCommand CancelCommand { get; }

    public event Action? CloseRequested;

    public void NotifyCommandStateChanged()
    {
        StartCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanEditInputs));
    }

    private bool CanStart()
    {
        return !_shell.IsBusy
               && _shell.ModelsLoaded
               && !string.IsNullOrWhiteSpace(_shell.SelectedModelA)
               && !string.IsNullOrWhiteSpace(_shell.SelectedModelB);
    }

    private void Start()
    {
        if (!_shell.CanStartShared(out var error))
        {
            _shell.StatusText = error!;
            return;
        }

        var request = new ChessGameStartRequest(_shell.SelectedModelA!, _shell.SelectedModelB!, SystemPrompt);
        if (!_controller.TryStart(request, this, out error))
        {
            _shell.StatusText = error ?? "Could not start chess game.";
            return;
        }

        MovesLog = string.Empty;
    }

    private void Cancel()
    {
        if (State != ChessGameState.Running) return;
        _controller.RequestCancel(this);
        NotifyCommandStateChanged();
    }

    public bool RequestCancelForClose()
    {
        if (!IsRunning) return false;
        _closeRequested = true;
        _controller.RequestCancel(this);
        return true;
    }

    public void OnStateChanged(ChessGameState state, string statusMessage)
    {
        _dispatcher.Invoke(() =>
        {
            State = state;
            _shell.StatusText = statusMessage;
            if (state == ChessGameState.Idle && _closeRequested)
            {
                _closeRequested = false;
                _shell.IsClosing = false;
                CloseRequested?.Invoke();
            }
        });
    }

    public void OnGameReset(string board, IReadOnlyList<SquareView> squares, string fen)
    {
        _dispatcher.Invoke(() =>
        {
            MovesLog = string.Empty;
            RenderBoard(squares);
            TurnText = "White to move. Chess game started.";
            _shell.ContextUsageText = MainWindowViewModel.NoUsageText;
        });
    }

    public void OnMoveApplied(ChessMoveRecord move, string board, IReadOnlyList<SquareView> squares, string fen, IReadOnlyList<ChessMoveRecord> allMoves)
    {
        _dispatcher.Invoke(() =>
        {
            RenderBoard(squares);
            TurnText = $"Last move: {move.Number}{(move.Side == ChessSide.White ? "." : "...")} {move.Uci} ({move.Slot.Label()}, {move.ModelName})";
            MovesLog += FormatMoveForView(move) + Environment.NewLine;
        });
    }

    public void OnInvalidAttempt(ChessInvalidAttempt attempt, int consecutiveCount)
    {
        _dispatcher.Invoke(() =>
        {
            MovesLog += $"INVALID ({consecutiveCount}/5) {attempt.Slot.Label()} ({attempt.ModelName}): '{attempt.RawResponse}' — {attempt.Reason}" + Environment.NewLine;
        });
    }

    public void OnGameLogEntry(string entry)
    {
        _dispatcher.Invoke(() => _shell.StatusText = entry);
    }

    public void OnResult(string message, string? loser)
    {
        _dispatcher.Invoke(() =>
        {
            MovesLog += Environment.NewLine + "RESULT: " + message + Environment.NewLine;
            TurnText = message;
            _shell.StatusText = message;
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
            MovesLog += "[ERROR] " + message + Environment.NewLine;
        });
    }

    private void RenderBoard(IReadOnlyList<SquareView> squares)
    {
        Squares.Clear();
        for (var i = 0; i < 64; i++)
        {
            var sq = i < squares.Count ? squares[i] : new SquareView(string.Empty, string.Empty);
            var fileIndex = i % 8;
            var rankIndex = i / 8;
            var light = (fileIndex + rankIndex) % 2 == 0;
            Squares.Add(new ChessSquareDisplay
            {
                Square = sq.Square,
                PieceSymbol = string.IsNullOrWhiteSpace(sq.PieceSymbol) ? string.Empty : sq.PieceSymbol,
                SquareColor = light ? Colors.SandyBrown : Colors.Brown
            });
        }
    }

    private static string FormatMoveForView(ChessMoveRecord m)
    {
        var prefix = m.Number + (m.Side == ChessSide.White ? "." : "...");
        var san = string.IsNullOrWhiteSpace(m.San) ? string.Empty : $" ({m.San})";
        return $"{prefix} {m.Slot.Label()} ({m.ModelName}): {m.Uci}{san}";
    }
}
