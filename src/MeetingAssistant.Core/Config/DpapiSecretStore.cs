using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MeetingAssistant.Core.Config;

public interface ISecretStore
{
    ApiSecrets Load();
    void Save(ApiSecrets secrets);
}

public sealed record ApiSecrets(string? OpenAiApiKey);

internal sealed record VersionedSonioxAsyncSecret(int SchemaVersion, string? SonioxAsyncApiKey);

/// <summary>
/// Encrypts API keys using Windows DPAPI (CurrentUser scope) and falls back to environment variables.
/// </summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private readonly string _secretsPath;

    public DpapiSecretStore(AppSettings settings)
    {
        _secretsPath = settings.SecretsPath;
    }

    public ApiSecrets Load()
    {
        // Explicit offline sessions must not discover credentials from the host or repository.
        if (Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE") == "1") return new ApiSecrets(null);
        string? openAi = null;

        if (File.Exists(_secretsPath))
        {
            try
            {
                var encrypted = File.ReadAllBytes(_secretsPath);
                var plain = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
                try
                {
                    using var document = JsonDocument.Parse(plain);
                    openAi = document.RootElement.TryGetProperty("OpenAiApiKey", out var key) ? key.GetString() : null;
                    // Targeted legacy migration: never inspect the obsolete credential value.
                    if (document.RootElement.TryGetProperty("SonioxApiKey", out _))
                        Save(new ApiSecrets(openAi));
                }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            catch (CryptographicException)
            {
                // Corrupt or different-user secret file; fall back to environment variables.
            }
        }

        openAi = string.IsNullOrWhiteSpace(openAi) ? Environment.GetEnvironmentVariable("OPENAI_API_KEY") : openAi;
        openAi = string.IsNullOrWhiteSpace(openAi) ? TryReadOpenAiKeyFromDotEnv() : openAi;

        return new ApiSecrets(openAi);
    }

    /// <summary>
    /// Searches upward from AppContext.BaseDirectory and Environment.CurrentDirectory for a local .env file
    /// containing OPENAI_API_KEY. Never logs or discloses the key value.
    /// </summary>
    internal static string? TryReadOpenAiKeyFromDotEnv(params string[] searchRoots)
    {
        var roots = searchRoots.Length > 0
            ? searchRoots
            : new[] { AppContext.BaseDirectory, Environment.CurrentDirectory };

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            var dir = new DirectoryInfo(Path.GetFullPath(root));
            for (int depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
            {
                if (!visited.Add(dir.FullName))
                    continue;
                var envPath = Path.Combine(dir.FullName, ".env");
                if (!File.Exists(envPath))
                    continue;
                var found = ParseDotEnvKey(envPath, "OPENAI_API_KEY");
                if (!string.IsNullOrWhiteSpace(found))
                    return found;
            }
        }
        return null;
    }

    internal static string? ParseDotEnvKey(string path, string keyName)
    {
        try
        {
            foreach (var rawLine in File.ReadLines(path))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;
                if (line.StartsWith("export ", StringComparison.Ordinal))
                    line = line[7..].TrimStart();
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                var name = line[..eq].Trim();
                if (!string.Equals(name, keyName, StringComparison.Ordinal))
                    continue;
                var value = line[(eq + 1)..].Trim();
                if (value.Length >= 2 &&
                    ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
                {
                    value = value[1..^1];
                }
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
        }
        catch
        {
            // Ignore unreadable .env files; caller treats key as not configured.
        }
        return null;
    }

    public void Save(ApiSecrets secrets)
    {
        var dir = Path.GetDirectoryName(_secretsPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(secrets);
        var plain = Encoding.UTF8.GetBytes(json);
        var encrypted = ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser);
        var temporary = _secretsPath + ".tmp";
        try { File.WriteAllBytes(temporary, encrypted); File.Move(temporary, _secretsPath, true); }
        finally { CryptographicOperations.ZeroMemory(plain); File.Delete(temporary); }
    }
}

/// <summary>
/// Encrypts the opt-in Soniox Async API key in a separate, versioned Windows DPAPI CurrentUser file.
/// Never revives legacy "SonioxApiKey" inside secrets.dpapi and never modifies OpenAI credentials.
/// Respects MEETING_ASSISTANT_OFFLINE=1 by returning null without accessing disk or environment.
/// </summary>
public sealed class DpapiSonioxSecretStore : ISonioxSecretStore
{
    private const int CurrentSchemaVersion = 2;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MeetingAssistant.SonioxAsync.v2");
    private readonly string _sonioxSecretsPath;

    public DpapiSonioxSecretStore(AppSettings settings)
    {
        _sonioxSecretsPath = settings.SonioxSecretsPath;
    }

    public string? LoadSonioxAsyncApiKey()
    {
        if (Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE") == "1")
            return null;

        if (File.Exists(_sonioxSecretsPath))
        {
            try
            {
                var encrypted = File.ReadAllBytes(_sonioxSecretsPath);
                var plain = ProtectedData.Unprotect(encrypted, optionalEntropy: Entropy, DataProtectionScope.CurrentUser);
                try
                {
                    using var doc = JsonDocument.Parse(plain);
                    if (doc.RootElement.TryGetProperty("SchemaVersion", out var ver) &&
                        ver.ValueKind == JsonValueKind.Number &&
                        ver.GetInt32() == CurrentSchemaVersion &&
                        doc.RootElement.TryGetProperty("SonioxAsyncApiKey", out var keyProp))
                    {
                        var val = keyProp.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                            return val.Trim();
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            catch (CryptographicException)
            {
                // Corrupt or different-user secret file.
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    public bool HasSonioxAsyncApiKey() => !string.IsNullOrWhiteSpace(LoadSonioxAsyncApiKey());

    public void SaveSonioxAsyncApiKey(string? apiKey)
    {
        var trimmed = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        if (trimmed is null)
        {
            ClearSonioxAsyncApiKey();
            return;
        }

        var dir = Path.GetDirectoryName(_sonioxSecretsPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var payload = new VersionedSonioxAsyncSecret(CurrentSchemaVersion, trimmed);
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        var encrypted = ProtectedData.Protect(plain, optionalEntropy: Entropy, DataProtectionScope.CurrentUser);
        var temp = _sonioxSecretsPath + ".tmp";
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, _sonioxSecretsPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    public void ClearSonioxAsyncApiKey()
    {
        if (File.Exists(_sonioxSecretsPath))
            File.Delete(_sonioxSecretsPath);
    }
}
