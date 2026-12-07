using System;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace Zamri
{
    internal static class Program
    {
        public static string ExePath => Application.ExecutablePath;

        public static string Version
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        [STAThread]
        private static void Main()
        {
            // Только один экземпляр
            using (var mutex = new Mutex(true, @"Local\Zamri.SingleInstance", out bool first))
            {
                if (!first) return;

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                Config.Init();
                Protector.RecoverAfterCrash();   // снять паузу, если прошлый запуск завершился аварийно

                var app = new TrayApp();
                Application.ThreadException += (s, e) => app.Shutdown();
                AppDomain.CurrentDomain.UnhandledException += (s, e) => app.Shutdown();
                Application.Run(app);
            }
        }
    }
}
