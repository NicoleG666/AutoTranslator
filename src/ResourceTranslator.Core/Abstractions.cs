using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ResourceTranslator.Core;

/// <summary>
/// Resource Hacker <c>-mask</c> 中本工具支持的可汉化资源类型（顺序影响多类型流水线处理顺序）。
/// </summary>
public static class ResourceTranslationMasks
{
    /// <summary>STRINGTABLE 字串表；DIALOG 对话框；MENU 菜单；VERSIONINFO 版本信息。</summary>
    public static readonly IReadOnlyList<string> Translatable = new[]
    {
        "STRINGTABLE",
        "DIALOG",
        "MENU",
        "VERSIONINFO",
    };
}

public interface IAppLogger
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? ex = null);
}

public interface ITranslator
{
    /// <summary>
    /// Translate a batch of texts in order. Implementations should be thread-safe.
    /// </summary>
    Task<IReadOnlyList<string>> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string fromLanguage,
        string toLanguage,
        CancellationToken cancellationToken);
}

public interface IResourceHackerCli
{
    Task ExtractToRcAsync(string inputPath, string outputRcPath, string maskType, CancellationToken cancellationToken);
    Task CompileRcToResAsync(string inputRcPath, string outputResPath, CancellationToken cancellationToken);
    Task AddOverwriteResAsync(
        string inputBinaryPath,
        string outputBinaryPath,
        string inputResPath,
        string maskType,
        CancellationToken cancellationToken);
}

public enum ResourceTranslationStep
{
    Extracting,
    Parsing,
    Translating,
    Compiling,
    WritingBack,
    Done
}

public sealed record ResourceTranslationJobSettings(
    IReadOnlyList<string> ResourceMaskTypes,
    string FromLanguage,
    string ToLanguage,
    int MaxParallelFiles,
    int TranslationBatchSize,
    int TranslationRequestConcurrency)
{
    public static ResourceTranslationJobSettings Default => new(
        ResourceMaskTypes: ResourceTranslationMasks.Translatable,
        FromLanguage: "en",
        ToLanguage: "zh",
        MaxParallelFiles: 1,
        TranslationBatchSize: 30,
        TranslationRequestConcurrency: 4);
}

public sealed record FileTranslationOutcome(
    string InputPath,
    string OutputPath,
    bool Success,
    string? ErrorMessage,
    TimeSpan Duration);

public sealed record TranslationReport(
    string CreatedAtIso,
    IReadOnlyList<FileTranslationOutcome> Results);

public sealed record OverallProgress(
    int TotalFiles,
    int CompletedFiles,
    int SuccessFiles,
    int FailedFiles,
    string? CurrentFile,
    ResourceTranslationStep? CurrentStep);

