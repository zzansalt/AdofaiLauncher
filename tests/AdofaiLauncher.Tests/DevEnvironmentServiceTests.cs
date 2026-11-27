using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Services;
using Xunit;

namespace AdofaiLauncher.Tests;

public sealed class DevEnvironmentServiceTests
{
    [Fact]
    public async Task BuildAndRestart_FailsOnNonZeroExitCode_AndReportsLogs()
    {
        using var ws = new TestWorkspace();
        var pathService = new GamePathService(ws.Logger);
        var processService = new GameProcessService(pathService, ws.Logger);
        var devService = new DevEnvironmentService(pathService, processService, ws.Logger);

        var config = new DevEnvironmentConfig
        {
            ProjectPath = ws.Root,
            BuildCommand = "echo build-error-line && exit /b 3",
            AutoRestartOnBuild = true
        };

        var res = await devService.BuildAndRestartAsync(ws.FakeGameDir, config);
        Assert.False(res.Success);
        Assert.Equal(3, res.ExitCode);
        Assert.Contains("build-error-line", res.Output);
    }

    [Fact]
    public async Task BuildAndRestart_SucceedsAndDeploysOutput_WhenBuildExitsZero()
    {
        using var ws = new TestWorkspace();
        var pathService = new GamePathService(ws.Logger);
        var processService = new GameProcessService(pathService, ws.Logger);
        var devService = new DevEnvironmentService(pathService, processService, ws.Logger);

        var builtDll = Path.Combine(ws.Root, "MyDevMod.dll");
        File.WriteAllText(builtDll, "COMPILED_DLL");

        var config = new DevEnvironmentConfig
        {
            ProjectPath = ws.Root,
            BuildCommand = "echo build-ok",
            DeployOutputPath = builtDll,
            TargetModFolderName = "MyDevMod",
            AutoRestartOnBuild = false
        };

        var res = await devService.BuildAndRestartAsync(ws.FakeGameDir, config);
        Assert.True(res.Success);
        Assert.Equal(0, res.ExitCode);
        Assert.Contains("build-ok", res.Output);
        Assert.Equal("COMPILED_DLL", File.ReadAllText(Path.Combine(ws.FakeGameDir, "Mods", "MyDevMod", "MyDevMod.dll")));
    }
}
