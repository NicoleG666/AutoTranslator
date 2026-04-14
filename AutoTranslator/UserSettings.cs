using System.Text.Json.Serialization;
using ResourceTranslator.Translators;

namespace AutoTranslator;

/// <summary>
/// 用户可持久化配置（保存在本机 LocalApplicationData，不上传）。
/// </summary>
public sealed class UserSettings
{
    [JsonPropertyName("resourceHackerPath")]
    public string ResourceHackerPath { get; set; } = "";

    [JsonPropertyName("translatorProviderKey")]
    public string TranslatorProviderKey { get; set; } = AlibabaTranslatorProvider.Key;

    [JsonPropertyName("accessKeyId")]
    public string AccessKeyId { get; set; } = "";

    [JsonPropertyName("accessKeySecret")]
    public string AccessKeySecret { get; set; } = "";

    [JsonPropertyName("lmStudioBaseUrl")]
    public string LmStudioBaseUrl { get; set; } = "";

    [JsonPropertyName("lmStudioModel")]
    public string LmStudioModel { get; set; } = "";

    [JsonPropertyName("lmStudioApiKey")]
    public string LmStudioApiKey { get; set; } = "";
}
