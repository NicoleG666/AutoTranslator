using ResourceTranslator.Core;

namespace ResourceTranslator.Translators;

public sealed class AlibabaTranslatorProvider : ITranslatorProvider
{
    public const string Key = "alibaba";

    public string ProviderKey => Key;

    public ITranslator Create(TranslatorProviderOptions options)
    {
        return new AlibabaTranslator(
            accessKeyId: options.AccessKeyId,
            accessKeySecret: options.AccessKeySecret,
            serviceUrl: options.ServiceUrl,
            maxConcurrentRequests: options.MaxConcurrentRequests);
    }
}

