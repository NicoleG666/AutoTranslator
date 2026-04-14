using System;
using ResourceTranslator.Core;
using Serilog;

namespace AutoTranslator;

public sealed class SerilogAppLogger : IAppLogger
{
    private readonly Serilog.ILogger _logger;

    public event Action<string>? LogEmitted;

    public SerilogAppLogger(Serilog.ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public void Info(string message)
    {
        _logger.Information("{Message}", message);
        LogEmitted?.Invoke(message);
    }

    public void Warn(string message)
    {
        _logger.Warning("{Message}", message);
        LogEmitted?.Invoke(message);
    }

    public void Error(string message, Exception? ex = null)
    {
        if (ex is null)
        {
            _logger.Error("{Message}", message);
        }
        else
        {
            _logger.Error(ex, "{Message}", message);
        }

        LogEmitted?.Invoke(message + (ex is null ? "" : $" | {ex.GetType().Name}: {ex.Message}"));
    }
}

