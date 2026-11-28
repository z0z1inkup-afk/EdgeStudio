using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace SteamEdgeHide;

internal static class Program
{
    private const string MutexName = @"Local\SteamEdgeHide_SingleInstance_Mutex";
    private const string ShowTrayEventName = @"Local\SteamEdgeHide_ShowTray_Event";
    private const string QuitEventName = @"Local\SteamEdgeHide_Quit_Event";

    public static EventWaitHandle? ShowSignal { get; private set; }
    public static EventWaitHandle? QuitSignal { get; private set; }
    public static bool ForceShowTray { get; private set; }
    public static bool ForceHideTray { get; private set; }
    public static bool SilentLaunch { get; private set; }

    [STAThread]
    private static void Main(string[] args)
    {
        bool wantQuit = args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase));
        ForceShowTray = args.Any(a => a.Equals("--show-tray", StringComparison.OrdinalIgnoreCase));
        ForceHideTray = args.Any(a => a.Equals("--hide-tray", StringComparison.OrdinalIgnoreCase));
        SilentLaunch = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));

        ShowSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowTrayEventName);
        QuitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        using var mutex = new Mutex(true, MutexName, out bool createdNew);

        if (!createdNew)
        {
            if (wantQuit)
            {
                QuitSignal.Set();
            }
            else if (!SilentLaunch)
            {
                ShowSignal.Set();
            }
            return;
        }

        if (wantQuit)
        {
            return;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            var app = new App();
        });
    }
}
