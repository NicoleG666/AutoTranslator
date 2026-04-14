using System;
using System.IO;
using System.Text.Json;

namespace AutoTranslator;

public static class UserSettingsStore
{
    private const string AppDataFolderName = "AutoTranslator";
    private const string LegacyAppDataFolderName = "ResourceTranslator";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string SettingsFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppDataFolderName,
            "settings.json");

    /// <summary>升级前旧版使用的路径（仅用于一次性迁移）。</summary>
    private static string LegacySettingsFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            LegacyAppDataFolderName,
            "settings.json");

    /// <summary>若新路径尚无配置文件，则从 <see cref="LegacySettingsFilePath"/> 复制一份（不删除旧文件）。</summary>
    private static void TryMigrateFromLegacy()
    {
        var path = SettingsFilePath;
        if (File.Exists(path))
            return;

        var legacy = LegacySettingsFilePath;
        if (!File.Exists(legacy))
            return;

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.Copy(legacy, path, overwrite: false);
        }
        catch
        {
            // ignore：迁移失败时仍走默认空配置
        }
    }

    public static UserSettings Load()
    {
        try
        {
            TryMigrateFromLegacy();
            var path = SettingsFilePath;
            if (!File.Exists(path))
                return new UserSettings();

            var json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<UserSettings>(json);
            return loaded ?? new UserSettings();
        }
        catch
        {
            return new UserSettings();
        }
    }

    public static void Save(UserSettings settings)
    {
        var dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsFilePath, json);
    }
}
