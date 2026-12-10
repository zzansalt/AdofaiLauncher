using System.Diagnostics;
using System.Runtime.InteropServices;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;

namespace AdofaiLauncher.Core.Services;

public sealed class GameProcessService
{
    private readonly GamePathService _gamePathService;
    private readonly FileLogger _logger;
    private Process? _trackedProcess;
    private readonly Lock _lock = new();

    public GameProcessService(GamePathService gamePathService, FileLogger logger)
    {
        _gamePathService = gamePathService;
        _logger = logger;
    }

    public event Action<bool>? RunningStateChanged;

    public bool IsGameRunning
    {
        get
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
                    catch
                    {
                        _trackedProcess = null;
                    }
                }
            }

            return HasExternalGameProcess();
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
            process.Exited += (_, _) =>
            {
                int? code = null;
                try { code = process.ExitCode; } catch { }
                _logger.Info("GameProcess", CoreStrings.T($"Game exited (ExitCode={code?.ToString() ?? "unknown"}).", $"게임 종료됨 (ExitCode={code?.ToString() ?? "unknown"})."));
                lock (_lock)
                {
                    if (ReferenceEquals(_trackedProcess, process))
                        _trackedProcess = null;
                }
                RunningStateChanged?.Invoke(false);
            };

            lock (_lock)
            {
                _trackedProcess = process;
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

    public async Task<OperationResult> StopGameAsync(TimeSpan? gracefulTimeout = null)
    {
        var timeout = gracefulTimeout ?? TimeSpan.FromSeconds(5);
        var targets = new List<Process>();

        lock (_lock)
        {
            if (_trackedProcess is not null && !_trackedProcess.HasExited)
                targets.Add(_trackedProcess);
        }

        foreach (var proc in GetExternalGameProcesses())
        {
            if (targets.All(t => t.Id != proc.Id))
                targets.Add(proc);
        }

        if (targets.Count == 0)
            return OperationResult.Ok(CoreStrings.T("No running game found.", "실행 중인 게임이 없습니다."));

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

            _logger.Info("GameProcess", CoreStrings.T("Stopped running game.", "실행 중인 게임을 종료했습니다."));
            RunningStateChanged?.Invoke(false);
            return OperationResult.Ok(CoreStrings.T("Stopped ADOFAI.", "게임을 종료했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("GameProcess", CoreStrings.T("Failed to stop game", "게임 종료 중 오류 발생"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to stop game.", "게임 종료에 실패했습니다."), ex.Message);
        }
    }

    public void BringGameWindowToFront()
    {
        if (!OperatingSystem.IsWindows())
            return;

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
                var external = GetExternalGameProcesses();
                target = external.FirstOrDefault(p => p.MainWindowHandle != nint.Zero);
                foreach (var p in external)
                {
                    if (!ReferenceEquals(p, target))
                        p.Dispose();
                }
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
    }

    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    private static bool HasExternalGameProcess() => GetExternalGameProcesses().Count > 0;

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
