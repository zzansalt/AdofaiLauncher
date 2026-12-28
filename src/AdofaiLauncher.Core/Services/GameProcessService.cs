using System.Diagnostics;
using System.Runtime.InteropServices;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;

namespace AdofaiLauncher.Core.Services;

public sealed class GameProcessService : IDisposable
{
    private readonly GamePathService _gamePathService;
    private readonly FileLogger _logger;
    private readonly Func<bool>? _externalRunningProbe;
    private readonly CancellationTokenSource _monitorCts = new();
    private readonly Lock _lock = new();
    private Process? _trackedProcess;
    private bool _lastKnownRunning;
    private bool _disposed;

    public GameProcessService(
        GamePathService gamePathService,
        FileLogger logger,
        Func<bool>? externalRunningProbe = null,
        TimeSpan? pollInterval = null)
    {
        _gamePathService = gamePathService;
        _logger = logger;
        _externalRunningProbe = externalRunningProbe;
        _lastKnownRunning = ProbeIsRunningCore();

        var interval = pollInterval ?? TimeSpan.FromMilliseconds(1200);
        if (interval > TimeSpan.Zero)
            _ = MonitorRunningStateLoopAsync(interval, _monitorCts.Token);
    }

    public event Action<bool>? RunningStateChanged;

    public bool IsGameRunning
    {
        get
        {
            var running = ProbeIsRunningCore();
            UpdateRunningState(running);
            return running;
        }
    }

    public bool RefreshRunningState() => IsGameRunning;

    private bool ProbeIsRunningCore()
    {
        lock (_lock)
        {
            if (_trackedProcess is not null)
            {
                try
                {
                    if (!_trackedProcess.HasExited)
                        return true;
                }
                catch { }

                try { _trackedProcess.Dispose(); } catch { }
                _trackedProcess = null;
            }
        }

        return _externalRunningProbe?.Invoke() ?? HasExternalGameProcess();
    }

    private void UpdateRunningState(bool currentRunning, string? logReason = null)
    {
        bool changed;
        lock (_lock)
        {
            if (_disposed || _lastKnownRunning == currentRunning)
                return;

            _lastKnownRunning = currentRunning;
            changed = true;
        }

        if (changed)
        {
            if (!string.IsNullOrWhiteSpace(logReason))
                _logger.Info("GameProcess", logReason);

            RunningStateChanged?.Invoke(currentRunning);
        }
    }

    private async Task MonitorRunningStateLoopAsync(TimeSpan interval, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(ct))
            {
                var running = ProbeIsRunningCore();
                var wasRunning = _lastKnownRunning;
                if (running != wasRunning)
                {
                    var msg = running
                        ? CoreStrings.T("Detected running ADOFAI process.", "외부에서 실행된 얼불춤 프로세스를 감지했습니다.")
                        : CoreStrings.T("Detected ADOFAI process exit.", "얼불춤 프로세스 종료를 감지했습니다.");
                    UpdateRunningState(running, msg);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on launcher shutdown.
        }
    }

    public OperationResult LaunchGame(
        string gamePath,
        string? arguments = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null)
    {
        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.ExecutablePath is null)
        {
            _logger.Warn("GameProcess", CoreStrings.T($"Launch failed (invalid path): {validation.Message}", $"게임 실행 실패(경로 오류): {validation.Message}"));
            return OperationResult.Fail(validation.Message);
        }

        if (IsGameRunning)
        {
            _logger.Warn("GameProcess", CoreStrings.T("Game is already running.", "이미 게임이 실행 중입니다."));
            return OperationResult.Fail(CoreStrings.T("Game is already running.", "게임이 이미 실행 중입니다."));
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = validation.ExecutablePath,
                Arguments = arguments ?? string.Empty,
                WorkingDirectory = validation.NormalizedPath,
                UseShellExecute = false
            };

            if (environmentVariables is not null)
            {
                foreach (var (key, value) in environmentVariables)
                    startInfo.Environment[key] = value;
            }

            var process = Process.Start(startInfo);
            if (process is null)
                return OperationResult.Fail(CoreStrings.T("Failed to start game process.", "게임 프로세스를 시작하지 못했습니다."));

            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => _ = HandleTrackedProcessExitedAsync(process);

            lock (_lock)
            {
                _trackedProcess?.Dispose();
                _trackedProcess = process;
                _lastKnownRunning = true;
            }

            _logger.Info("GameProcess", CoreStrings.T($"Launched game: {validation.ExecutablePath}", $"게임 실행됨: {validation.ExecutablePath}"));
            RunningStateChanged?.Invoke(true);
            return OperationResult.Ok(CoreStrings.T("Launched ADOFAI.", "얼불춤을 실행했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("GameProcess", CoreStrings.T("Failed to launch game", "게임 실행 중 오류 발생"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to launch game.", "게임 실행 중 오류가 발생했습니다."), ex.Message);
        }
    }

    private async Task HandleTrackedProcessExitedAsync(Process exitedProcess)
    {
        int? code = null;
        try { code = exitedProcess.ExitCode; } catch { }

        lock (_lock)
        {
            if (ReferenceEquals(_trackedProcess, exitedProcess))
                _trackedProcess = null;
        }

        try { exitedProcess.Dispose(); } catch { }

        // Steam may restart ADOFAI in a new child process right after the initial stub exits;
        // wait briefly and check whether any ADOFAI process is still alive before marking idle.
        try
        {
            await Task.Delay(600, _monitorCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ProbeIsRunningCore())
        {
            UpdateRunningState(
                false,
                CoreStrings.T($"Game exited (ExitCode={code?.ToString() ?? "unknown"}).", $"게임 종료됨 (ExitCode={code?.ToString() ?? "unknown"})."));
        }
    }

    public async Task<OperationResult> StopGameAsync(TimeSpan? gracefulTimeout = null)
    {
        var timeout = gracefulTimeout ?? TimeSpan.FromSeconds(5);
        var targets = new List<Process>();
        Process? tracked = null;

        lock (_lock)
        {
            if (_trackedProcess is not null && !SafeHasExited(_trackedProcess))
            {
                tracked = _trackedProcess;
                targets.Add(_trackedProcess);
            }
        }

        var external = GetExternalGameProcesses();
        foreach (var proc in external)
        {
            if (targets.All(t => t.Id != proc.Id))
                targets.Add(proc);
            else
                proc.Dispose();
        }

        if (targets.Count == 0)
        {
            UpdateRunningState(false);
            return OperationResult.Ok(CoreStrings.T("No running game found.", "실행 중인 게임이 없습니다."));
        }

        try
        {
            foreach (var proc in targets)
            {
                try
                {
                    if (!proc.HasExited)
                        proc.CloseMainWindow();
                }
                catch { }
            }

            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline && targets.Any(p => !SafeHasExited(p)))
                await Task.Delay(150);

            foreach (var proc in targets)
            {
                if (!SafeHasExited(proc))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }
            }

            lock (_lock)
            {
                _trackedProcess = null;
            }

            UpdateRunningState(false, CoreStrings.T("Stopped running game.", "실행 중인 게임을 종료했습니다."));
            return OperationResult.Ok(CoreStrings.T("Stopped ADOFAI.", "게임을 종료했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("GameProcess", CoreStrings.T("Failed to stop game", "게임 종료 중 오류 발생"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to stop game.", "게임 종료에 실패했습니다."), ex.Message);
        }
        finally
        {
            foreach (var proc in targets)
            {
                try { proc.Dispose(); } catch { }
            }

            if (tracked is not null)
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_trackedProcess, tracked))
                        _trackedProcess = null;
                }
            }
        }
    }

    public void BringGameWindowToFront()
    {
        if (!OperatingSystem.IsWindows())
            return;

        List<Process>? external = null;
        try
        {
            Process? target = null;
            lock (_lock)
            {
                if (_trackedProcess is not null && !SafeHasExited(_trackedProcess))
                    target = _trackedProcess;
            }

            if (target is null)
            {
                external = GetExternalGameProcesses();
                target = external.FirstOrDefault(p => p.MainWindowHandle != nint.Zero);
            }

            if (target is not null && target.MainWindowHandle != nint.Zero)
            {
                if (IsIconic(target.MainWindowHandle))
                    ShowWindow(target.MainWindowHandle, SwRestore);
                SetForegroundWindow(target.MainWindowHandle);
            }
        }
        catch
        {
            // Foreground activation is best-effort on Windows.
        }
        finally
        {
            if (external is not null)
            {
                foreach (var p in external)
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        try { _monitorCts.Cancel(); } catch { }
        _monitorCts.Dispose();

        lock (_lock)
        {
            try { _trackedProcess?.Dispose(); } catch { }
            _trackedProcess = null;
        }
    }

    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    private static bool HasExternalGameProcess()
    {
        var list = GetExternalGameProcesses();
        var anyAlive = false;
        foreach (var proc in list)
        {
            if (!anyAlive && !SafeHasExited(proc))
                anyAlive = true;
            try { proc.Dispose(); } catch { }
        }

        return anyAlive;
    }

    private static List<Process> GetExternalGameProcesses()
    {
        var list = new List<Process>();
        try
        {
            list.AddRange(Process.GetProcessesByName("A Dance of Fire and Ice"));
            list.AddRange(Process.GetProcessesByName("ADOFAI"));
        }
        catch
        {
            // Process enumeration can fail in restricted environments.
        }

        return list;
    }

    private static bool SafeHasExited(Process process)
    {
        try { return process.HasExited; }
        catch { return true; }
    }
}
