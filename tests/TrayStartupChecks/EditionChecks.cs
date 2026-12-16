using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Elka.VoiceMeeterFxHost.App;

internal static class EditionChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        foreach (var edition in new[] { HostEdition.Standard, HostEdition.Reworked })
        {
            // Use the actual pre-App dialog before the normal test App starts.
            var dialog = EditionChoiceWindow.Create(edition);
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = -10000;
            dialog.ShowInTaskbar = dialog.ShowActivated = false;
            var body = (StackPanel)dialog.Content;
            var buttons = ((Panel)body.Children[2]).Children.OfType<Button>().ToArray();
            Require(buttons.Length == 2 && buttons.Count(b => b.IsDefault) == 1, "Both options with a single default");
            dialog.Loaded += (_, _) => buttons.Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.ShowDialog();
            CheckHandover(edition);
        }
        CheckLegacy();
        Console.WriteLine("PASS: both edition choices, activation, cancellation, handovers, legacy compatibility and lock exclusion.");
    }

    private static void CheckHandover(HostEdition current)
    {
        var prefix = $@"Local\Elka.Tests.{Guid.NewGuid():N}.";
        var next = current == HostEdition.Standard ? HostEdition.Reworked : HostEdition.Standard;
        using var started = new ManualResetEventSlim();
        using var activated = new AutoResetEvent(false);
        using var legacy = new AutoResetEvent(false);
        bool saved = false;
        var owner = new Thread(() =>
        {
            using var first = SingleInstanceCoordinator.Acquire(current, _ => throw new Exception(), NoWait, prefix)!;
            var dispatcher = Dispatcher.CurrentDispatcher;
            first.StartListening(dispatcher, () => activated.Set(), () =>
            {
                saved = true;
                dispatcher.InvokeShutdown();
            }, () => legacy.Set());
            started.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        owner.SetApartmentState(ApartmentState.STA);
        owner.Start();
        Require(started.Wait(5000), "Primary initialized");
        using var duplicate = SingleInstanceCoordinator.Acquire(current, _ => throw new Exception(), NoWait, prefix);
        Require(duplicate == null && activated.WaitOne(3000), "Same edition focuses the existing host");
        if (current == HostEdition.Reworked)
        {
            using var oldSignal = EventWaitHandle.OpenExisting(prefix + "Activate");
            oldSignal.Set();
            Require(legacy.WaitOne(3000), "Old standard launcher signals the compatibility chooser");
        }
        using var cancel = SingleInstanceCoordinator.Acquire(next, _ => null, NoWait, prefix);
        Require(cancel == null && !saved, "Cancel leaves the current host alone");
        using var keep = SingleInstanceCoordinator.Acquire(next, edition => edition, NoWait, prefix);
        Require(keep == null && activated.WaitOne(3000) && !saved, "Keep current edition");
        using var replacement = SingleInstanceCoordinator.Acquire(next, edition =>
        {
            Require(edition == current, "Correct current edition");
            return next;
        }, (automatic, enter) =>
        {
            Require(automatic && SpinWait.SpinUntil(enter, 5000), "Transfer only after shutdown");
        }, prefix);
        Require(replacement != null && owner.Join(3000) && saved, "The selected edition owns the lock after cleanup");
        var locked = Task.Run(() =>
        {
            using var probe = Mutex.OpenExisting(prefix + "SingleInstance");
            return !probe.WaitOne(0);
        });
        Require(locked.Result, "Legacy host sees the same exclusive mutex");
    }

    private static void CheckLegacy()
    {
        var prefix = $@"Local\Elka.Tests.{Guid.NewGuid():N}.";
        using var running = new ManualResetEventSlim();
        using var stop = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            using var old = new Mutex(true, prefix + "SingleInstance");
            running.Set();
            stop.Wait(10000);
            old.ReleaseMutex();
        }) { IsBackground = true };
        owner.Start();
        Require(running.Wait(3000), "Legacy owner ready");
        using var replacement = SingleInstanceCoordinator.Acquire(HostEdition.Reworked, _ => HostEdition.Reworked,
            (automatic, enter) =>
            {
                Require(!automatic && !enter(), "No second host before manual shutdown");
                stop.Set();
                Require(SpinWait.SpinUntil(enter, 3000), "Manual shutdown completes the switch");
            }, prefix);
        Require(replacement != null && owner.Join(3000), "Reworked follows legacy standard");
    }

    private static void NoWait(bool automatic, Func<bool> enter) =>
        throw new InvalidOperationException("Unexpected switch");
}
