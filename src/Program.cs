using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace TenssortMonitor
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool tray = false, restart = false;
            foreach (string a in args)
            {
                if (a == "--tray") tray = true;
                if (a == "--restart") restart = true;
            }

            using (var mutex = new Mutex(false, "TenssortMonitor_SingleInstance_8f3a"))
            {
                bool owned;
                try { owned = mutex.WaitOne(restart ? 8000 : 0); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned)
                {
                    // Already running: bring the existing window to the front.
                    Native.PostMessage(Native.HWND_BROADCAST, Native.RegisterWindowMessage("TenssortMonitor_ShowWindow"), IntPtr.Zero, IntPtr.Zero);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;
                Application.Run(new MainForm(tray));
                mutex.ReleaseMutex();
            }
        }
    }
}
