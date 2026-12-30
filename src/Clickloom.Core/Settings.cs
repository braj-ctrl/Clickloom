using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Clickloom.Core;

/// <summary>Model names can be changed in Settings, because these services rename theirs often.</summary>
public sealed class Settings
{
    public string Model { get; set; } = "Bonsai 4B";
    public string Browser { get; set; } = "chrome";
    public Dictionary<string, string> ModelNames { get; set; } = new() { ["Claude"] = "claude-opus-5-6", ["DeepSeek"] = "deepseek-flash", ["Gemini"] = "gemini-3.8-flash" };
    /// <summary>API keys, encrypted by Windows for this user account.</summary>
    public Dictionary<string, string> Keys { get; set; } = [];

    public static readonly string[] Cloud = ["Claude", "DeepSeek", "Gemini"];
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clickloom");
    static string FilePath => Path.Combine(DataDir, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    [SupportedOSPlatform("windows")]
    public void SetKey(string service, string key)
    {
        if (key.Length == 0) Keys.Remove(service);
        else Keys[service] = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
    }

    [SupportedOSPlatform("windows")]
    public string? GetKey(string service)
    {
        if (!Keys.TryGetValue(service, out var v)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(v), null, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { return null; }
    }

    public static IModel CloudModel(HttpClient http, string service, string name, string key) => service switch
    {
        "Claude" => new ClaudeModel(key, name),
        "DeepSeek" => new OpenAiFormatModel(http, "https://api.deepseek.com", name, key, JsonMode.Object),
        "Gemini" => new OpenAiFormatModel(http, "https://generativelanguage.googleapis.com/v1beta/openai", name, key, JsonMode.Schema),
        _ => throw new ArgumentException("Unknown service: " + service),
    };
}
