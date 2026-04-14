using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ResourceTranslator.Core;

namespace ResourceTranslator.Translators;

public sealed class AlibabaTranslator : ITranslator, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly string _accessKeyId;
    private readonly string _accessKeySecret;
    private readonly string _serviceUrl;
    private readonly int _maxConcurrentRequests;

    public AlibabaTranslator(
        string accessKeyId,
        string accessKeySecret,
        string serviceUrl = "http://mt.cn-hangzhou.aliyuncs.com/api/translate/web/ecommerce",
        int maxConcurrentRequests = 4)
    {
        if (string.IsNullOrWhiteSpace(accessKeyId))
            throw new ArgumentException("accessKeyId is required.", nameof(accessKeyId));
        if (string.IsNullOrWhiteSpace(accessKeySecret))
            throw new ArgumentException("accessKeySecret is required.", nameof(accessKeySecret));

        _accessKeyId = accessKeyId;
        _accessKeySecret = accessKeySecret;
        _serviceUrl = serviceUrl;
        _maxConcurrentRequests = Math.Max(1, maxConcurrentRequests);

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(60)
        };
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

        for (int i = 0; i < texts.Count; i++)
        {
            int index = i;
            string text = texts[index] ?? "";

            tasks.Add(Task.Run(async () =>
            {
                await semaphore.WaitAsync(cancellationToken);
                try
                {
                    results[index] = await TranslateOneAsync(text, fromLanguage, toLanguage, cancellationToken);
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

    private async Task<string> TranslateOneAsync(
        string sourceText,
        string fromLanguage,
        string toLanguage,
        CancellationToken cancellationToken)
    {
        // NOTE: API sample uses Scene="title". RC 文本更接近“标题/短句”，MVP 使用该值。
        var bodyObj = new Dictionary<string, object?>
        {
            ["FormatType"] = "text",
            ["SourceLanguage"] = fromLanguage,
            ["TargetLanguage"] = toLanguage,
            ["SourceText"] = sourceText,
            ["Scene"] = "title"
        };

        string body = JsonSerializer.Serialize(bodyObj);

        var requestUri = new Uri(_serviceUrl);
        string method = "POST";
        string accept = "application/json";
        // Must match the Content-Type header HttpClient sends (semicolon + space before charset).
        string contentType = "application/json; charset=utf-8";
        string nonce = Guid.NewGuid().ToString();
        string version = "2019-01-02";
        string date = ToGmtString(DateTime.UtcNow);

        byte[] bodyMd5Bytes = MD5.HashData(Encoding.UTF8.GetBytes(body));
        string bodyMd5Base64 = Convert.ToBase64String(bodyMd5Bytes);

        // Follow the sample Sender.sendPost: stringToSign ends with path (= realUrl.getFile()).
        // If your environment requires exact resourceStringToSign handling, adjust accordingly.
        string path = requestUri.AbsolutePath;
        string stringToSign =
            method + "\n" +
            accept + "\n" +
            bodyMd5Base64 + "\n" +
            contentType + "\n" +
            date + "\n" +
            "x-acs-signature-method:HMAC-SHA1\n" +
            "x-acs-signature-nonce:" + nonce + "\n" +
            "x-acs-version:" + version + "\n" +
            path;

        string signature = ComputeHmacSha1Base64(stringToSign, _accessKeySecret);
        string authHeader = "acs " + _accessKeyId + ":" + signature;

        using var req = new HttpRequestMessage(HttpMethod.Post, _serviceUrl);
        req.Headers.TryAddWithoutValidation("Accept", accept);
        req.Headers.TryAddWithoutValidation("Date", date);
        req.Headers.TryAddWithoutValidation("Host", requestUri.Host);
        req.Headers.TryAddWithoutValidation("Authorization", authHeader);
        req.Headers.TryAddWithoutValidation("x-acs-signature-nonce", nonce);
        req.Headers.TryAddWithoutValidation("x-acs-signature-method", "HMAC-SHA1");
        req.Headers.TryAddWithoutValidation("x-acs-version", version);

        req.Content = new StringContent(body, Encoding.UTF8, "application/json");

        // Content-MD5 must be on content headers; request headers are not sent for this name and the
        // server builds stringToSign with an empty MD5 line -> SignatureDoesNotMatch.
        req.Content.Headers.ContentMD5 = bodyMd5Bytes;
        req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")
        {
            CharSet = "utf-8"
        };

        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        string json = await resp.Content.ReadAsStringAsync(cancellationToken);

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Alibaba MT failed: status={(int)resp.StatusCode}, body={json}");

        // Expected response shape (from docs search):
        // {
        //   "Code": 200,
        //   "Data": { "Translated": "..." }
        // }
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("Data", out var dataElem) &&
            dataElem.TryGetProperty("Translated", out var translatedElem))
        {
            return translatedElem.GetString() ?? "";
        }

        // Fallback: sometimes other field names are used.
        foreach (var key in new[] { "Translated", "translated", "Translation", "translatedText" })
        {
            if (doc.RootElement.TryGetProperty(key, out var e))
                return e.GetString() ?? "";
        }

        throw new InvalidOperationException("Alibaba MT response missing Data.Translated. Raw=" + json);
    }

    private static string ComputeHmacSha1Base64(string data, string key)
    {
        byte[] keyBytes = Encoding.UTF8.GetBytes(key);
        byte[] dataBytes = Encoding.UTF8.GetBytes(data);

        using var hmac = new HMACSHA1(keyBytes);
        byte[] raw = hmac.ComputeHash(dataBytes);
        return Convert.ToBase64String(raw);
    }

    private static string ToGmtString(DateTime utc)
    {
        // Match the doc "E, dd MMM yyyy HH:mm:ss z" (Locale.UK, GMT)
        // Example: "Mon, 23 Mar 2026 21:04:00 GMT"
        return utc.ToString("ddd, dd MMM yyyy HH:mm:ss 'GMT'", CultureInfo.GetCultureInfo("en-US"));
    }

    public void Dispose() => _httpClient.Dispose();
}

