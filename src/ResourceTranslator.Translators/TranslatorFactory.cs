using System;
using System.Collections.Generic;
using System.Linq;
using ResourceTranslator.Core;

namespace ResourceTranslator.Translators;

public sealed class TranslatorFactory
{
    private readonly Dictionary<string, ITranslatorProvider> _providers;

    public TranslatorFactory(IEnumerable<ITranslatorProvider>? providers = null)
    {
        var builtIn = providers?.ToList() ?? new List<ITranslatorProvider>
        {
            new AlibabaTranslatorProvider(),
            new TencentTranslatorProvider(),
            new LmStudioTranslatorProvider()
        };

        _providers = builtIn.ToDictionary(
            p => p.ProviderKey,
            p => p,
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> ProviderKeys =>
        _providers.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();

    public ITranslator Create(TranslatorProviderOptions options)
    {
        if (!_providers.TryGetValue(options.ProviderKey, out var provider))
            throw new InvalidOperationException($"Unsupported translator provider: {options.ProviderKey}");

        return provider.Create(options);
    }
}

