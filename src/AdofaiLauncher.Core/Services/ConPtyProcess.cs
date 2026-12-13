using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace AdofaiLauncher.Core.Services;

public sealed partial class ConPtyProcess : IDisposable
{
    private const int ProcThreadAttributePseudoconsole = 0x00020016;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const int StartfUseStdHandles = 0x00000100;

    private IntPtr _pseudoConsoleHandle;
    private SafeFileHandle? _inputWriteHandle;
    private SafeFileHandle? _outputReadHandle;
    private StreamWriter? _inputWriter;
    private Process? _process;
    private bool _disposed;

    public event Action<string>? OutputReceived;

    public int ExitCode => _process?.HasExited == true ? _process.ExitCode : -1;

    public Task<int> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("ConPTY is only supported on Windows.");

        var commandLine = BuildCommandLine(executablePath, arguments);
        StartConPtyProcess(executablePath, commandLine, workingDirectory);
        return WaitAndPumpOutputAsync(cancellationToken);
    }

    public void SendInputLine(string text)
    {
        if (_disposed || _inputWriter is null)
            return;

        try
        {
            _inputWriter.Write(text);
            _inputWriter.Write("\r\n");
            _inputWriter.Flush();
        }
        catch
        {
            // Ignore write races if process has already exited.
        }
    }

    public void Terminate()
    {
        try
        {
            if (_process is not null && !_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch { }

        ClosePseudoConsoleSafe();
    }

    private void StartConPtyProcess(string executablePath, string commandLine, string workingDirectory)
    {
        if (!CreatePipe(out var inputReadSide, out var inputWriteSide, IntPtr.Zero, 0))
            throw new InvalidOperationException($"CreatePipe(input) failed: {Marshal.GetLastWin32Error()}");

        if (!CreatePipe(out var outputReadSide, out var outputWriteSide, IntPtr.Zero, 0))
        {
            inputReadSide.Dispose();
            inputWriteSide.Dispose();
            throw new InvalidOperationException($"CreatePipe(output) failed: {Marshal.GetLastWin32Error()}");
        }

        var hr = CreatePseudoConsole(
            new Coord { X = 120, Y = 36 },
            inputReadSide,
            outputWriteSide,
            0,
            out _pseudoConsoleHandle);

        // Close ConPTY-owned ends immediately so EOF propagates cleanly when ConPTY closes.
        inputReadSide.Dispose();
        outputWriteSide.Dispose();

        if (hr != 0)
        {
            inputWriteSide.Dispose();
            outputReadSide.Dispose();
            throw new InvalidOperationException($"CreatePseudoConsole failed with HRESULT 0x{hr:X8}.");
        }

        _inputWriteHandle = inputWriteSide;
        _outputReadHandle = outputReadSide;
        _inputWriter = new StreamWriter(new FileStream(_inputWriteHandle, FileAccess.Write, 4096, isAsync: false), new UTF8Encoding(false))
        {
            AutoFlush = true
        };

        var lpSize = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref lpSize);
        var attributeList = Marshal.AllocHGlobal(lpSize);

        try
        {
            if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref lpSize))
                throw new InvalidOperationException($"InitializeProcThreadAttributeList failed: {Marshal.GetLastWin32Error()}");

            if (!UpdateProcThreadAttribute(
                    attributeList,
                    0,
                    (IntPtr)ProcThreadAttributePseudoconsole,
                    _pseudoConsoleHandle,
                    (IntPtr)IntPtr.Size,
                    IntPtr.Zero,
                    IntPtr.Zero))
            {
                throw new InvalidOperationException($"UpdateProcThreadAttribute failed: {Marshal.GetLastWin32Error()}");
            }

            var startupInfo = new StartupInfoEx
            {
                StartupInfo = new StartupInfo
                {
                    cb = Marshal.SizeOf<StartupInfoEx>(),
                    dwFlags = StartfUseStdHandles
                },
                lpAttributeList = attributeList
            };

            var cmdBuffer = new StringBuilder(commandLine);
            if (!CreateProcessW(
                    executablePath,
                    cmdBuffer,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    ExtendedStartupInfoPresent | CreateUnicodeEnvironment,
                    IntPtr.Zero,
                    workingDirectory,
                    ref startupInfo,
                    out var procInfo))
            {
                throw new InvalidOperationException($"CreateProcessW failed: {Marshal.GetLastWin32Error()}");
            }

            CloseHandle(procInfo.hThread);
            CloseHandle(procInfo.hProcess);
            _process = Process.GetProcessById(procInfo.dwProcessId);
        }
        finally
        {
            DeleteProcThreadAttributeList(attributeList);
            Marshal.FreeHGlobal(attributeList);
        }
    }

    private async Task<int> WaitAndPumpOutputAsync(CancellationToken cancellationToken)
    {
        using var reg = cancellationToken.Register(Terminate);

        var readTask = Task.Run(async () =>
        {
            if (_outputReadHandle is null)
                return;

            try
            {
                using var stream = new FileStream(_outputReadHandle, FileAccess.Read, 4096, isAsync: false);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
                var buffer = new char[1024];
                while (true)
                {
                    var count = await reader.ReadAsync(buffer, 0, buffer.Length);
                    if (count <= 0)
                        break;

                    var chunk = StripAnsiAndControlSequences(new string(buffer, 0, count));
                    if (!string.IsNullOrEmpty(chunk))
                        OutputReceived?.Invoke(chunk);
                }
            }
            catch
            {
                // Pipe closed on exit/cancellation.
            }
        }, CancellationToken.None);

        if (_process is not null)
            await _process.WaitForExitAsync(CancellationToken.None);

        // Give Windows conhost a brief moment to flush final VT output before closing the pseudo-console.
        await Task.Delay(120, CancellationToken.None);
        ClosePseudoConsoleSafe();
        await readTask;
        return ExitCode;
    }

    private void ClosePseudoConsoleSafe()
    {
        var handle = Interlocked.Exchange(ref _pseudoConsoleHandle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            try { ClosePseudoConsole(handle); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ClosePseudoConsoleSafe();
        try { _inputWriter?.Dispose(); } catch { }
        try { _inputWriteHandle?.Dispose(); } catch { }
        try { _outputReadHandle?.Dispose(); } catch { }
        try { _process?.Dispose(); } catch { }
    }

    public static string BuildCommandLine(string executablePath, IReadOnlyList<string> arguments)
    {
        var sb = new StringBuilder();
        sb.Append(QuoteWindowsArgument(executablePath));
        foreach (var arg in arguments)
        {
            sb.Append(' ');
            sb.Append(QuoteWindowsArgument(arg));
        }
        return sb.ToString();
    }

    public static string QuoteWindowsArgument(string arg)
    {
        if (string.IsNullOrEmpty(arg))
            return "\"\"";

        if (!arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
            return arg;

        var sb = new StringBuilder();
        sb.Append('"');
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
        }

        if (backslashes > 0)
            sb.Append('\\', backslashes * 2);

        sb.Append('"');
        return sb.ToString();
    }

    public static string StripAnsiAndControlSequences(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var cleaned = OscSequenceRegex().Replace(input, string.Empty);
        cleaned = CsiSequenceRegex().Replace(cleaned, string.Empty);
        cleaned = TwoByteEscRegex().Replace(cleaned, string.Empty);
        cleaned = cleaned.Replace("\r\n", "\n").Replace('\r', '\n');
        return cleaned;
    }

    public static double? TryParseSteamCmdProgressPercent(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var matches = SteamProgressRegex().Matches(text);
        if (matches.Count == 0)
            return null;

        var last = matches[^1].Groups[1].Value;
        return double.TryParse(last, System.Globalization.CultureInfo.InvariantCulture, out var pct)
            ? Math.Clamp(pct, 0, 100)
            : null;
    }

    public static bool LooksLikePasswordPrompt(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var tail = text.Length > 120 ? text[^120..] : text;
        return tail.Contains("password:", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)")]
    private static partial Regex OscSequenceRegex();

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex CsiSequenceRegex();

    [GeneratedRegex(@"\x1B[@-Z\\-_]")]
    private static partial Regex TwoByteEscRegex();

    [GeneratedRegex(@"progress:\s*(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex SteamProgressRegex();

    [StructLayout(LayoutKind.Sequential)]
    private struct Coord
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(
        out SafeFileHandle hReadPipe,
        out SafeFileHandle hWritePipe,
        IntPtr lpPipeAttributes,
        int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(
        Coord size,
        SafeFileHandle hInput,
        SafeFileHandle hOutput,
        uint dwFlags,
        out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(
        IntPtr lpAttributeList,
        int dwAttributeCount,
        int dwFlags,
        ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(
        IntPtr lpAttributeList,
        uint dwFlags,
        IntPtr attribute,
        IntPtr lpValue,
        IntPtr cbSize,
        IntPtr lpPreviousValue,
        IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfoEx lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
