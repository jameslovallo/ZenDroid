using System.Collections.Concurrent;
using System.Diagnostics;
using ScrcpyLauncher.Interop;

namespace ScrcpyLauncher.Services;

/// <summary>
/// Input-only scrcpy session (<c>--no-video --no-audio -KMG</c>). Its window exists only to receive
/// input and is embedded in the sidebar, so scrcpy's uhid mouse capture works as usual.
/// </summary>
public sealed class ScrcpyControlSession(string serial)
{
    private const int MaxLogLines = 50;
    private const int OffScreen = -20000;

    private readonly ConcurrentQueue<string> _log = new();
    private Process? _process;

    public event EventHandler? Exited;

    public string Serial { get; } = serial;
    public string WindowTitle { get; } = $"ScrcpyControl-{Guid.NewGuid():N}";
    public IntPtr WindowHandle { get; private set; }

    public bool IsRunning => _process is { HasExited: false };
    public bool IsEmbedded => WindowHandle != IntPtr.Zero;
    public int? ExitCode => _process is { HasExited: true } process ? process.ExitCode : null;
    public string RecentLog => string.Join(Environment.NewLine, _log);

    public string[] BuildArguments() =>
    [
        $"--serial={Serial}",
        // No video: the window is only an input surface.
        "--no-video",
        "--no-audio",
        // Keyboard, mouse and gamepad as simulated physical (UHID) devices.
        "-K",
        "-M",
        "-G",
        $"--window-title={WindowTitle}",
        // Start off-screen so the window doesn't flash before it is embedded.
        $"--window-x={OffScreen}",
        $"--window-y={OffScreen}",
    ];

    public void Start(string scrcpyPath)
    {
        if (_process is not null) throw new InvalidOperationException("The control session has already been started.");

        var psi = new ProcessStartInfo(scrcpyPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in BuildArguments()) psi.ArgumentList.Add(arg);

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => AppendLog(e.Data);
        process.ErrorDataReceived += (_, e) => AppendLog(e.Data);
        process.Exited += (_, _) => Exited?.Invoke(this, EventArgs.Empty);
        _process = process;

        var started = false;
        try
        {
            if (!process.Start()) throw new InvalidOperationException("Failed to start the scrcpy control session.");
            started = true;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch
        {
            if (started && !process.HasExited)
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
            }
            _process = null;
            process.Dispose();
            throw;
        }
    }

    /// <summary>Waits for scrcpy to create its window. Returns <see cref="IntPtr.Zero"/> on timeout or exit.</summary>
    public async Task<IntPtr> WaitForWindowAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && IsRunning)
        {
            var hwnd = await Task.Run(() => NativeMethods.FindTopLevelWindowByTitle(WindowTitle));
            if (hwnd != IntPtr.Zero) return hwnd;
            await Task.Delay(150);
        }
        return IntPtr.Zero;
    }

    public void MarkEmbedded(IntPtr hwnd) => WindowHandle = hwnd;

    /// <summary>Asks scrcpy to close gracefully, then kills it if needed.</summary>
    public async Task CloseAsync(TimeSpan gracePeriod)
    {
        var process = _process;
        if (process is null) return;

        if (!process.HasExited)
        {
            if (WindowHandle != IntPtr.Zero && NativeMethods.IsWindow(WindowHandle))
            {
                NativeMethods.PostMessage(WindowHandle, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            using var cts = new CancellationTokenSource(gracePeriod);
            try { await process.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { }
        }

        try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
        process.Dispose();
        if (ReferenceEquals(_process, process)) _process = null;
    }

    private void AppendLog(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        _log.Enqueue(line);
        while (_log.Count > MaxLogLines && _log.TryDequeue(out _)) { }
    }
}
