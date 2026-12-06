using Whisper.net;
using Whisper.net.LibraryLoader;

namespace MeetingAssistant.Core.Providers;

/// <summary>GPU is disabled after native initialization failed on the acceptance host.</summary>
internal static class LocalRuntime
{
    internal static bool ShouldUseGpu(string requested, bool gpuAvailable) => false;
    internal static (WhisperFactory Factory, bool Gpu) Load(string path, string requested, Action<string> stage)
    {
        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu];
        if (requested == "gpu") stage(AppText.Get("Local.CpuFallback"));
        return (WhisperFactory.FromPath(path, new WhisperFactoryOptions { UseGpu = false }), false);
    }
}
