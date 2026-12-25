using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DormBeacon;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            string text = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + ex + "\r\n";
            string[] candidates =
            {
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DormBeacon-crash.log"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DormBeacon", "crash.log"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "DormBeacon-crash.log")
            };
            foreach (var p in candidates)
            {
                try
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
                    System.IO.File.AppendAllText(p, text);
                    break;
                }
                catch { }
            }
            return 99;
        }
    }

    private static int Run(string[] args)
    {
        bool broadcast = args.Any(a => a.Equals("--broadcast", StringComparison.OrdinalIgnoreCase));
        bool stop = args.Any(a => a.Equals("--stop", StringComparison.OrdinalIgnoreCase));
        bool minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        bool applySchedule = args.Any(a => a.Equals("--apply-schedule", StringComparison.OrdinalIgnoreCase));

        if (broadcast)
        {
            var settings = AppSettings.Load();
            return Broadcaster.RunBlocking(settings);
        }

        if (stop)
        {
            Broadcaster.RequestStop();
            Broadcaster.SendStopSignal();
            for (int i = 0; i < 20 && Broadcaster.ExternalBroadcastRunning(); i++)
                Thread.Sleep(250);
            return 0;
        }

        if (applySchedule)
        {
            // Elevated helper: apply schedule and exit. Used when the GUI isn't running as admin.
            var s = AppSettings.Load();
            string msg;
            bool ok = ScheduleManager.ApplySchedule(s, out msg);
            try
            {
                File.WriteAllText(Path.Combine(AppSettings.ConfigDirectory, "schedule-result.txt"),
                    ok ? "OK" : ("ERR: " + msg));
            }
            catch { }
            return ok ? 0 : 1;
        }

        try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }
        try { Application.EnableVisualStyles(); } catch { }
        try { Application.SetCompatibleTextRenderingDefault(false); } catch { }

        bool createdNew;
        using var guiMutex = new Mutex(true, @"Local\DormBeacon_Gui", out createdNew);
        if (!createdNew)
        {
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(@"Local\DormBeacon_Show");
                showEvent.Set();
            }
            catch
            {
                // existing instance hidden; ignore
            }
            return 0;
        }

        Application.Run(new MainForm(minimized));
        return 0;
    }
}
