using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ResourceTranslator.Core;

public sealed class ResourceTranslationOrchestrator
{
    private readonly IResourceHackerCli _resourceHacker;
    private readonly ITranslator _translator;

    public ResourceTranslationOrchestrator(IResourceHackerCli resourceHacker, ITranslator translator)
    {
        _resourceHacker = resourceHacker ?? throw new ArgumentNullException(nameof(resourceHacker));
        _translator = translator ?? throw new ArgumentNullException(nameof(translator));
    }

    public async Task<TranslationReport> TranslateFilesAsync(
        IReadOnlyList<string> inputPaths,
        string outputDirectory,
        ResourceTranslationJobSettings settings,
        CancellationToken cancellationToken,
        IProgress<OverallProgress>? progress,
        IAppLogger logger)
    {
        if (inputPaths.Count == 0)
            return new TranslationReport(DateTime.UtcNow.ToString("o"), Array.Empty<FileTranslationOutcome>());

        int total = inputPaths.Count;
        int completed = 0;
        int success = 0;
        int failed = 0;

        var outcomes = new ConcurrentBag<FileTranslationOutcome>();
        int parallel = Math.Max(1, settings.MaxParallelFiles);
        using var fileSemaphore = new SemaphoreSlim(parallel, parallel);

        var tasks = inputPaths.Select(async inputPath =>
        {
            await fileSemaphore.WaitAsync(cancellationToken);
            try
            {
                var outcome = await TranslateOneAsync(
                    inputPath,
                    outputDirectory,
                    settings,
                    cancellationToken,
                    logger,
                    report: (step) =>
                    {
                        progress?.Report(new OverallProgress(
                            TotalFiles: total,
                            CompletedFiles: Volatile.Read(ref completed),
                            SuccessFiles: Volatile.Read(ref success),
                            FailedFiles: Volatile.Read(ref failed),
                            CurrentFile: inputPath,
                            CurrentStep: step));
                    });

                outcomes.Add(outcome);
                if (outcome.Success) Interlocked.Increment(ref success);
                else Interlocked.Increment(ref failed);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                outcomes.Add(new FileTranslationOutcome(
                    InputPath: inputPath,
                    OutputPath: "",
                    Success: false,
                    ErrorMessage: ex.Message,
                    Duration: TimeSpan.Zero));
                Interlocked.Increment(ref failed);
                logger.Error($"文件处理失败：{inputPath}", ex);
            }
            finally
            {
                Interlocked.Increment(ref completed);
                progress?.Report(new OverallProgress(
                    TotalFiles: total,
                    CompletedFiles: Volatile.Read(ref completed),
                    SuccessFiles: Volatile.Read(ref success),
                    FailedFiles: Volatile.Read(ref failed),
                    CurrentFile: inputPath,
                    CurrentStep: null));
                fileSemaphore.Release();
            }
        }).ToArray();

        await Task.WhenAll(tasks);

        var resultList = outcomes.OrderBy(o => o.InputPath, StringComparer.OrdinalIgnoreCase).ToList();
        return new TranslationReport(DateTime.UtcNow.ToString("o"), resultList);
    }

    private async Task<FileTranslationOutcome> TranslateOneAsync(
        string inputPath,
        string outputDirectory,
        ResourceTranslationJobSettings settings,
        CancellationToken cancellationToken,
        IAppLogger logger,
        Action<ResourceTranslationStep> report)
    {
        if (!File.Exists(inputPath))
            throw new FileNotFoundException("输入文件不存在", inputPath);

        var outputDir = string.IsNullOrWhiteSpace(outputDirectory)
            ? (Path.GetDirectoryName(inputPath) ?? "")
            : outputDirectory;
        Directory.CreateDirectory(outputDir);

        string outputPath = BuildOutputPath(inputPath, outputDir);

        var ts = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var bakPath = inputPath + $".bak_{ts}";

        var sw = Stopwatch.StartNew();
        var workDir = Path.Combine(Path.GetTempPath(), "ResourceTranslator", ts, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Backup before any RH writeback.
            logger.Info($"备份：{bakPath}");
            File.Copy(inputPath, bakPath, overwrite: true);

            report(ResourceTranslationStep.Extracting);
            // For each mask type, we extract/translate/compile sequentially into the same output file.
            // This avoids needing to rely on ResourceHacker multi-mask behavior.
            var maskTypes = settings.ResourceMaskTypes?.ToList() ?? new List<string>();
            if (maskTypes.Count == 0)
                throw new InvalidOperationException("ResourceMaskTypes is empty.");

            // First type starts from original input binary, subsequent types start from the already-updated temp binary.
            string currentBinary = inputPath;
            for (int idx = 0; idx < maskTypes.Count; idx++)
            {
                string maskType = maskTypes[idx];
                string extractedRcPathForType = Path.Combine(workDir, $"extracted_{maskType}_{idx}.rc");
                string translatedRcPathForType = Path.Combine(workDir, $"translated_{maskType}_{idx}.rc");
                string translatedResPathForType = Path.Combine(workDir, $"translated_{maskType}_{idx}.res");

                report(ResourceTranslationStep.Extracting);
                await _resourceHacker.ExtractToRcAsync(currentBinary, extractedRcPathForType, maskType, cancellationToken);

                report(ResourceTranslationStep.Parsing);
                var (rcText, encoding) = TextEncodingUtil.ReadAllTextWithAutoEncoding(extractedRcPathForType);

                report(ResourceTranslationStep.Translating);
                var translatedRcText = await RcTranslator.TranslateRcAsync(
                    rcText,
                    _translator,
                    settings,
                    logger,
                    cancellationToken);

                report(ResourceTranslationStep.Compiling);
                TextEncodingUtil.WriteAllTextKeepingEncoding(translatedRcPathForType, translatedRcText, encoding);
                await _resourceHacker.CompileRcToResAsync(translatedRcPathForType, translatedResPathForType, cancellationToken);

                // Next binary output file.
                string nextBinary = idx == maskTypes.Count - 1
                    ? outputPath
                    : outputPath + $".tmp_{maskType}_{idx}";

                report(ResourceTranslationStep.WritingBack);
                await _resourceHacker.AddOverwriteResAsync(
                    inputBinaryPath: currentBinary,
                    outputBinaryPath: nextBinary,
                    inputResPath: translatedResPathForType,
                    maskType: maskType,
                    cancellationToken: cancellationToken);

                // Clean up previous temp, but keep original input file untouched.
                if (!string.Equals(currentBinary, inputPath, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(currentBinary); } catch { /* ignore */ }
                }

                currentBinary = nextBinary;
            }

            report(ResourceTranslationStep.Done);

            sw.Stop();
            logger.Info($"文件成功：{inputPath} -> {outputPath}（耗时 {sw.Elapsed}）");

            return new FileTranslationOutcome(
                InputPath: inputPath,
                OutputPath: outputPath,
                Success: true,
                ErrorMessage: null,
                Duration: sw.Elapsed);
        }
        catch
        {
            sw.Stop();
            throw;
        }
        finally
        {
            // Best-effort cleanup; do not fail the job.
            try { Directory.Delete(workDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private static string BuildOutputPath(string inputPath, string outputDirectory)
    {
        string ext = Path.GetExtension(inputPath);
        string nameWithoutExt = Path.GetFileNameWithoutExtension(inputPath);
        return Path.Combine(outputDirectory, $"{nameWithoutExt}_zh{ext}");
    }
}

