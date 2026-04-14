using ResourceTranslator.Core;

namespace ResourceTranslator.Translators;

public sealed class TencentTranslatorProvider : ITranslatorProvider
{
    public const string Key = "tencent";

    public string ProviderKey => Key;

    public ITranslator Create(TranslatorProviderOptions options)
    {
        return new TencentTranslator(
            secretId: options.AccessKeyId,
            secretKey: options.AccessKeySecret,
            serviceUrl: options.ServiceUrl,
            maxConcurrentRequests: options.MaxConcurrentRequests);
    }
}

