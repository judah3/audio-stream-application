using System.Net.WebSockets;
using System.Threading.Channels;
using AudioStreamingApp.Services.Logging;

namespace AudioStreamingApp.Services.Networking;

public sealed class WebSocketStreamingService : IAsyncDisposable
{
    private readonly IAppLogger _logger;

    private ClientWebSocket? _socket;
    private Channel<byte[]>? _channel;
    private CancellationTokenSource? _serviceCts;
    private Task? _sendLoopTask;
    private Uri? _serverUri;

    public WebSocketStreamingService(IAppLogger logger)
    {
        _logger = logger;
    }

    public async Task StartAsync(Uri serverUri, CancellationToken cancellationToken)
    {
        if (_sendLoopTask is not null)
        {
            throw new InvalidOperationException("WebSocket streaming service is already running.");
        }

        _serverUri = serverUri;
        _channel = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        _serviceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _sendLoopTask = Task.Run(() => SendLoopAsync(_serviceCts.Token), _serviceCts.Token);

        await EnsureConnectedAsync(_serviceCts.Token);
    }

    public ValueTask EnqueueAudioAsync(byte[] chunk, CancellationToken cancellationToken)
    {
        if (_channel is null)
        {
            throw new InvalidOperationException("WebSocket streaming service is not running.");
        }

        return _channel.Writer.WriteAsync(chunk, cancellationToken);
    }

    public async Task StopAsync()
    {
        _channel?.Writer.TryComplete();

        if (_serviceCts is not null)
        {
            _serviceCts.Cancel();
        }

        if (_sendLoopTask is not null)
        {
            try
            {
                await _sendLoopTask;
            }
            catch (OperationCanceledException)
            {
                // Expected while stopping.
            }
        }

        await DisposeSocketAsync();

        _serviceCts?.Dispose();
        _serviceCts = null;
        _channel = null;
        _sendLoopTask = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }

    private async Task SendLoopAsync(CancellationToken cancellationToken)
    {
        if (_channel is null)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            byte[] chunk;
            try
            {
                chunk = await _channel.Reader.ReadAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ChannelClosedException)
            {
                break;
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await EnsureConnectedAsync(cancellationToken);
                    if (_socket is null)
                    {
                        continue;
                    }

                    await _socket.SendAsync(chunk, WebSocketMessageType.Binary, true, cancellationToken);
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.Warn($"WebSocket send failed: {ex.Message}. Reconnecting...");
                    await DisposeSocketAsync();
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                }
            }
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_socket?.State == WebSocketState.Open)
        {
            return;
        }

        await DisposeSocketAsync();

        if (_serverUri is null)
        {
            throw new InvalidOperationException("WebSocket URL is not configured.");
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            var socket = new ClientWebSocket
            {
                Options =
                {
                    KeepAliveInterval = TimeSpan.FromSeconds(20)
                }
            };

            try
            {
                _logger.Info($"Connecting to WebSocket server: {_serverUri}");
                await socket.ConnectAsync(_serverUri, cancellationToken);
                _socket = socket;
                _logger.Info("WebSocket connected.");
                return;
            }
            catch (OperationCanceledException)
            {
                socket.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                socket.Dispose();
                _logger.Warn($"WebSocket connect failed: {ex.Message}");
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }

    private async Task DisposeSocketAsync()
    {
        if (_socket is null)
        {
            return;
        }

        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Stopping", CancellationToken.None);
            }
        }
        catch
        {
            // Ignore cleanup failures.
        }
        finally
        {
            _socket.Dispose();
            _socket = null;
        }
    }
}
