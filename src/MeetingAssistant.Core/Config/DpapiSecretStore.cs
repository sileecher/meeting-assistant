using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MeetingAssistant.Core.Config;

public interface ISecretStore
{
    ApiSecrets Load();
    void Save(ApiSecrets secrets);
}

public sealed record ApiSecrets(string? SonioxApiKey, string? OpenAiApiKey);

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
        string? soniox = null;
        string? openAi = null;

        if (File.Exists(_secretsPath))
        {
            try
            {
                var encrypted = File.ReadAllBytes(_secretsPath);
                var plain = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
                var stored = JsonSerializer.Deserialize<ApiSecrets>(Encoding.UTF8.GetString(plain));
                soniox = stored?.SonioxApiKey;
                openAi = stored?.OpenAiApiKey;
            }
            catch (CryptographicException)
            {
                // Corrupt or different-user secret file; fall back to environment variables.
            }
        }

        soniox = string.IsNullOrWhiteSpace(soniox) ? Environment.GetEnvironmentVariable("SONIOX_API_KEY") : soniox;
        openAi = string.IsNullOrWhiteSpace(openAi) ? Environment.GetEnvironmentVariable("OPENAI_API_KEY") : openAi;

        return new ApiSecrets(soniox, openAi);
    }

    public void Save(ApiSecrets secrets)
    {
        var dir = Path.GetDirectoryName(_secretsPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(secrets);
        var plain = Encoding.UTF8.GetBytes(json);
        var encrypted = ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_secretsPath, encrypted);
    }
}
