namespace ResourceTranslator.Translators;

public sealed record TranslatorProviderOptions(
    string ProviderKey,
    string ServiceUrl,
    string AccessKeyId,
    string AccessKeySecret,
    int MaxConcurrentRequests = 4,
    string LocalLlmModel = "",
    string LocalLlmApiKey = "");

