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

        return new ApiSecrets(openAi);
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
