using System.Globalization;
using System.IO.Pipes;
using Avalonia;

namespace Kalender.App;

internal static class Program
{
    const string MutexName = "Local\\Veranstaltungskalender.SingleInstance";
    public const string PipeName = "Veranstaltungskalender.Pipe.v1";
    public static string[] StartArgs { get; private set; } = Array.Empty<string>();

    [STAThread]
    public static void Main(string[] args)
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        CultureInfo.DefaultThreadCurrentCulture = de;
        CultureInfo.DefaultThreadCurrentUICulture = de;
        CultureInfo.CurrentCulture = de;
        CultureInfo.CurrentUICulture = de;

        using var mutex = new Mutex(true, MutexName, out bool firstInstance);
        if (!firstInstance && SendToRunningInstance(args)) return;

        StartArgs = args;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();

    /// <summary>Übergibt Links/Dateien an das bereits laufende Programm (z. B. Datei auf die .exe gezogen).</summary>
    static bool SendToRunningInstance(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(2000);
            using var w = new StreamWriter(client);
            w.Write(args.Length == 0 ? "\u0001ACTIVATE" : string.Join("\n", args));
            w.Flush();
            return true;
        }
        catch { return false; }
    }

    /// <summary>Wartet auf Nachrichten weiterer Programmstarts.</summary>
    public static void StartPipeServer(Action<string[]> onMessage, CancellationToken ct)
    {
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(ct);
                    using var r = new StreamReader(server);
                    var text = await r.ReadToEndAsync(ct);
                    var parts = text == "\u0001ACTIVATE" ? Array.Empty<string>() : text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    onMessage(parts);
                }
                catch (OperationCanceledException) { break; }
                catch { await Task.Delay(500, CancellationToken.None); }
            }
        }, ct);
    }
}
