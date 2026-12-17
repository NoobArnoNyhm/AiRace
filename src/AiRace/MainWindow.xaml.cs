using System.Windows;
using AiRace.Infrastructure;
using AiRace.ViewModels;

namespace AiRace;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();

        var settings = AppSettingsLoader.Load();
        _viewModel = new MainWindowViewModel(settings, new WpfUiDispatcher(Dispatcher));
        _viewModel.Discussion.CloseRequested += Close;
        _viewModel.Chess.CloseRequested += Close;
        DataContext = _viewModel;

        Loaded += async (_, _) => await _viewModel.InitializeAsync();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_viewModel.IsBusy) return;

        e.Cancel = true;
        _viewModel.IsClosing = true;

        if (_viewModel.Chess.IsRunning)
        {
            _viewModel.StatusText = "Window close requested. Waiting for the current chess AI response, then the game will stop before closing...";
            _viewModel.Chess.RequestCancelForClose();
        }
        else if (_viewModel.Discussion.IsRunning)
        {
            _viewModel.StatusText = "Window close requested. Waiting for the current response to finish and be saved before closing...";
            _viewModel.Discussion.RequestStopForClose();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.Dispose();
        base.OnClosed(e);
    }
}
