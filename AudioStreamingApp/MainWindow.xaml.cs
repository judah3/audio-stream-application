using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using AudioStreamingApp.Models;
using AudioStreamingApp.Services;
using AudioStreamingApp.Services.Audio;
using AudioStreamingApp.Services.Logging;
using AudioStreamingApp.Services.Networking;
using Forms = System.Windows.Forms;

namespace AudioStreamingApp;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ProcessItem> _processItems = [];
    private readonly ProcessEnumerationService _processEnumerationService;
    private readonly IAppLogger _logger;
    private readonly IAudioCaptureService _audioCaptureService;
    private readonly WebSocketStreamingService _webSocketService;
    private readonly Forms.NotifyIcon _trayIcon;

    private CancellationTokenSource? _streamingCts;
    private Task? _captureTask;
    private bool _isClosing;

    public MainWindow()
    {
        InitializeComponent();

        ProcessComboBox.ItemsSource = _processItems;

        _logger = new FileLogger(AppContext.BaseDirectory);
        _processEnumerationService = new ProcessEnumerationService();
        _audioCaptureService = new AudioCaptureService(_logger);
        _webSocketService = new WebSocketStreamingService(_logger);

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "Audio Streaming App",
            Visible = false
        };
        _trayIcon.DoubleClick += TrayIcon_OnDoubleClick;

        SetStatus("Not Connected", System.Windows.Media.Brushes.DarkGray);
    }

    private void MainWindow_OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshProcessList();
    }

    private void RefreshProcessesButton_OnClick(object sender, RoutedEventArgs e)
    {
        RefreshProcessList();
    }

    private async void StartStreamingButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (ProcessComboBox.SelectedItem is not ProcessItem selectedProcess)
        {
            System.Windows.MessageBox.Show(this, "Select a running application from the list.", "Validation", MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!Uri.TryCreate(ServerUrlTextBox.Text.Trim(), UriKind.Absolute, out var serverUri)
            || !(serverUri.Scheme.Equals("ws", StringComparison.OrdinalIgnoreCase)
                 || serverUri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase)))
        {
            System.Windows.MessageBox.Show(this, "Enter a valid ws:// or wss:// server URL.", "Validation", MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        StartStreamingButton.IsEnabled = false;
        StopStreamingButton.IsEnabled = true;
        SetStatus("Streaming", System.Windows.Media.Brushes.ForestGreen);

        _streamingCts = new CancellationTokenSource();

        try
        {
            await _webSocketService.StartAsync(serverUri, _streamingCts.Token);

            _captureTask = Task.Run(() =>
                _audioCaptureService.CaptureAsync(
                    selectedProcess.ProcessId,
                    async chunk => await _webSocketService.EnqueueAudioAsync(chunk, _streamingCts.Token),
                    _streamingCts.Token));

            _ = _captureTask.ContinueWith(t =>
            {
                if (t.Exception is not null)
                {
                    _logger.Error(t.Exception, "Audio capture task ended with an error.");
                    Dispatcher.Invoke(() =>
                    {
                        SetStatus("Stopped", System.Windows.Media.Brushes.IndianRed);
                        StartStreamingButton.IsEnabled = true;
                        StopStreamingButton.IsEnabled = false;
                    });
                }
            }, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to start streaming.");
            await StopStreamingAsync(updateStatus: false);
            SetStatus("Stopped", System.Windows.Media.Brushes.IndianRed);
            System.Windows.MessageBox.Show(this, $"Could not start streaming: {ex.Message}", "Error", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void StopStreamingButton_OnClick(object sender, RoutedEventArgs e)
    {
        await StopStreamingAsync(updateStatus: true);
    }

    private void MainWindow_OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized || _isClosing)
        {
            return;
        }

        Hide();
        ShowInTaskbar = false;
        _trayIcon.Visible = true;
    }

    private async void MainWindow_OnClosing(object? sender, CancelEventArgs e)
    {
        _isClosing = true;
        await StopStreamingAsync(updateStatus: false);

        _trayIcon.Visible = false;
        _trayIcon.Dispose();
    }

    private void TrayIcon_OnDoubleClick(object? sender, EventArgs e)
    {
        Show();
        ShowInTaskbar = true;
        WindowState = WindowState.Normal;
        Activate();
        _trayIcon.Visible = false;
    }

    private async Task StopStreamingAsync(bool updateStatus)
    {
        if (_streamingCts is null)
        {
            if (updateStatus)
            {
                SetStatus("Stopped", System.Windows.Media.Brushes.IndianRed);
            }

            StartStreamingButton.IsEnabled = true;
            StopStreamingButton.IsEnabled = false;
            return;
        }

        try
        {
            _streamingCts.Cancel();

            if (_captureTask is not null)
            {
                try
                {
                    await _captureTask;
                }
                catch (OperationCanceledException)
                {
                    // Expected while stopping.
                }
            }

            await _webSocketService.StopAsync();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Error while stopping streaming.");
        }
        finally
        {
            _captureTask = null;
            _streamingCts.Dispose();
            _streamingCts = null;

            StartStreamingButton.IsEnabled = true;
            StopStreamingButton.IsEnabled = false;

            if (updateStatus)
            {
                SetStatus("Stopped", System.Windows.Media.Brushes.IndianRed);
            }
        }
    }

    private void RefreshProcessList()
    {
        var processes = _processEnumerationService.GetVisibleWindowProcesses();
        _processItems.Clear();
        foreach (var process in processes)
        {
            _processItems.Add(process);
        }

        if (_processItems.Count > 0 && ProcessComboBox.SelectedItem is null)
        {
            ProcessComboBox.SelectedIndex = 0;
        }
    }

    private void SetStatus(string text, System.Windows.Media.Brush color)
    {
        StatusTextBlock.Text = text;
        StatusEllipse.Fill = color;
    }
}
