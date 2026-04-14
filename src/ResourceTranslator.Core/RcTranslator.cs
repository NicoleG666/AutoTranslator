using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ResourceTranslator.Core;

public static class RcTranslator
{
    private sealed record RcStringLiteral(int StartIndexInclusive, int EndIndexInclusive, string Inner);

    private sealed record RcInnerToken(string Value, bool IsTranslatable);

    public static async Task<string> TranslateRcAsync(
        string rcText,
        ITranslator translator,
        ResourceTranslationJobSettings settings,
        IAppLogger logger,
        CancellationToken cancellationToken)
    {
        var literals = ExtractDoubleQuotedStringLiterals(rcText);
        if (literals.Count == 0)
        {
            logger.Info("RC: 未发现双引号字符串字面量，跳过翻译。");
            return rcText;
        }

        // Tokenize each literal inner first; translate translatable segments with caching.
        var translatedLiterals = new List<(RcStringLiteral Literal, string TranslatedInner)>(literals.Count);
        var segmentCache = new Dictionary<string, string>(StringComparer.Ordinal);

        // Gather all translatable segments (dedupe for fewer requests).
        var allSegments = new HashSet<string>(StringComparer.Ordinal);
        var tokenizedByLiteral = new Dictionary<RcStringLiteral, List<RcInnerToken>>(literals.Count);

        foreach (var lit in literals)
        {
            var tokens = TokenizeInner(lit.Inner);
            tokenizedByLiteral[lit] = tokens;

            foreach (var t in tokens)
            {
                if (!t.IsTranslatable) continue;
                if (!IsProbablyTranslatable(t.Value)) continue;
                allSegments.Add(t.Value);
            }
        }

        logger.Info($"RC: 发现可翻译片段数量 {allSegments.Count}（已去重）。");

        var remaining = allSegments.ToList();
        for (int offset = 0; offset < remaining.Count; offset += settings.TranslationBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batch = remaining.Skip(offset).Take(settings.TranslationBatchSize).ToList();
            var toTranslate = batch.Where(s => !segmentCache.ContainsKey(s)).ToList();
            if (toTranslate.Count == 0) continue;

            logger.Info($"RC: 请求翻译批次 {offset / settings.TranslationBatchSize + 1}，条数 {toTranslate.Count}。");
            var translated = await translator.TranslateBatchAsync(
                toTranslate,
                settings.FromLanguage,
                settings.ToLanguage,
                cancellationToken);

            if (translated.Count != toTranslate.Count)
                throw new InvalidOperationException("Translator returned mismatched batch size.");

            for (int i = 0; i < toTranslate.Count; i++)
                segmentCache[toTranslate[i]] = translated[i] ?? "";
        }

        // Rebuild RC by replacing literal inners in order.
        var sb = new StringBuilder(rcText.Length + 128);
        int last = 0;

        foreach (var lit in literals.OrderBy(l => l.StartIndexInclusive))
        {
            cancellationToken.ThrowIfCancellationRequested();

            sb.Append(rcText, last, lit.StartIndexInclusive - last);
            sb.Append('"');

            var tokens = tokenizedByLiteral[lit];
            var translatedInner = BuildTranslatedInner(tokens, segmentCache);
            sb.Append(translatedInner);
            sb.Append('"');

            last = lit.EndIndexInclusive + 1;
        }

        if (last < rcText.Length)
            sb.Append(rcText, last, rcText.Length - last);

        return sb.ToString();
    }

    private static string BuildTranslatedInner(List<RcInnerToken> tokens, Dictionary<string, string> cache)
    {
        var sb = new StringBuilder();
        foreach (var t in tokens)
        {
            if (!t.IsTranslatable)
            {
                sb.Append(t.Value);
                continue;
            }

            if (!IsProbablyTranslatable(t.Value))
            {
                sb.Append(t.Value);
                continue;
            }

            if (cache.TryGetValue(t.Value, out var translated))
                sb.Append(EscapeRcStringInner(translated));
            else
                sb.Append(t.Value);
        }
        return sb.ToString();
    }

    private static bool IsProbablyTranslatable(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        // MVP: skip segments that are pure punctuation/symbols/numbers-only.
        return value.Any(char.IsLetterOrDigit);
    }

    private static IReadOnlyList<RcStringLiteral> ExtractDoubleQuotedStringLiterals(string rcText)
    {
        var literals = new List<RcStringLiteral>();
        for (int i = 0; i < rcText.Length; i++)
        {
            if (rcText[i] != '"') continue;
            if (IsQuoteEscapedByBackslashes(rcText, i)) continue;

            int start = i;
            int backslashCount = 0;
            bool foundEnd = false;

            for (int j = i + 1; j < rcText.Length; j++)
            {
                char c = rcText[j];
                if (c == '\\')
                {
                    backslashCount++;
                    continue;
                }

                if (c == '"')
                {
                    if (backslashCount % 2 == 0)
                    {
                        int end = j;
                        string inner = rcText.Substring(start + 1, end - start - 1);
                        literals.Add(new RcStringLiteral(start, end, inner));
                        i = end; // move outer loop
                        foundEnd = true;
                        break;
                    }
                }

                backslashCount = 0;
            }

            if (!foundEnd)
                break; // Unbalanced quotes; stop.
        }

        return literals;
    }

    private static bool IsQuoteEscapedByBackslashes(string s, int quoteIndex)
    {
        int count = 0;
        for (int i = quoteIndex - 1; i >= 0 && s[i] == '\\'; i--)
            count++;
        return count % 2 == 1;
    }

    private static List<RcInnerToken> TokenizeInner(string inner)
    {
        var tokens = new List<RcInnerToken>();
        var text = new StringBuilder();

        int i = 0;
        while (i < inner.Length)
        {
            char c = inner[i];
            if (c != '\\')
            {
                text.Append(c);
                i++;
                continue;
            }

            // Flush pending translatable text.
            if (text.Length > 0)
            {
                tokens.Add(new RcInnerToken(text.ToString(), IsTranslatable: true));
                text.Clear();
            }

            int start = i;
            if (TryConsumeEscapeToken(inner, ref i))
            {
                tokens.Add(new RcInnerToken(inner.Substring(start, i - start), IsTranslatable: false));
            }
            else
            {
                // Fallback: preserve "\" + next char as-is.
                if (i + 1 < inner.Length) i += 2;
                else i += 1;
                tokens.Add(new RcInnerToken(inner.Substring(start, i - start), IsTranslatable: false));
            }
        }

        if (text.Length > 0)
            tokens.Add(new RcInnerToken(text.ToString(), IsTranslatable: true));

        return tokens;
    }

    private static bool TryConsumeEscapeToken(string inner, ref int i)
    {
        if (i >= inner.Length - 1) return false;

        char n = inner[i + 1];
        switch (n)
        {
            case 't':
            case 'n':
            case 'r':
            case '\\':
            case '"':
            case '\'':
                i += 2;
                return true;
        }

        if (n == 'x')
        {
            if (i + 3 < inner.Length && IsHex(inner[i + 2]) && IsHex(inner[i + 3]))
            {
                i += 4;
                return true;
            }
        }

        if (n == 'u')
        {
            if (i + 5 < inner.Length &&
                IsHex(inner[i + 2]) && IsHex(inner[i + 3]) && IsHex(inner[i + 4]) && IsHex(inner[i + 5]))
            {
                i += 6;
                return true;
            }
        }

        if (n == 'U')
        {
            if (i + 9 < inner.Length &&
                IsHex(inner[i + 2]) && IsHex(inner[i + 3]) && IsHex(inner[i + 4]) && IsHex(inner[i + 5]) &&
                IsHex(inner[i + 6]) && IsHex(inner[i + 7]) && IsHex(inner[i + 8]) && IsHex(inner[i + 9]))
            {
                i += 10;
                return true;
            }
        }

        // Octal escape: \377 (1-3 octal digits).
        if (n >= '0' && n <= '7')
        {
            int j = i + 1;
            int digits = 0;
            while (j < inner.Length && digits < 3 && inner[j] >= '0' && inner[j] <= '7')
            {
                j++;
                digits++;
            }
            i = j;
            return true;
        }

        return false;
    }

    private static bool IsHex(char c) =>
        (c >= '0' && c <= '9') ||
        (c >= 'a' && c <= 'f') ||
        (c >= 'A' && c <= 'F');

    private static string EscapeRcStringInner(string value)
    {
        // Ensure translated content stays a valid RC string literal.
        // (We keep the surrounding quotes managed by the caller.)
        value = value.Replace("\r\n", "\\n", StringComparison.Ordinal)
                     .Replace("\n", "\\n", StringComparison.Ordinal)
                     .Replace("\r", "\\n", StringComparison.Ordinal);

        value = value.Replace("\\", "\\\\", StringComparison.Ordinal);
        value = value.Replace("\"", "\\\"", StringComparison.Ordinal);
        return value;
    }
}

