using ResourceTranslator.Core;

namespace ResourceTranslator.Translators;

/// <summary>LM Studio 本地服务（OpenAI 兼容 Chat Completions）。</summary>
public sealed class LmStudioTranslatorProvider : ITranslatorProvider
{
    public const string Key = "lmstudio";

    public string ProviderKey => Key;

    public ITranslator Create(TranslatorProviderOptions options) =>
        new OpenAiCompatibleChatTranslator(
            serviceBaseUrl: options.ServiceUrl,
            model: options.LocalLlmModel,
            apiKey: string.IsNullOrWhiteSpace(options.LocalLlmApiKey) ? null : options.LocalLlmApiKey,
            maxConcurrentRequests: options.MaxConcurrentRequests);
}
