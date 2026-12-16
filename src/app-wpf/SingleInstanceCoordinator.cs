using System.Windows.Threading;

namespace Elka.VoiceMeeterFxHost.App;

internal enum HostEdition { Standard, Reworked }

internal sealed class SingleInstanceCoordinator : IDisposable
{
    // Preserve both names used by already-installed versions of standard FX Host.
    private const string Prefix = @"Local\ElkaSoft.VoiceMeeterFxHost.";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly EventWaitHandle _shutdown;
    private readonly EventWaitHandle? _legacy;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;

    private SingleInstanceCoordinator(Mutex mutex, string prefix, HostEdition edition)
    {
        _mutex = mutex;
        _activate = new(false, EventResetMode.AutoReset, ActivationName(prefix, edition));
        _shutdown = new(false, EventResetMode.AutoReset, prefix + "Shutdown." + edition);
        if (edition == HostEdition.Reworked)
            _legacy = new(false, EventResetMode.AutoReset, prefix + "Activate");
    }

    private static string ActivationName(string prefix, HostEdition edition) =>
        prefix + (edition == HostEdition.Standard ? "Activate" : "Activate.Reworked");

    private static bool Take(Mutex mutex, int milliseconds)
    {
        try { return mutex.WaitOne(milliseconds); }
        catch (AbandonedMutexException) { return true; }
    }

    internal static SingleInstanceCoordinator? Acquire(HostEdition requested,
        Func<HostEdition, HostEdition?> choose, Action<bool, Func<bool>> waitForSwitch, string prefix = Prefix)
    {
        // Serialize competing logon launches and keep a third process from taking
        // the audio lock while a user-approved handover is in progress.
        using var startup = new Mutex(false, prefix + "Startup");
        if (!Take(startup, 1000)) return null;
        try
        {
            var mutex = new Mutex(false, prefix + "SingleInstance");
            bool owned = false;
            bool transferred = false;
            bool TryEnter() => owned || (owned = Take(mutex, 0));
            try
            {
                if (!TryEnter())
                {
                    var running = EventWaitHandle.TryOpenExisting(prefix + "Shutdown.Reworked", out var reworked)
                        ? HostEdition.Reworked : HostEdition.Standard;
                    using var shutdown = reworked ?? (EventWaitHandle.TryOpenExisting(prefix + "Shutdown.Standard",
                        out var standard) ? standard : null);
                    if (!TryEnter())
                    {
                        var choice = running == requested ? running : choose(running);
                        if (choice == null) return null;
                        if (choice == running)
                        {
                            if (EventWaitHandle.TryOpenExisting(ActivationName(prefix, running), out var activation))
                                using (activation) activation.Set();
                            return null;
                        }
                        if (!TryEnter())
                        {
                            shutdown?.Set();
                            waitForSwitch(shutdown != null, TryEnter);
                            if (!owned) return null;
                        }
                    }
                }
                var coordinator = new SingleInstanceCoordinator(mutex, prefix, requested);
                transferred = true;
                return coordinator;
            }
            finally
            {
                if (!transferred)
                {
                    if (owned) mutex.ReleaseMutex();
                    mutex.Dispose();
                }
            }
        }
        finally { startup.ReleaseMutex(); }
    }

    internal void StartListening(Dispatcher dispatcher, Action activate, Action shutdown, Action legacyLaunch)
    {
        if (_listener != null) return;
        _listener = Task.Run(() =>
        {
            WaitHandle[] handles = _legacy == null
                ? [_stop.Token.WaitHandle, _activate, _shutdown]
                : [_stop.Token.WaitHandle, _activate, _shutdown, _legacy];
            while (true)
            {
                int index = WaitHandle.WaitAny(handles);
                if (index == 0 || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) break;
                Action action = index switch { 1 => activate, 2 => shutdown, _ => legacyLaunch };
                try { dispatcher.BeginInvoke(action, DispatcherPriority.Normal); }
                catch (InvalidOperationException) { break; }
            }
        });
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Wait(TimeSpan.FromSeconds(1));
        _stop.Dispose();
        _legacy?.Dispose();
        _shutdown.Dispose();
        _activate.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
