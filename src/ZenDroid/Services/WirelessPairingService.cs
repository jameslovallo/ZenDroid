using System.Net;
using System.Net.Sockets;
using Makaretu.Dns;
using QRCoder;

namespace ZenDroid.Services;

/// <summary>Result of a successful QR-code wireless-debugging pairing.</summary>
public sealed record WirelessPairingResult(
    IPEndPoint PairingEndPoint,
    IPEndPoint? ConnectEndPoint,
    string PairOutput,
    string ConnectOutput);

/// <summary>
/// Pairs a phone or tablet over wireless debugging using the same flow as Android Studio:
/// show a QR code with a random service name and password, wait for the device to advertise
/// <c>_adb-tls-pairing._tcp</c> under that name, run <c>adb pair</c>, then find its
/// <c>_adb-tls-connect._tcp</c> port and run <c>adb connect</c>.
/// </summary>
public sealed class WirelessPairingService : IDisposable
{
    private const string PairingServiceType = "_adb-tls-pairing._tcp";
    private const string ConnectServiceType = "_adb-tls-connect._tcp";

    private readonly MulticastService _mdns;
    private readonly ServiceDiscovery _discovery;
    private readonly HashSet<IPAddress> _localAddresses;
    private readonly object _gate = new();
    private readonly List<ResolvedService> _services = [];
    private readonly Dictionary<string, IPAddress> _hostAddresses = new(StringComparer.OrdinalIgnoreCase);

    private TaskCompletionSource<IPEndPoint>? _pairingTcs;
    private TaskCompletionSource<IPEndPoint>? _connectTcs;
    private IPAddress? _connectAddress;
    private bool _disposed;

    public WirelessPairingService()
    {
        _mdns = new MulticastService();
        _discovery = new ServiceDiscovery(_mdns);
        _localAddresses = MulticastService.GetIPAddresses().ToHashSet();
        _mdns.AnswerReceived += OnAnswerReceived;
        _discovery.ServiceInstanceDiscovered += OnServiceInstanceDiscovered;
        _mdns.Start();
    }

    /// <summary>Random mDNS instance name encoded in the QR code.</summary>
    public string ServiceName { get; } = $"zendroid-{RandomNumber(6)}";

    /// <summary>Random pairing password encoded in the QR code.</summary>
    public string Password { get; } = RandomNumber(8);

    /// <summary>The payload Android's "Pair device with QR code" screen expects.</summary>
    public string QrPayload => $"WIFI:T:ADB;S:{ServiceName};P:{Password};;";

    /// <summary>Renders the pairing QR code as a PNG.</summary>
    public byte[] CreateQrPng()
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(QrPayload, QRCodeGenerator.ECCLevel.Q);
        return new PngByteQRCode(data).GetGraphic(6);
    }

    /// <summary>
    /// Waits for the device to scan the QR code and advertise its pairing port, runs
    /// <c>adb pair</c>, then discovers its wireless debugging port and runs <c>adb connect</c>.
    /// </summary>
    public async Task<WirelessPairingResult> PairAndConnectAsync(
        string adbPath,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report("Waiting for your phone to scan the code…");
        var pairing = await WaitForPairingAsync(TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);

        progress?.Report($"Found your phone at {pairing.Address}. Pairing…");
        var pairResult = await ProcessRunner.RunAsync(
            adbPath, (string[])["pair", FormatEndPoint(pairing), Password], cancellationToken).ConfigureAwait(false);
        var pairOutput = pairResult.Combined.Trim();
        if (pairResult.ExitCode != 0 || !pairOutput.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(DescribeFailure("Pairing failed", pairOutput, pairResult.ExitCode));
        }

        progress?.Report("Paired. Finding the wireless debugging port…");
        IPEndPoint? connect = null;
        try
        {
            connect = await WaitForConnectAsync(pairing.Address, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Some devices stop announcing the connect service after pairing; ask adb's mDNS cache.
            connect = await FindConnectEndPointAsync(adbPath, pairing.Address, cancellationToken).ConfigureAwait(false);
        }

        if (connect is null)
        {
            return new WirelessPairingResult(pairing, null, pairOutput, string.Empty);
        }

        progress?.Report($"Connecting to {connect}…");
        var connectResult = await ProcessRunner.RunAsync(
            adbPath, (string[])["connect", FormatEndPoint(connect)], cancellationToken).ConfigureAwait(false);
        var connectOutput = connectResult.Combined.Trim();
        if (!connectOutput.Contains("connected", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(DescribeFailure("Connection failed", connectOutput, connectResult.ExitCode));
        }

        progress?.Report("Connected.");
        return new WirelessPairingResult(pairing, connect, pairOutput, connectOutput);
    }

    private async Task<IPEndPoint> WaitForPairingAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _pairingTcs = tcs;
            ResolvePendingLocked();
        }

        try
        {
            return await WaitForServiceAsync(tcs.Task, PairingServiceType, timeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pairingTcs, tcs)) _pairingTcs = null;
            }
        }
    }

    private async Task<IPEndPoint> WaitForConnectAsync(IPAddress address, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _connectAddress = address;
            _connectTcs = tcs;
            ResolvePendingLocked();
        }

        try
        {
            return await WaitForServiceAsync(tcs.Task, ConnectServiceType, timeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_connectTcs, tcs)) _connectTcs = null;
                _connectAddress = null;
            }
        }
    }

    /// <summary>Queries the service type until the completion source resolves, re-querying every second.</summary>
    private async Task<IPEndPoint> WaitForServiceAsync(
        Task<IPEndPoint> result,
        string serviceType,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            while (true)
            {
                _discovery.QueryServiceInstances(serviceType);
                var delay = Task.Delay(TimeSpan.FromSeconds(1), timeoutCts.Token);
                var completed = await Task.WhenAny(result, delay).ConfigureAwait(false);
                if (ReferenceEquals(completed, result)) return await result.ConfigureAwait(false);
                await delay.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No device was found for {serviceType}.");
        }
    }

    private void OnServiceInstanceDiscovered(object? sender, ServiceInstanceDiscoveryEventArgs e)
    {
        var name = e.ServiceInstanceName.ToString();
        var isPairing = IsPairingInstance(name);
        var isConnect = IsConnectInstance(name);
        if (!isPairing && !isConnect) return;

        lock (_gate)
        {
            if (isPairing ? _pairingTcs is null : _connectTcs is null) return;
        }

        _mdns.SendQuery(e.ServiceInstanceName, type: DnsType.SRV);
    }

    private void OnAnswerReceived(object? sender, MessageEventArgs e)
    {
        var records = e.Message.Answers.Concat(e.Message.AdditionalRecords).ToList();

        lock (_gate)
        {
            var changed = false;
            foreach (var srv in records.OfType<SRVRecord>())
            {
                if (srv.Port == 0) continue;

                var name = Normalize(srv.Name);
                var isPairing = IsPairingInstance(name);
                var isConnect = IsConnectInstance(name);
                if (!isPairing && !isConnect) continue;

                _services.RemoveAll(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                _services.Add(new ResolvedService(name, Normalize(srv.Target), srv.Port, isPairing));
                changed = true;
            }

            foreach (var address in records.OfType<AddressRecord>())
            {
                _hostAddresses[Normalize(address.Name)] = address.Address;
                changed = true;
            }

            if (changed) ResolvePendingLocked();
        }

        // The SRV answer may not carry the A/AAAA records; ask for them explicitly.
        foreach (var srv in records.OfType<SRVRecord>())
        {
            var name = Normalize(srv.Name);
            if (!IsPairingInstance(name) && !IsConnectInstance(name)) continue;
            _mdns.SendQuery(srv.Target, type: DnsType.A);
            _mdns.SendQuery(srv.Target, type: DnsType.AAAA);
        }
    }

    private void ResolvePendingLocked()
    {
        foreach (var service in _services)
        {
            if (!_hostAddresses.TryGetValue(service.Target, out var address)) continue;
            if (address.AddressFamily != AddressFamily.InterNetwork) continue;
            if (_localAddresses.Contains(address)) continue;

            if (service.IsPairing)
            {
                if (_pairingTcs is { Task.IsCompleted: false } pairing)
                {
                    pairing.TrySetResult(new IPEndPoint(address, service.Port));
                }
            }
            else if (_connectTcs is { Task.IsCompleted: false } connect &&
                     _connectAddress is { } wanted && wanted.Equals(address))
            {
                connect.TrySetResult(new IPEndPoint(address, service.Port));
            }
        }
    }

    private static async Task<IPEndPoint?> FindConnectEndPointAsync(
        string adbPath,
        IPAddress address,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var result = await ProcessRunner.RunAsync(adbPath, (string[])["mdns", "services"], cancellationToken).ConfigureAwait(false);
            foreach (var raw in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!raw.Contains(ConnectServiceType, StringComparison.OrdinalIgnoreCase)) continue;
                var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || !IPEndPoint.TryParse(parts[^1], out var endpoint)) continue;
                if (endpoint.Address.Equals(address)) return endpoint;
            }

            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private bool IsPairingInstance(string name) =>
        name.Contains(PairingServiceType, StringComparison.OrdinalIgnoreCase) &&
        name.Contains(ServiceName, StringComparison.OrdinalIgnoreCase);

    private static bool IsConnectInstance(string name) =>
        name.Contains(ConnectServiceType, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(DomainName name) => name.ToString().TrimEnd('.');

    private static string FormatEndPoint(IPEndPoint endpoint) =>
        endpoint.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{endpoint.Address}]:{endpoint.Port}"
            : $"{endpoint.Address}:{endpoint.Port}";

    private static string DescribeFailure(string prefix, string output, int exitCode) =>
        output.Length == 0
            ? $"{prefix} (adb exited with code {exitCode})."
            : $"{prefix}: {string.Join(" ", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3))}";

    private static string RandomNumber(int digits)
    {
        var chars = new char[digits];
        for (var i = 0; i < digits; i++) chars[i] = (char)('0' + Random.Shared.Next(10));
        return new string(chars);
    }

    private sealed record ResolvedService(string Name, string Target, ushort Port, bool IsPairing);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _mdns.AnswerReceived -= OnAnswerReceived;
        _discovery.ServiceInstanceDiscovered -= OnServiceInstanceDiscovered;

        lock (_gate)
        {
            _pairingTcs?.TrySetCanceled();
            _connectTcs?.TrySetCanceled();
        }

        try { _discovery.Dispose(); } catch (Exception) { /* best effort */ }
        try { _mdns.Stop(); } catch (Exception) { /* best effort */ }
        try { _mdns.Dispose(); } catch (Exception) { /* best effort */ }
    }
}
