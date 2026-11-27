using System.Diagnostics;
using System.Text;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Services;

public sealed class DevEnvironmentService
{
    private readonly GamePathService _gamePathService;
    private readonly GameProcessService _gameProcessService;
    private readonly FileLogger _logger;

    public DevEnvironmentService(GamePathService gamePathService, GameProcessService gameProcessService, FileLogger logger)
    {
        _gamePathService = gamePathService;
        _gameProcessService = gameProcessService;
        _logger = logger;
    }

    public OperationResult LaunchDevGame(string gamePath, DevEnvironmentConfig config)
    {
        _logger.Info("DevEnv", CoreStrings.T($"Dev game launch requested (Args: '{config.LaunchArguments}')", $"개발용 게임 실행 요청 (Args: '{config.LaunchArguments}')"));
        return _gameProcessService.LaunchGame(gamePath, config.LaunchArguments);
    }

    public async Task<BuildRunResult> BuildAndRestartAsync(
        string gamePath,
        DevEnvironmentConfig config,
        IProgress<string>? outputProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.ProjectPath) || !Directory.Exists(config.ProjectPath))
        {
            var msg = CoreStrings.T("A valid development project path is not configured.", "유효한 개발 프로젝트 경로가 지정되지 않았습니다.");
            _logger.Warn("DevEnv", msg);
            return new BuildRunResult(false, -1, string.Empty, msg);
        }

        if (string.IsNullOrWhiteSpace(config.BuildCommand))
        {
            var msg = CoreStrings.T("Build command is empty.", "실행할 빌드 명령이 비어 있습니다.");
            _logger.Warn("DevEnv", msg);
            return new BuildRunResult(false, -1, string.Empty, msg);
        }

        var outputBuilder = new StringBuilder();
        _logger.Info("DevEnv", CoreStrings.T($"Starting build: '{config.BuildCommand}' (Working dir: {config.ProjectPath})", $"빌드 시작: '{config.BuildCommand}' (작업 폴더: {config.ProjectPath})"));
        outputProgress?.Report(CoreStrings.T($"[Build Start] {config.BuildCommand}", $"[빌드 시작] {config.BuildCommand}"));

        int exitCode;
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
                    Arguments = OperatingSystem.IsWindows()
                        ? $"/c {config.BuildCommand}"
                        : $"-c \"{config.BuildCommand.Replace("\"", "\\\"")}\"",
                    WorkingDirectory = config.ProjectPath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                outputBuilder.AppendLine(e.Data);
                outputProgress?.Report(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                outputBuilder.AppendLine(e.Data);
                outputProgress?.Report($"[ERR] {e.Data}");
            };

            if (!process.Start())
                return new BuildRunResult(false, -1, string.Empty, CoreStrings.T("Failed to start build process.", "빌드 프로세스를 시작할 수 없습니다."));

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancellationToken);
            exitCode = process.ExitCode;
        }
        catch (Exception ex)
        {
            _logger.Error("DevEnv", CoreStrings.T("Exception during build execution", "빌드 실행 중 예외 발생"), ex);
            return new BuildRunResult(false, -1, outputBuilder.ToString(), CoreStrings.T($"Build error: {ex.Message}", $"빌드 실행 오류: {ex.Message}"));
        }

        var outputText = outputBuilder.ToString();
        if (exitCode != 0)
        {
            var failMsg = CoreStrings.T($"Build failed (ExitCode={exitCode}). Game will not restart.", $"빌드가 실패했습니다 (ExitCode={exitCode}). 게임은 재시작하지 않습니다.");
            _logger.Error("DevEnv", failMsg);
            outputProgress?.Report(failMsg);
            return new BuildRunResult(false, exitCode, outputText, failMsg);
        }

        _logger.Info("DevEnv", CoreStrings.T("Build succeeded (ExitCode=0).", "빌드 성공 (ExitCode=0)."));
        outputProgress?.Report(CoreStrings.T("[Build Succeeded]", "[빌드 성공]"));

        var needsGameStop = config.AutoRestartOnBuild || !string.IsNullOrWhiteSpace(config.DeployOutputPath);
        if (needsGameStop && _gameProcessService.IsGameRunning)
        {
            var stopRes = await _gameProcessService.StopGameAsync();
            if (!stopRes.Success)
                return new BuildRunResult(false, 0, outputText, CoreStrings.T($"Build succeeded, but failed to stop running game: {stopRes.Message}", $"빌드는 성공했으나 기존 게임 종료에 실패했습니다: {stopRes.Message}"));
        }

        if (!string.IsNullOrWhiteSpace(config.DeployOutputPath) && !string.IsNullOrWhiteSpace(config.TargetModFolderName))
        {
            var deployRes = DeployBuildOutput(gamePath, config.DeployOutputPath, config.TargetModFolderName);
            if (!deployRes.Success)
                return new BuildRunResult(false, 0, outputText, CoreStrings.T($"Build succeeded, but mod deployment failed: {deployRes.Message}", $"빌드는 성공했으나 모드 배포에 실패했습니다: {deployRes.Message}"));
            outputProgress?.Report(CoreStrings.T($"[Deploy Complete] {deployRes.Message}", $"[배포 완료] {deployRes.Message}"));
        }

        if (config.AutoRestartOnBuild)
        {
            var launchRes = _gameProcessService.LaunchGame(gamePath, config.LaunchArguments);
            if (!launchRes.Success)
                return new BuildRunResult(false, 0, outputText, CoreStrings.T($"Build succeeded, but failed to restart game: {launchRes.Message}", $"빌드는 성공했으나 게임 재시작에 실패했습니다: {launchRes.Message}"));

            var restartedMsg = CoreStrings.T("Build succeeded and restarted dev game.", "빌드 성공 후 개발용 게임을 재시작했습니다.");
            _logger.Info("DevEnv", restartedMsg);
            outputProgress?.Report(restartedMsg);
            return new BuildRunResult(true, 0, outputText, restartedMsg);
        }

        return new BuildRunResult(true, 0, outputText, CoreStrings.T("Build succeeded.", "빌드가 성공했습니다."));
    }

    private OperationResult DeployBuildOutput(string gamePath, string deployOutputPath, string targetModFolderName)
    {
        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid)
            return OperationResult.Fail(validation.Message);

        var targetDir = Path.Combine(validation.NormalizedPath, "Mods", LauncherPaths.SanitizeSegment(targetModFolderName));
        Directory.CreateDirectory(targetDir);

        if (Directory.Exists(deployOutputPath))
        {
            ZipSafety.CopyDirectory(deployOutputPath, targetDir);
            return OperationResult.Ok(CoreStrings.T($"Copied folder -> {targetDir}", $"폴더 복사 완료 -> {targetDir}"));
        }

        if (File.Exists(deployOutputPath))
        {
            File.Copy(deployOutputPath, Path.Combine(targetDir, Path.GetFileName(deployOutputPath)), overwrite: true);
            return OperationResult.Ok(CoreStrings.T($"Copied file -> {targetDir}", $"파일 복사 완료 -> {targetDir}"));
        }

        return OperationResult.Fail(CoreStrings.T($"Deploy source path not found: {deployOutputPath}", $"배포 원본 경로를 찾을 수 없습니다: {deployOutputPath}"));
    }
}
