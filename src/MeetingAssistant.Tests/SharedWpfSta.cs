using System.Windows.Threading;

namespace MeetingAssistant.Tests;

/// <summary>One process-wide STA thread hosting the single offscreen WPF Application for all WPF tests.</summary>
internal static class SharedWpfSta
{
    private static readonly object Gate = new();
    private static Dispatcher? _dispatcher;

    private static Dispatcher Ensure()
    {
        lock (Gate)
        {
            if (_dispatcher is not null) return _dispatcher;
            var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                var app = new PresentationIntegrationTests.OffscreenApplication();
                app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                _dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(_dispatcher));
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "SharedWpfSta" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            return _dispatcher!;
        }
    }

    public static void Run(Func<Task> work, TimeSpan timeout)
    {
        var dispatcher = Ensure();
        var task = dispatcher.InvokeAsync(work).Task.Unwrap();
        if (!task.Wait(timeout)) throw new TimeoutException("WPF verification timed out.");
    }
}
