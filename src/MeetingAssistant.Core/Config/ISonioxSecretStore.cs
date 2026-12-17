namespace MeetingAssistant.Core.Config;

/// <summary>
/// Separate, versioned secret store for opt-in Soniox Async credentials.
/// Saving or deleting this credential never touches OpenAI credentials or legacy secrets.dpapi.
/// </summary>
public interface ISonioxSecretStore
{
    string? LoadSonioxAsyncApiKey();
    void SaveSonioxAsyncApiKey(string? apiKey);
    void ClearSonioxAsyncApiKey();
    bool HasSonioxAsyncApiKey();
}
