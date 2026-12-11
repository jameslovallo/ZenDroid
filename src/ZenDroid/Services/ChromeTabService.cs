using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace ZenDroid.Services;

public sealed record ChromeTab(
    string TargetId,
    string Title,
    string Url,
    string? FaviconUrl,
    bool? IsActive = null,
    int? TabStripIndex = null);

/// <summary>Reads open Chrome tabs through the Android Chrome DevTools endpoint forwarded by ADB.</summary>
public sealed class ChromeTabService
{
    private const string RemoteSocket = "localabstract:chrome_devtools_remote";
    public const string ChromePackage = "com.android.chrome";
    private readonly string? _adbPath;
    private readonly object _connectionLock = new();
    private ChromeDevToolsConnection? _activeConnection;
    private string? _activeSerial;

    public ChromeTabService(string? adbPath) => _adbPath = adbPath;

    /// <summary>Publishes an initial snapshot and subsequent Chrome target changes until canceled.</summary>
    public async Task WatchAsync(string serial, Action<IReadOnlyList<ChromeTab>> tabsChanged, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentNullException.ThrowIfNull(tabsChanged);
        var adb = _adbPath ?? throw new InvalidOperationException("adb was not found on PATH (or next to scrcpy).");

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await WatchConnectionAsync(adb, serial, tabsChanged, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // Chrome may not be running yet; retry only after a connection fails.
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    /// <summary>Opens Chrome if needed, then activates the selected target in its current browser session.</summary>
    public async Task OpenTabAsync(string serial, ChromeTab tab, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentNullException.ThrowIfNull(tab);
        var adb = _adbPath ?? throw new InvalidOperationException("adb was not found on PATH (or next to scrcpy).");

        var launch = await ProcessRunner.RunAsync(adb,
            (string[])["-s", serial, "shell", "monkey", "-p", ChromePackage, "1"], cancellationToken).ConfigureAwait(false);
        if (launch.ExitCode != 0)
            throw new InvalidOperationException($"Could not open Chrome: {launch.Combined.Trim()}");

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ChromeDevToolsConnection? connection;
            lock (_connectionLock)
                connection = _activeSerial == serial ? _activeConnection : null;

            if (connection is not null)
            {
                await connection.SendCommandAsync("Target.activateTarget", new { targetId = tab.TargetId }, cancellationToken).ConfigureAwait(false);
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Chrome's ADB debugging connection is not available. Make sure Chrome is open and try again.");
    }

    internal static IReadOnlyList<ChromeTab> ParseTabs(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Chrome returned an invalid tab list.");

        var tabs = new List<ChromeTab>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || GetString(item, "type") != "page") continue;
            var targetId = GetString(item, "id");
            var url = GetString(item, "url");
            if (string.IsNullOrWhiteSpace(targetId) || url is null) continue;
            var title = GetString(item, "title");
            var favicon = GetString(item, "faviconUrl");
            tabs.Add(new ChromeTab(targetId, string.IsNullOrWhiteSpace(title) ? url : title, url, favicon));
        }

        return tabs;
    }

    internal static int ParseForwardedPort(string output)
    {
        var portText = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            throw new InvalidDataException("ADB did not return a valid local port for Chrome's debugging socket.");
        return port;
    }

    private async Task WatchConnectionAsync(
        string adb,
        string serial,
        Action<IReadOnlyList<ChromeTab>> tabsChanged,
        CancellationToken cancellationToken)
    {
        var forward = await ProcessRunner.RunAsync(adb,
            (string[])["-s", serial, "forward", "tcp:0", RemoteSocket], cancellationToken).ConfigureAwait(false);
        if (forward.ExitCode != 0)
            throw new InvalidOperationException($"Could not forward Chrome's debugging socket: {forward.Combined.Trim()}");

        var port = ParseForwardedPort(forward.StandardOutput);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
            var version = await http.GetStringAsync("json/version", cancellationToken).ConfigureAwait(false);
            var supportsActiveTabMetadata = SupportsActiveTabMetadata(version);
            var socketUri = GetBrowserWebSocketUri(version, port);
            var socket = new ClientWebSocket();
            try
            {
                await socket.ConnectAsync(socketUri, cancellationToken).ConfigureAwait(false);
                using var connection = new ChromeDevToolsConnection(socket);
                lock (_connectionLock)
                {
                    _activeSerial = serial;
                    _activeConnection = connection;
                }

                using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
                {
                    FullMode = BoundedChannelFullMode.DropWrite,
                    SingleReader = true,
                    SingleWriter = false,
                });
                connection.TargetChanged += () => requests.Writer.TryWrite(true);
                var receiveTask = connection.ReceiveLoopAsync(connectionCts.Token);
                var refreshTask = RefreshTabsLoopAsync(http, connection, requests.Reader, tabsChanged, supportsActiveTabMetadata, connectionCts.Token);
                var activeTabPollTask = supportsActiveTabMetadata
                    ? QueuePeriodicRefreshesAsync(requests.Writer, connectionCts.Token)
                    : Task.CompletedTask;

                try
                {
                    await connection.SendCommandAsync("Target.setDiscoverTargets", new { discover = true }, cancellationToken).ConfigureAwait(false);
                    requests.Writer.TryWrite(true);
                    await receiveTask.ConfigureAwait(false);
                }
                finally
                {
                    requests.Writer.TryComplete();
                    connectionCts.Cancel();
                    connection.Dispose();
                    lock (_connectionLock)
                    {
                        if (ReferenceEquals(_activeConnection, connection))
                        {
                            _activeConnection = null;
                            _activeSerial = null;
                        }
                    }
                    await IgnoreFailureAsync(receiveTask).ConfigureAwait(false);
                    await IgnoreFailureAsync(refreshTask).ConfigureAwait(false);
                    await IgnoreFailureAsync(activeTabPollTask).ConfigureAwait(false);
                }
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        finally
        {
            try
            {
                await ProcessRunner.RunAsync(adb,
                    (string[])["-s", serial, "forward", "--remove", $"tcp:{port}"], CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The device or ADB server may already have disconnected.
            }
        }
    }

    private static async Task RefreshTabsLoopAsync(
        HttpClient http,
        ChromeDevToolsConnection connection,
        ChannelReader<bool> requests,
        Action<IReadOnlyList<ChromeTab>> tabsChanged,
        bool supportsActiveTabMetadata,
        CancellationToken cancellationToken)
    {
        await foreach (var _ in requests.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var json = await http.GetStringAsync("json/list", cancellationToken).ConfigureAwait(false);
                var tabs = ParseTabs(json);
                if (supportsActiveTabMetadata)
                {
                    try
                    {
                        var targets = await connection.SendCommandAsync("Target.getTargets", new { }, cancellationToken).ConfigureAwait(false);
                        var tabTargets = ParseTargetTabs(targets.GetRawText(), tabs);
                        if (tabTargets.Count > 0) tabs = tabTargets;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception)
                    {
                        // Keep the page targets when this Chrome build does not expose tab targets.
                    }
                }

                tabsChanged(tabs);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // A transient HTTP/JSON failure is retried when Chrome next changes a target.
            }
        }
    }

    private static async Task QueuePeriodicRefreshesAsync(ChannelWriter<bool> requests, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            requests.TryWrite(true);
    }

    internal static IReadOnlyList<ChromeTab> ParseTargetTabs(string json, IReadOnlyList<ChromeTab> pageTabs)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("targetInfos", out var targets) || targets.ValueKind != JsonValueKind.Array)
            return [];

        var tabs = new List<ChromeTab>();
        foreach (var target in targets.EnumerateArray())
        {
            if (target.ValueKind != JsonValueKind.Object || GetString(target, "type") != "tab") continue;
            var targetId = GetString(target, "targetId");
            var url = GetString(target, "url");
            if (string.IsNullOrWhiteSpace(targetId) || url is null) continue;

            var title = GetString(target, "title");
            if (string.IsNullOrWhiteSpace(title)) title = url;
            var matchingPage = pageTabs.FirstOrDefault(page => page.Url == url && page.Title == title);
            var embedderData = target.TryGetProperty("embedderData", out var data) && data.ValueKind == JsonValueKind.Object
                ? data
                : default;
            bool? isActive = embedderData.ValueKind == JsonValueKind.Object &&
                             embedderData.TryGetProperty("tabActive", out var active) &&
                             active.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? active.GetBoolean()
                : null;
            int? tabStripIndex = embedderData.ValueKind == JsonValueKind.Object &&
                                 embedderData.TryGetProperty("tabStripIndex", out var index) && index.TryGetInt32(out var value)
                ? value
                : null;

            tabs.Add(new ChromeTab(targetId, title, url, matchingPage?.FaviconUrl, isActive, tabStripIndex));
        }

        return tabs.OrderBy(tab => tab.TabStripIndex ?? int.MaxValue).ToArray();
    }

    internal static bool SupportsActiveTabMetadata(string versionJson)
    {
        using var document = JsonDocument.Parse(versionJson);
        var browser = GetString(document.RootElement, "Browser");
        var versionText = browser?.Split('/').LastOrDefault()?.Split(' ').FirstOrDefault();
        return Version.TryParse(versionText, out var version) && version.Major >= 150;
    }

    internal static Uri GetBrowserWebSocketUri(string versionJson, int forwardedPort)
    {
        using var document = JsonDocument.Parse(versionJson);
        var address = GetString(document.RootElement, "webSocketDebuggerUrl");
        if (address is null || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "ws")
            throw new InvalidDataException("Chrome did not provide a valid DevTools WebSocket address.");
        return new UriBuilder(uri) { Host = "127.0.0.1", Port = forwardedPort }.Uri;
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static async Task IgnoreFailureAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception) { }
    }

    private sealed class ChromeDevToolsConnection : IDisposable
    {
        private readonly ClientWebSocket _socket;
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private int _nextId;
        private int _disposed;

        public ChromeDevToolsConnection(ClientWebSocket socket) => _socket = socket;

        public event Action? TargetChanged;

        public async Task<JsonElement> SendCommandAsync(string method, object parameters, CancellationToken cancellationToken)
        {
            var id = Interlocked.Increment(ref _nextId);
            var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = completion;
            try
            {
                var message = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters });
                await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await _socket.SendAsync(message.AsMemory(), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _sendLock.Release();
                }

                var response = await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
                if (response.TryGetProperty("error", out var error))
                    throw new InvalidOperationException($"Chrome DevTools command failed: {GetString(error, "message") ?? error.ToString()}");
                return response;
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        public async Task ReceiveLoopAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var result = await _socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    if (result.MessageType != WebSocketMessageType.Text) continue;

                    message.Write(buffer, 0, result.Count);
                    if (message.Length > 1024 * 1024) throw new InvalidDataException("Chrome DevTools sent an oversized message.");
                    if (!result.EndOfMessage) continue;

                    using var document = JsonDocument.Parse(message.ToArray());
                    var root = document.RootElement;
                    if (root.TryGetProperty("id", out var idElement) && idElement.TryGetInt32(out var id))
                    {
                        if (_pending.TryGetValue(id, out var completion)) completion.TrySetResult(root.Clone());
                    }
                    else if (GetString(root, "method") is { } method && method.StartsWith("Target.target", StringComparison.Ordinal))
                    {
                        TargetChanged?.Invoke();
                    }
                    message.SetLength(0);
                }
            }
            finally
            {
                foreach (var completion in _pending.Values)
                    completion.TrySetException(new WebSocketException("Chrome's DevTools connection was closed."));
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _socket.Abort();
            _socket.Dispose();
            _sendLock.Dispose();
        }
    }
}