using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ResourceTranslator.Core;

namespace ResourceTranslator.Translators;

public sealed class TencentTranslator : ITranslator, IDisposable
{
    private const string DefaultServiceUrl = "https://tmt.tencentcloudapi.com";
    private const string ServiceName = "tmt";
    private const string ActionName = "TextTranslate";
    private const string Version = "2018-03-21";
    private const string Region = "ap-guangzhou";
    private readonly HttpClient _httpClient;
    private readonly string _secretId;
    private readonly string _secretKey;
    private readonly Uri _serviceUri;
    private readonly int _maxConcurrentRequests;

    public TencentTranslator(
        string secretId,
        string secretKey,
        string serviceUrl = DefaultServiceUrl,
        int maxConcurrentRequests = 4)
    {
        if (string.IsNullOrWhiteSpace(secretId))
            throw new ArgumentException("secretId is required.", nameof(secretId));
        if (string.IsNullOrWhiteSpace(secretKey))
            throw new ArgumentException("secretKey is required.", nameof(secretKey));

        _secretId = secretId;
        _secretKey = secretKey;
        _serviceUri = BuildServiceUri(serviceUrl);
        _maxConcurrentRequests = Math.Max(1, maxConcurrentRequests);
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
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
        var payloadObj = new Dictionary<string, object?>
        {
            ["SourceText"] = sourceText,
            ["Source"] = fromLanguage,
            ["Target"] = toLanguage,
            ["ProjectId"] = 0
        };
        string payload = JsonSerializer.Serialize(payloadObj);
        string host = _serviceUri.Host;
        string timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        string date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        string canonicalHeaders =
            "content-type:application/json; charset=utf-8\n" +
            $"host:{host}\n" +
            "x-tc-action:texttranslate\n";
        string signedHeaders = "content-type;host;x-tc-action";
        string hashedPayload = Sha256Hex(payload);
        string canonicalRequest =
            "POST\n" +
            "/\n" +
            "\n" +
            canonicalHeaders + "\n" +
            signedHeaders + "\n" +
            hashedPayload;

        string credentialScope = $"{date}/{ServiceName}/tc3_request";
        string stringToSign =
            "TC3-HMAC-SHA256\n" +
            timestamp + "\n" +
            credentialScope + "\n" +
            Sha256Hex(canonicalRequest);

        byte[] secretDate = HmacSha256(Encoding.UTF8.GetBytes("TC3" + _secretKey), date);
        byte[] secretService = HmacSha256(secretDate, ServiceName);
        byte[] secretSigning = HmacSha256(secretService, "tc3_request");
        string signature = ToHex(HmacSha256(secretSigning, stringToSign));

        string authorization =
            $"TC3-HMAC-SHA256 Credential={_secretId}/{credentialScope}, " +
            $"SignedHeaders={signedHeaders}, Signature={signature}";

        using var req = new HttpRequestMessage(HttpMethod.Post, _serviceUri);
        req.Headers.TryAddWithoutValidation("Authorization", authorization);
        req.Headers.TryAddWithoutValidation("Host", host);
        req.Headers.TryAddWithoutValidation("X-TC-Action", ActionName);
        req.Headers.TryAddWithoutValidation("X-TC-Version", Version);
        req.Headers.TryAddWithoutValidation("X-TC-Timestamp", timestamp);
        req.Headers.TryAddWithoutValidation("X-TC-Region", Region);
        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")
        {
            CharSet = "utf-8"
        };

        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        string json = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Tencent MT failed: status={(int)resp.StatusCode}, body={json}");

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("Response", out var responseObj))
        {
            if (responseObj.TryGetProperty("TargetText", out var targetText))
                return targetText.GetString() ?? "";

            if (responseObj.TryGetProperty("Error", out var errorObj))
                throw new InvalidOperationException("Tencent MT error: " + errorObj.GetRawText());
        }

        throw new InvalidOperationException("Tencent MT response missing Response.TargetText. Raw=" + json);
    }

    private static Uri BuildServiceUri(string serviceUrl)
    {
        string url = string.IsNullOrWhiteSpace(serviceUrl) ? DefaultServiceUrl : serviceUrl.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }

        var uri = new Uri(url, UriKind.Absolute);
        if (!string.IsNullOrEmpty(uri.AbsolutePath) && uri.AbsolutePath != "/")
            return new Uri(uri.GetLeftPart(UriPartial.Authority), UriKind.Absolute);
        return uri;
    }

    private static string Sha256Hex(string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return ToHex(hash);
    }

    private static byte[] HmacSha256(byte[] key, string message)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(message));
    }

    private static string ToHex(byte[] bytes)
    {
        return string.Concat(bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }

    public void Dispose() => _httpClient.Dispose();
}

