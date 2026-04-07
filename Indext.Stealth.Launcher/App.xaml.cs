using System.Threading;
using System.Windows;

namespace Indext.Stealth.Launcher;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\Indext.Stealth.Launcher.SingleInstance";
    private const string EventName  = @"Local\Indext.Stealth.Launcher.ShowWindow";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showEvent;
    private Thread? _activationThread;

    protected override void OnStartup(StartupEventArgs e)
    {
        bool createdNew;
        _singleInstanceMutex = new Mutex(true, MutexName, out createdNew);

        if (!createdNew)
        {
            // Another instance is running — signal it to show itself and exit.
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            try
            {
                using var evt = EventWaitHandle.OpenExisting(EventName);
                evt.Set();
            }
            catch { }
            Shutdown(0);
            return;
        }

        // First instance — create the named event and start the listener thread.
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        _activationThread = new Thread(() =>
        {
            while (_showEvent != null)
            {
                try
                {
                    _showEvent.WaitOne();
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                Dispatcher.BeginInvoke(BringToFront);
            }
        })
        {
            IsBackground = true,
            Name = "ActivationListener"
        };
        _activationThread.Start();

        GC.KeepAlive(_singleInstanceMutex);
        base.OnStartup(e);
    }

    private void BringToFront()
    {
        var win = Windows.OfType<MainWindow>().FirstOrDefault();
        if (win == null) return;
        win.Show();
        win.WindowState = WindowState.Normal;
        win.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showEvent?.Set();   // unblock the listener thread so it can exit
        _showEvent?.Dispose();
        _showEvent = null;

        if (_singleInstanceMutex != null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }
}
