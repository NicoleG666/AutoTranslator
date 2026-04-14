using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ResourceTranslator.Core;

namespace ResourceTranslator.Translators;

/// <summary>
/// OpenAI 兼容 Chat Completions（LM Studio、Ollama 等本地服务）。
/// </summary>
public sealed class OpenAiCompatibleChatTranslator : ITranslator, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly string _chatCompletionsUrl;
    private readonly string _model;
    private readonly int _maxConcurrentRequests;

    public OpenAiCompatibleChatTranslator(
        string serviceBaseUrl,
        string model,
        string? apiKey = null,
        int maxConcurrentRequests = 4)
    {
        if (string.IsNullOrWhiteSpace(serviceBaseUrl))
            throw new ArgumentException("服务地址不能为空。", nameof(serviceBaseUrl));
        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("模型名称不能为空。", nameof(model));

        _chatCompletionsUrl = NormalizeChatCompletionsUrl(serviceBaseUrl.Trim());
        _model = model.Trim();
        _maxConcurrentRequests = Math.Max(1, maxConcurrentRequests);

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        string? key = apiKey?.Trim();
        if (!string.IsNullOrEmpty(key))
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    internal static string NormalizeChatCompletionsUrl(string baseUrl)
    {
        var t = baseUrl.TrimEnd('/');
        if (t.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return t;
        if (t.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            return t + "/chat/completions";
        return t + "/v1/chat/completions";
    }

    public Task<IReadOnlyList<string>> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string fromLanguage,
        string toLanguage,
        CancellationToken cancellationToken)
    {
        if (texts.Count == 0)
            return Task.FromResult((IReadOnlyList<string>)Array.Empty<string>());

        return TranslateBatchInternalAsync(texts, fromLanguage, toLanguage, cancellationToken);
    }

    private async Task<IReadOnlyList<string>> TranslateBatchInternalAsync(
        IReadOnlyList<string> texts,
        string fromLanguage,
        string toLanguage,
        CancellationToken cancellationToken)
    {
        using var semaphore = new SemaphoreSlim(_maxConcurrentRequests, _maxConcurrentRequests);
        var results = new string[texts.Count];
        var tasks = new List<Task>(texts.Count);

        string systemPrompt = BuildSystemPrompt(fromLanguage, toLanguage);

        for (int i = 0; i < texts.Count; i++)
        {
            int index = i;
            string text = texts[index] ?? "";

            tasks.Add(Task.Run(async () =>
            {
                await semaphore.WaitAsync(cancellationToken);
                try
                {
                    results[index] = string.IsNullOrEmpty(text)
                        ? text
                        : await TranslateOneAsync(
                            text,
                            systemPrompt,
                            toLanguage,
                            cancellationToken);
                }
                finally
                {
                    semaphore.Release();
                }
            }, cancellationToken));
        }

        await Task.WhenAll(tasks);
        return results;
    }

    private static string BuildSystemPrompt(string fromLanguage, string toLanguage)
    {
        if (toLanguage.Contains("zh", StringComparison.OrdinalIgnoreCase))
        {
            return """
                你是 Windows / 软件资源（RC）里的界面字符串翻译器，将用户消息中的内容译为简体中文。

                必须严格遵守：
                1) 回复中只能出现译文本身，禁止任何其它内容：不要解释、前言、后缀、标题、列表、Markdown、代码块；不要用引号把整句包起来。
                2) 保持与输入一致的版式：换行、行首行尾空格、制表符、分段方式不要擅自增删或合并。
                3) 不要翻译或移动占位符与格式标记，须在正确位置原样保留，例如：%s、%d、%1、{0}、{name}、\n、\t、&（菜单快捷键字母前的 &）等。
                4) 若几乎没有可译文字（纯数字、纯符号等），原样返回输入。

                违反以上任一条视为错误输出。
                """;
        }

        return $@"You translate software UI strings embedded in Windows resource (RC) files from {fromLanguage} to {toLanguage}.

Rules:
1) Reply with the translated text ONLY. No explanations, preambles, markdown, lists, code fences, or wrapping quotes around the whole string.
2) Preserve the input layout: line breaks, leading/trailing spaces, tabs, and segmentation — do not merge, split, or reflow unless the source clearly uses line breaks only as soft wrap.
3) Do not translate or move placeholders/format markers; keep them in place exactly, e.g. %s, %d, {{0}}, \\n, \\t, and & for menu accelerators.
4) If there is nothing meaningful to translate (digits/symbols only), return the input unchanged.

Any extra text beyond the translation is wrong.
";
    }

    private static string BuildUserMessage(string sourceText, string toLanguage)
    {
        // 与用户消息再次强调，减轻部分本地模型忽略 system 的情况
        if (toLanguage.Contains("zh", StringComparison.OrdinalIgnoreCase))
        {
            return $"""
                下列为一条待翻译的界面字符串。请只输出译文，不要输出任何其它字符。

                ---BEGIN---
                {sourceText}
                ---END---
                """;
        }

        return $@"The following is one UI string to translate. Output the translation ONLY, with no other characters.

---BEGIN---
{sourceText}
---END---
";
    }

    private async Task<string> TranslateOneAsync(
        string sourceText,
        string systemPrompt,
        string toLanguage,
        CancellationToken cancellationToken)
    {
        var body = new ChatCompletionRequest(
            Model: _model,
            Messages:
            [
                new ChatMessage("system", systemPrompt),
                new ChatMessage("user", BuildUserMessage(sourceText, toLanguage))
            ],
            Temperature: 0.1,
            Stream: false);

        string json = JsonSerializer.Serialize(body, JsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync(_chatCompletionsUrl, content, cancellationToken);
        string respText = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"本地模型请求失败 ({(int)response.StatusCode}): {Truncate(respText, 500)}");

        using var doc = JsonDocument.Parse(respText);
        var root = doc.RootElement;

        if (root.TryGetProperty("error", out var err))
        {
            string msg = err.TryGetProperty("message", out var m) ? m.GetString() ?? err.ToString() : err.ToString();
            throw new InvalidOperationException($"本地模型返回错误：{msg}");
        }

        if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            throw new InvalidOperationException($"本地模型响应缺少 choices：{Truncate(respText, 400)}");

        var first = choices[0];
        if (!first.TryGetProperty("message", out var message))
            throw new InvalidOperationException($"本地模型响应格式异常：{Truncate(respText, 400)}");

        if (!message.TryGetProperty("content", out var contentEl))
            throw new InvalidOperationException("本地模型响应缺少 message.content。");

        string? translated = contentEl.GetString();
        if (translated is null)
            throw new InvalidOperationException("本地模型返回空 content。");

        translated = translated.Trim();
        if (translated.Length == 0)
            throw new InvalidOperationException("本地模型返回空白译文。");

        return translated;
    }

    private static string Truncate(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= max)
            return s;
        return s[..max] + "…";
    }

    private sealed record ChatMessage(string Role, string Content);

    private sealed record ChatCompletionRequest(
        string Model,
        IReadOnlyList<ChatMessage> Messages,
        double Temperature,
        bool Stream);

    public void Dispose() => _httpClient.Dispose();
}
