using System.Text.Json;
using Microsoft.Extensions.Logging;
using PocketPC.Core;

namespace PocketPC.Companion;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Diagnostics: "PocketPC.exe --list-monitors [file]" writes what PocketPC sees of the monitors as JSON and exits.
        var listMonitors = Array.IndexOf(args, "--list-monitors");
        if (listMonitors >= 0)
        {
            Diagnostics.ListMonitors(listMonitors + 1 < args.Length ? args[listMonitors + 1] : null);
            return;
        }

        // One companion per Windows user; a second launch just shows the running one's window.
        using var mutex = new Mutex(initiallyOwned: true, @"Local\PocketPC.Companion", out var isFirstInstance);
        if (!isFirstInstance)
        {
            SingleInstance.SignalShowWindow();
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        CompanionHost host;
        try
        {
            host = new CompanionHost(CompanionPaths.Default);
            host.StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            MessageBox.Show(
                $"PocketPC could not start:\n\n{e.Message}\n\nIf another program uses port {CompanionSettings.DefaultPort}, close it and try again.",
                "PocketPC",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        Application.ThreadException += (_, e) =>
        {
            host.Log.LogError(e.Exception, "Unexpected error in the UI");
            MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nDetails are in the log folder.", "PocketPC",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            host.Log.LogCritical(e.ExceptionObject as Exception, "Fatal error");

        var startHidden = args.Contains("--background");
        using var context = new TrayContext(host, showWindow: !startHidden);
        Application.Run(context);
        host.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

/// <summary>Lets a second launch ask the first instance to show its window.</summary>
internal static class SingleInstance
{
    private const string EventName = @"Local\PocketPC.Companion.Show";

    public static void SignalShowWindow()
    {
        if (EventWaitHandle.TryOpenExisting(EventName, out var handle))
        {
            handle.Set();
            handle.Dispose();
        }
    }

    public static EventWaitHandle CreateShowWindowEvent() => new(false, EventResetMode.AutoReset, EventName);
}

/// <summary>Command-line diagnostics (no window, no tray icon).</summary>
internal static class Diagnostics
{
    public static void ListMonitors(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-monitors.json");
        object report;
        try
        {
            using var backend = new WindowsDisplayBackend();
            report = new { structSizes = WindowsDisplayBackend.StructSizes(), monitors = backend.Scan() };
        }
        catch (Exception e)
        {
            report = new { structSizes = WindowsDisplayBackend.StructSizes(), error = e.ToString() };
        }

        File.WriteAllText(file, JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
    }
}
