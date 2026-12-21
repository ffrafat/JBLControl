using System.Net.Sockets;
using System.Text;
using Avalonia;

namespace JBLControl.Linux;

public static class Program
{
    /// <summary>The running copy's socket: a second launch asks it to show its window, then exits.</summary>
    public static string SocketPath => Path.Combine(Paths.Runtime, "jblcontrol.sock");

    [STAThread]
    public static int Main(string[] args)
    {
        bool background = args.Contains(LoginItem.BackgroundArgument);
        if (!background && TellRunningInstance("show")) return 0;
        if (background && TellRunningInstance("ping")) return 0;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) CrashLog.Write(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write(e.Exception);
            e.SetObserved();
        };
        App.StartHidden = background;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .With(new X11PlatformOptions { WmClass = AppInfo.Id })
        .LogToTrace();

    /// <returns>True when another copy is running and got the message.</returns>
    private static bool TellRunningInstance(string message)
    {
        if (!File.Exists(SocketPath)) return false;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
            socket.Send(Encoding.UTF8.GetBytes(message));
            return true;
        }
        catch (SocketException)
        {
            // A socket left behind by a copy that crashed: this launch takes over.
            try
            {
                File.Delete(SocketPath);
            }
            catch (Exception)
            {
            }
            return false;
        }
    }

    /// <summary>Listens for later launches; each "show" brings the window up.</summary>
    public static void ListenForOtherLaunches(Action show)
    {
        var thread = new Thread(() =>
        {
            try
            {
                Directory.CreateDirectory(Paths.Runtime);
                if (File.Exists(SocketPath)) File.Delete(SocketPath);
                using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
                listener.Listen(4);
                var buffer = new byte[16];
                while (true)
                {
                    using var client = listener.Accept();
                    int read = client.Receive(buffer);
                    if (Encoding.UTF8.GetString(buffer, 0, read) == "show") show();
                }
            }
            catch (Exception ex)
            {
                CrashLog.Write(new InvalidOperationException("Single-instance listener stopped", ex));
            }
        })
        { IsBackground = true, Name = "instance listener" };
        thread.Start();
    }

    public static void RemoveSocket()
    {
        try
        {
            File.Delete(SocketPath);
        }
        catch (Exception)
        {
        }
    }
}
