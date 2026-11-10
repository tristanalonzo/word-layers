using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace WordLayers.App;

public partial class App : Application
{
    /// <summary>Problems are written here; the window never shows a stack trace.</summary>
    public static string LogFile { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordLayers", "wordlayers.log");

    public static void Log(string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            File.AppendAllText(LogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        var options = StartOptions.Parse(e.Args);
        var window = new MainWindow(options);
        MainWindow = window;
        window.Show();
    }

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log(e.Exception.ToString());
        e.Handled = true;
        if (MainWindow is MainWindow w)
            w.Toast($"Something went wrong ({e.Exception.GetType().Name}: {e.Exception.Message}). Details are in {LogFile}.", ToastKind.Error);
    }
}

/// <summary>
/// Command-line options, only needed for troubleshooting and screenshots:
///   --project PATH        open this project folder straight away
///   --screenshot FILE     save a PNG of the window once it has loaded, then quit
///   --playhead SECONDS    start with the playhead here
///   --select-all          start with every clip selected
/// </summary>
public sealed record StartOptions(string? Project, string? Screenshot, double? Playhead, bool SelectAll)
{
    public static StartOptions Parse(string[] args)
    {
        string? project = null, shot = null;
        double? playhead = null;
        var all = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--project" when i + 1 < args.Length: project = args[++i]; break;
                case "--screenshot" when i + 1 < args.Length: shot = args[++i]; break;
                case "--playhead" when i + 1 < args.Length:
                    if (double.TryParse(args[++i], System.Globalization.CultureInfo.InvariantCulture, out var p)) playhead = p;
                    break;
                case "--select-all": all = true; break;
            }
        }
        return new StartOptions(project, shot, playhead, all);
    }
}
