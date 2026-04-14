using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using ResourceTranslator.Core;
using ResourceTranslator.RH;
using ResourceTranslator.Translators;
using Serilog;

namespace AutoTranslator;

public partial class MainViewModel : ObservableObject
{
    public static class UiPages
    {
        public const string Workspace = "workspace";
    }

    public sealed record TranslatorProviderOption(string Key, string DisplayName);

    private CancellationTokenSource? _cts;
    private readonly SerilogAppLogger _logger;

    public ObservableCollection<string> SelectedFiles { get; } = new();
    public ObservableCollection<string> LogLines { get; } = new();

    [ObservableProperty] private string resourceHackerPath = "";
    [ObservableProperty] private int totalFiles;
    [ObservableProperty] private int completedFiles;
    [ObservableProperty] private int successFiles;
    [ObservableProperty] private int failedFiles;
    [ObservableProperty] private string? statusText;
    [ObservableProperty] private string progressText = "";
    [ObservableProperty] private string selectedFilesCountText = "";

    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private bool canStart;
    [ObservableProperty] private bool canStop;
    [ObservableProperty] private bool isDarkTheme = true;
    [ObservableProperty] private string currentPage = UiPages.Workspace;
    [ObservableProperty] private double progressPercent;

    public ObservableCollection<TranslatorProviderOption> TranslatorProviders { get; } =
    [
        new(AlibabaTranslatorProvider.Key, "阿里云机器翻译"),
        new(TencentTranslatorProvider.Key, "腾讯云机器翻译"),
        new(LmStudioTranslatorProvider.Key, "LM Studio（本地 OpenAI 兼容）")
    ];

    [ObservableProperty] private string translatorProviderKey = AlibabaTranslatorProvider.Key;
    [ObservableProperty] private string accessKeyId = "";
    [ObservableProperty] private string accessKeySecret = "";
    [ObservableProperty] private string lmStudioBaseUrl = "http://localhost:1234/v1";
    [ObservableProperty] private string lmStudioModel = "";
    [ObservableProperty] private string lmStudioApiKey = "";
    [ObservableProperty] private bool isAccessKeyIdVisible;
    [ObservableProperty] private bool isAccessKeySecretVisible;

    [ObservableProperty] private string settingsHintText = "";

    public MainViewModel()
    {
        // Serilog: file + in-memory UI feed.
        var logDir = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(logDir);
        var logPath = Path.Combine(logDir, "AutoTranslator.log");

        // 固定单文件，避免按天滚动后找不到日志文件名
        var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(
                logPath,
                shared: true,
                flushToDiskInterval: TimeSpan.FromSeconds(1))
            .CreateLogger();

        Log.Logger = serilogLogger;
        _logger = new SerilogAppLogger(serilogLogger);
        _logger.Info($"日志文件：{logPath}");
        _logger.LogEmitted += message =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
            {
                LogLines.Add(message);
                return;
            }

            dispatcher.Invoke(() =>
            {
                string line = $"{DateTime.Now:HH:mm:ss} {message}";
                LogLines.Add(line);
                // Basic cap to keep UI snappy.
                while (LogLines.Count > 2000)
                    LogLines.RemoveAt(0);
            });
        };

        ApplyLoadedSettings(UserSettingsStore.Load());

        RefreshSelectedFilesCountText();
        SelectedFiles.CollectionChanged += (_, _) =>
        {
            RefreshSelectedFilesCountText();
            RefreshCanStates();
        };
        RefreshCanStates();
        StatusText = "就绪：请配置 ResourceHacker、翻译 API 并选择输入文件。";
        ProgressPercent = 0;
    }

    public bool IsCloudTranslator =>
        string.Equals(TranslatorProviderKey, AlibabaTranslatorProvider.Key, StringComparison.OrdinalIgnoreCase)
        || string.Equals(TranslatorProviderKey, TencentTranslatorProvider.Key, StringComparison.OrdinalIgnoreCase);

    public bool IsLmStudioTranslator =>
        string.Equals(TranslatorProviderKey, LmStudioTranslatorProvider.Key, StringComparison.OrdinalIgnoreCase);

    public bool IsWorkspacePage => string.Equals(CurrentPage, UiPages.Workspace, StringComparison.OrdinalIgnoreCase);

    private void ApplyLoadedSettings(UserSettings s)
    {
        ResourceHackerPath = s.ResourceHackerPath ?? "";
        var loadedKey = string.IsNullOrWhiteSpace(s.TranslatorProviderKey)
            ? AlibabaTranslatorProvider.Key
            : s.TranslatorProviderKey.Trim();
        // 旧版「调试模式」已移除，曾保存为 dummy 时改回默认云厂商
        TranslatorProviderKey = string.Equals(loadedKey, "dummy", StringComparison.OrdinalIgnoreCase)
            ? AlibabaTranslatorProvider.Key
            : loadedKey;
        AccessKeyId = s.AccessKeyId ?? "";
        AccessKeySecret = s.AccessKeySecret ?? "";
        LmStudioBaseUrl = string.IsNullOrWhiteSpace(s.LmStudioBaseUrl)
            ? "http://localhost:1234/v1"
            : s.LmStudioBaseUrl.Trim();
        LmStudioModel = s.LmStudioModel ?? "";
        LmStudioApiKey = s.LmStudioApiKey ?? "";
        SettingsHintText = File.Exists(UserSettingsStore.SettingsFilePath)
            ? $"已从本机加载配置。保存路径：{UserSettingsStore.SettingsFilePath}"
            : "尚未保存过配置，填写后请点击「保存」。";
    }

    partial void OnResourceHackerPathChanged(string value) => RefreshCanStates();
    partial void OnIsRunningChanged(bool value) => RefreshCanStates();
    partial void OnTranslatorProviderKeyChanged(string value)
    {
        OnPropertyChanged(nameof(IsCloudTranslator));
        OnPropertyChanged(nameof(IsLmStudioTranslator));
        RefreshCanStates();
    }

    partial void OnAccessKeyIdChanged(string value) => RefreshCanStates();
    partial void OnAccessKeySecretChanged(string value) => RefreshCanStates();
    partial void OnLmStudioBaseUrlChanged(string value) => RefreshCanStates();
    partial void OnLmStudioModelChanged(string value) => RefreshCanStates();
    partial void OnLmStudioApiKeyChanged(string value) => RefreshCanStates();
    partial void OnCurrentPageChanged(string value) => OnPropertyChanged(nameof(IsWorkspacePage));

    private void RefreshSelectedFilesCountText()
    {
        SelectedFilesCountText = SelectedFiles.Count <= 0 ? "" : $"已选择 {SelectedFiles.Count} 个文件";
    }

    /// <summary>
    /// 去掉首尾空白，避免 TextBox 里看不见的空格导致 File.Exists 失败。
    /// </summary>
    private static string TrimPath(string? path) => (path ?? string.Empty).Trim();

    private void RefreshCanStates()
    {
        string rhPath = TrimPath(ResourceHackerPath);
        bool rhOk = rhPath.Length > 0 && File.Exists(rhPath);
        string provider = (TranslatorProviderKey ?? "").Trim();
        string akId = (AccessKeyId ?? "").Trim();
        string akSec = (AccessKeySecret ?? "").Trim();
        bool isLm = string.Equals(provider, LmStudioTranslatorProvider.Key, StringComparison.OrdinalIgnoreCase);
        string lmUrl = (LmStudioBaseUrl ?? "").Trim();
        string lmModel = (LmStudioModel ?? "").Trim();
        bool apiOk = (isLm && lmUrl.Length > 0 && lmModel.Length > 0)
            || (!isLm && akId.Length > 0 && akSec.Length > 0);
        CanStart = !IsRunning && SelectedFiles.Count > 0 && rhOk && apiOk;
        CanStop = IsRunning;

        // WPF 中带 Command 的 Button 以 ICommand.CanExecute 为准；必须显式通知，否则界面不会刷新。
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        ClearSelectedFilesCommand.NotifyCanExecuteChanged();

        // 帮助用户理解为何仍不可开始（不覆盖运行中/已完成提示）
        if (!IsRunning && SelectedFiles.Count > 0 && !rhOk && !string.IsNullOrWhiteSpace(ResourceHackerPath))
            StatusText = "无法开始：ResourceHacker.exe 路径无效或文件不存在（请检查是否有多余空格）。";
        else if (!IsRunning && SelectedFiles.Count > 0 && rhOk && !apiOk)
        {
            StatusText = isLm
                ? "无法开始：请填写 LM Studio 服务地址与模型名称（API Key 可选）。"
                : "无法开始：请检查翻译配置（AccessKeyId、AccessKeySecret）。";
        }
        else if (!IsRunning && SelectedFiles.Count > 0 && rhOk && apiOk)
            StatusText = "就绪：可以开始汉化。";
        else if (!IsRunning)
            StatusText = "就绪：请配置 ResourceHacker、翻译 API 并选择输入文件。";
    }

    [RelayCommand]
    private void BrowseRH()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "ResourceHacker.exe|ResourceHacker.exe",
            Title = "选择 ResourceHacker.exe"
        };
        if (dlg.ShowDialog() == true)
        {
            ResourceHackerPath = dlg.FileName;
            RefreshCanStates();
        }
    }

    [RelayCommand]
    private void BrowseFiles()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择输入文件（可多选）",
            Filter = "资源文件 (*.exe;*.dll;*.dlo)|*.exe;*.dll;*.dlo",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;

        SelectedFiles.Clear();
        foreach (var file in dlg.FileNames)
            SelectedFiles.Add(file);

        RefreshSelectedFilesCountText();
        RefreshCanStates();
    }

    private bool CanClearSelectedFiles() => SelectedFiles.Count > 0;

    [RelayCommand(CanExecute = nameof(CanClearSelectedFiles))]
    private void ClearSelectedFiles()
    {
        SelectedFiles.Clear();
        RefreshSelectedFilesCountText();
        RefreshCanStates();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        string rhPath = TrimPath(ResourceHackerPath);
        if (!File.Exists(rhPath))
        {
            StatusText = "ResourceHacker.exe 路径无效。";
            return;
        }
        if (SelectedFiles.Count == 0)
        {
            StatusText = "未选择任何输入文件。";
            return;
        }

        var provider = (TranslatorProviderKey ?? "").Trim();
        var akId = (AccessKeyId ?? "").Trim();
        var akSec = (AccessKeySecret ?? "").Trim();
        bool isLm = string.Equals(provider, LmStudioTranslatorProvider.Key, StringComparison.OrdinalIgnoreCase);
        if (!isLm && (string.IsNullOrWhiteSpace(akId) || string.IsNullOrWhiteSpace(akSec)))
        {
            StatusText = "请先填写并保存翻译服务 AccessKey。";
            return;
        }

        if (isLm && (string.IsNullOrWhiteSpace(LmStudioBaseUrl) || string.IsNullOrWhiteSpace(LmStudioModel)))
        {
            StatusText = "请先填写 LM Studio 服务地址与模型名称。";
            return;
        }

        IsRunning = true;
        CanStop = true;
        StatusText = "开始处理...";
        ProgressText = "0/0";
        ProgressPercent = 0;

        LogLines.Clear();
        TotalFiles = SelectedFiles.Count;
        CompletedFiles = 0;
        SuccessFiles = 0;
        FailedFiles = 0;

        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        var settings = ResourceTranslationJobSettings.Default with
        {
            FromLanguage = "en",
            ToLanguage = "zh",
            MaxParallelFiles = 1,
            TranslationBatchSize = 30,
            TranslationRequestConcurrency = 4
        };

        string outputDir = ""; // default: same folder as input
        var progress = new Progress<OverallProgress>(p =>
        {
            TotalFiles = p.TotalFiles;
            CompletedFiles = p.CompletedFiles;
            SuccessFiles = p.SuccessFiles;
            FailedFiles = p.FailedFiles;

            if (p.CurrentFile is null)
            {
                StatusText = StatusText ?? "处理中...";
            }
            else
            {
                var step = p.CurrentStep?.ToString();
                StatusText = step is null
                    ? $"处理完成：{Path.GetFileName(p.CurrentFile)}"
                    : $"处理：{Path.GetFileName(p.CurrentFile)} - {step}";
            }

            ProgressText = $"{CompletedFiles}/{TotalFiles} (成功 {SuccessFiles} / 失败 {FailedFiles})";
            ProgressPercent = TotalFiles <= 0 ? 0 : (CompletedFiles * 100.0) / TotalFiles;
        });

        ITranslator? translator = null;
        try
        {
            var rhCli = new ResourceHackerCli(rhPath, _logger);
            var factory = new TranslatorFactory();
            var serviceUrl = isLm
                ? (LmStudioBaseUrl ?? "").Trim()
                : GetServiceUrlByProvider(provider);
            translator = factory.Create(new TranslatorProviderOptions(
                ProviderKey: provider,
                ServiceUrl: serviceUrl,
                AccessKeyId: akId,
                AccessKeySecret: akSec,
                MaxConcurrentRequests: settings.TranslationRequestConcurrency,
                LocalLlmModel: (LmStudioModel ?? "").Trim(),
                LocalLlmApiKey: (LmStudioApiKey ?? "").Trim()));
            var orchestrator = new ResourceTranslationOrchestrator(rhCli, translator);

            var maskText = string.Join(",", settings.ResourceMaskTypes);
            _logger.Info($"任务启动：文件数={SelectedFiles.Count}，mask={maskText}，{settings.FromLanguage}->{settings.ToLanguage}");
            await orchestrator.TranslateFilesAsync(
                inputPaths: SelectedFiles.ToList(),
                outputDirectory: outputDir,
                settings: settings,
                cancellationToken: _cts.Token,
                progress: progress,
                logger: _logger);

            StatusText = "任务完成。";
        }
        catch (OperationCanceledException)
        {
            StatusText = "任务已停止。";
            _logger.Warn("用户取消任务。");
        }
        catch (Exception ex)
        {
            StatusText = $"任务失败：{ex.Message}";
            _logger.Error("任务失败", ex);
        }
        finally
        {
            if (translator is IDisposable disposableTranslator)
                disposableTranslator.Dispose();

            IsRunning = false;
            ProgressPercent = Math.Min(100, ProgressPercent);
            _cts?.Dispose();
            _cts = null;
            RefreshCanStates();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        _cts?.Cancel();
    }

    [RelayCommand]
    private void SaveUserSettings()
    {
        try
        {
            SaveUserSettingsCore();
            SettingsHintText = $"配置已保存：{UserSettingsStore.SettingsFilePath}";
            _logger.Info("用户配置已保存。");
        }
        catch (Exception ex)
        {
            SettingsHintText = $"保存失败：{ex.Message}";
            _logger.Error("保存配置失败", ex);
        }
    }

    /// <summary>关闭窗口时静默保存，不写提示。</summary>
    public void SaveUserSettingsQuiet()
    {
        try
        {
            SaveUserSettingsCore();
        }
        catch
        {
            // ignore
        }
    }

    private void SaveUserSettingsCore()
    {
        UserSettingsStore.Save(new UserSettings
        {
            ResourceHackerPath = ResourceHackerPath ?? "",
            TranslatorProviderKey = TranslatorProviderKey ?? AlibabaTranslatorProvider.Key,
            AccessKeyId = AccessKeyId ?? "",
            AccessKeySecret = AccessKeySecret ?? "",
            LmStudioBaseUrl = LmStudioBaseUrl ?? "",
            LmStudioModel = LmStudioModel ?? "",
            LmStudioApiKey = LmStudioApiKey ?? ""
        });
    }

    private static string GetServiceUrlByProvider(string provider)
    {
        if (string.Equals(provider, AlibabaTranslatorProvider.Key, StringComparison.OrdinalIgnoreCase))
            return "http://mt.cn-hangzhou.aliyuncs.com/api/translate/web/ecommerce";
        if (string.Equals(provider, TencentTranslatorProvider.Key, StringComparison.OrdinalIgnoreCase))
            return "https://tmt.tencentcloudapi.com";
        return "";
    }

    [RelayCommand]
    private void ToggleAccessKeyIdVisibility()
    {
        IsAccessKeyIdVisible = !IsAccessKeyIdVisible;
    }

    [RelayCommand]
    private void ToggleAccessKeySecretVisibility()
    {
        IsAccessKeySecretVisible = !IsAccessKeySecretVisible;
    }

    [RelayCommand]
    private void ShowWorkspace() => CurrentPage = UiPages.Workspace;

    [RelayCommand]
    private void ToggleTheme() => IsDarkTheme = !IsDarkTheme;
}

