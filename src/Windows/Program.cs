using System.Security.Principal;
using WHScheduler.Core;

namespace WHScheduler.Windows;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var identity = WindowsIdentity.GetCurrent();
        using var singleton = new Mutex(true, $@"Global\WHScheduler-{identity.User!.Value}", out var first);
        if (!first)
        {
            if (!args.Contains("--tray")) MessageBox.Show("程序已运行，请从系统托盘打开。", "WHScheduler");
            return;
        }
        try
        {
            using var window = new MainForm(new PortableStore());
            _ = window.Handle;
            using var context = new ApplicationContext(window);
            if (!args.Contains("--tray")) window.Show();
            Application.Run(context);
        }
        finally { singleton.ReleaseMutex(); }
    }
}
