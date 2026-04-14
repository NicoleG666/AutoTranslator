using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ResourceTranslator.Core;

namespace ResourceTranslator.RH;

public sealed class ResourceHackerCli : IResourceHackerCli
{
    private readonly string _resourceHackerPath;
    private readonly IAppLogger _logger;

    public ResourceHackerCli(string resourceHackerPath, IAppLogger logger)
    {
        if (string.IsNullOrWhiteSpace(resourceHackerPath))
            throw new ArgumentException("ResourceHacker path is required.", nameof(resourceHackerPath));
        if (!File.Exists(resourceHackerPath))
            throw new FileNotFoundException("ResourceHacker.exe 不存在：", resourceHackerPath);

        _resourceHackerPath = resourceHackerPath;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task ExtractToRcAsync(string inputPath, string outputRcPath, string maskType, CancellationToken cancellationToken) =>
        RunRhAsync(
            actionName: "extract",
            inputArgs: $"-open {Quote(inputPath)} -save {Quote(outputRcPath)} -action extract -mask {maskType},, -log NUL",
            cancellationToken: cancellationToken);

    public Task CompileRcToResAsync(string inputRcPath, string outputResPath, CancellationToken cancellationToken) =>
        RunRhAsync(
            actionName: "compile",
            inputArgs: $"-open {Quote(inputRcPath)} -save {Quote(outputResPath)} -action compile -log NUL",
            cancellationToken: cancellationToken);

    public Task AddOverwriteResAsync(
        string inputBinaryPath,
        string outputBinaryPath,
        string inputResPath,
        string maskType,
        CancellationToken cancellationToken) =>
        RunRhAsync(
            actionName: "addoverwrite",
            inputArgs: $"-open {Quote(inputBinaryPath)} -save {Quote(outputBinaryPath)} -action addoverwrite -resource {Quote(inputResPath)} -mask {maskType},, -log NUL",
            cancellationToken: cancellationToken);

    private async Task RunRhAsync(string actionName, string inputArgs, CancellationToken cancellationToken)
    {
        _logger.Info($"RH 调用：{actionName}，args={inputArgs}");

        var psi = new ProcessStartInfo
        {
            FileName = _resourceHackerPath,
            Arguments = inputArgs,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var process = new Process { StartInfo = psi };
        process.Start();

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        await process.WaitForExitAsync(cancellationToken);

        string stdout = await stdoutTask;
        string stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            var msg = $"ResourceHacker 执行失败（exitCode={process.ExitCode}）[{actionName}]";
            if (!string.IsNullOrWhiteSpace(stderr))
                msg += $": {stderr.Trim()}";
            else if (!string.IsNullOrWhiteSpace(stdout))
                msg += $": {stdout.Trim()}";
            throw new InvalidOperationException(msg);
        }
    }

    private static string Quote(string value)
    {
        // RH/Windows CLI style quoting. Keep it simple and safe.
        if (string.IsNullOrWhiteSpace(value)) return "\"\"";
        return value.Contains(' ') || value.Contains('\t') || value.Contains('"')
            ? $"\"{value.Replace("\"", "\\\"")}\""
            : value;
    }
}

