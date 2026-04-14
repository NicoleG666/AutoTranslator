using ResourceTranslator.Core;

namespace ResourceTranslator.Translators;

public interface ITranslatorProvider
{
    string ProviderKey { get; }

    ITranslator Create(TranslatorProviderOptions options);
}

