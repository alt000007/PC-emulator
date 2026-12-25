using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Input;

namespace PocketPC.Core.Remote.Desktop;

/// <summary>
/// The phone's helpers for using the PC's desktop (docs/REMOTE-API.md, "Desktop commands"): the clipboard both ways, the
/// open windows, the quick launcher and a bigger mouse pointer.
/// <list type="bullet">
/// <item>Nothing happens by itself: the clipboard and window titles leave the PC only when the phone asks.</item>
/// <item>The safety rules apply like for the touchpad: nothing while phone input is switched off or in safe mode, and
/// nothing that takes over the screen while someone uses the PC's own mouse or keyboard.</item>
/// <item>Clipboard text is never logged, only its length; window titles aren't logged either.</item>
/// </list>
/// </summary>
public sealed class DesktopController : IDisposable
{
    /// <summary>Longest text sent to the PC's clipboard (a request holds 64 KB).</summary>
    public const int MaxClipboardIn = 15_000;

    /// <summary>Longest text sent to the phone; the rest is cut and the phone is told.</summary>
    public const int MaxClipboardOut = 100_000;

    public const int MaxWindows = 60;
    public const int MaxTitle = 120;

    private readonly RemoteControl _remote;
    private readonly IDesktopBackend _backend;
    private readonly Func<string?> _gate;
    private readonly ILogger _logger;

    /// <param name="gate">The PC's reasons to refuse phone input now (<see cref="ITouchpadGate.TouchpadBlocked"/>), or null.</param>
    public DesktopController(RemoteControl remote, IDesktopBackend backend, Func<string?> gate, string launcherPath, string pointerPath,
        ILogger? logger = null, TimeProvider? time = null)
    {
        _remote = remote;
        _backend = backend;
        _gate = gate;
        _logger = logger ?? NullLogger.Instance;
        Launcher = new LauncherStore(launcherPath);
        Pointer = new PointerSizeKeeper(backend, pointerPath, IsControlled, _logger, time);
        _remote.State.ListenersChanged += OnControlChanged;
        if (_remote.Touchpad is { } touchpad)
        {
            touchpad.OpenChanged += OnControlChanged;
        }

        var commands = remote.Commands;
        commands.Register("clipboard.set", SetClipboard, call => $"({call.GetString("text", int.MaxValue).Length} characters)");
        commands.Register("clipboard.get", GetClipboard);
        commands.Register("windows.list", ListWindows);
        commands.Register("windows.activate", ActivateWindow);
        commands.Register("launcher.list", _ => Task.FromResult(RemoteReply.Ok(new { items = Launcher.Items })));
        commands.Register("launcher.apps", _ => Task.FromResult(RemoteReply.Ok(new { apps = Apps() })));
        commands.Register("launcher.add", AddToLauncher);
        commands.Register("launcher.remove", call => Task.FromResult(
            Launcher.Remove(call.GetString("id")) ? RemoteReply.Ok() : RemoteReply.Fail("not_found", 404)));
        commands.Register("launcher.open", OpenFromLauncher);
        commands.Register("pointer.size", SetPointerSize);
    }

    public LauncherStore Launcher { get; }

    public PointerSizeKeeper Pointer { get; }

    /// <summary>Pins a file or folder chosen at the PC itself (tray menu).</summary>
    public LauncherItem? PinFile(string path)
    {
        if (!LauncherTargets.IsAllowed("file", path))
        {
            return null;
        }

        var item = Launcher.Add("file", Path.GetFileNameWithoutExtension(path), path);
        _remote.Commands.LogLocal("tray", "launcher.add", item is null ? "refused: full" : "ok: " + item.Name);
        return item;
    }

    public void Dispose()
    {
        _remote.State.ListenersChanged -= OnControlChanged;
        if (_remote.Touchpad is { } touchpad)
        {
            touchpad.OpenChanged -= OnControlChanged;
        }

        Pointer.Dispose();
    }

    private bool IsControlled() => _remote.State.StreamingCount > 0 || _remote.Touchpad?.OpenSessions > 0;

    private void OnControlChanged(object? sender, EventArgs e) => Pointer.Update();

    /// <summary>Why the PC refuses now, as an answer, or null. <paramref name="quiet"/>: doesn't disturb whoever uses the PC.</summary>
    private RemoteReply? Refused(bool quiet)
    {
        var reason = _gate();
        return reason is null || (quiet && reason == "local_input") ? null : RemoteReply.Fail(reason, 409);
    }

    private Task<RemoteReply> SetClipboard(RemoteCall call)
    {
        var text = call.GetString("text", MaxClipboardIn);
        if (Refused(quiet: true) is { } refused)
        {
            return Task.FromResult(refused);
        }

        // Windows programs expect CR LF line ends.
        var windows = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
        return Task.FromResult(_backend.WriteClipboard(windows)
            ? RemoteReply.Ok(new { characters = text.Length })
            : RemoteReply.Fail("clipboard_busy", 409));
    }

    private Task<RemoteReply> GetClipboard(RemoteCall call)
    {
        if (Refused(quiet: true) is { } refused)
        {
            return Task.FromResult(refused);
        }

        var content = _backend.ReadClipboard();
        if (content is not { Kind: "text", Text: { Length: > 0 } raw })
        {
            return Task.FromResult(RemoteReply.Fail(content.Kind switch
            {
                "private" => "clipboard_private",
                "other" => "clipboard_not_text",
                "busy" => "clipboard_busy",
                _ => "clipboard_empty",
            }, 409));
        }

        var text = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        var cut = text.Length > MaxClipboardOut;
        if (cut)
        {
            // Not through the middle of an emoji.
            text = text[..(char.IsHighSurrogate(text[MaxClipboardOut - 1]) ? MaxClipboardOut - 1 : MaxClipboardOut)];
        }

        return Task.FromResult(RemoteReply.Ok(new { text, cut }).WithLogNote($"{text.Length} characters"));
    }

    private Task<RemoteReply> ListWindows(RemoteCall call)
    {
        if (Refused(quiet: true) is { } refused)
        {
            return Task.FromResult(refused);
        }

        var windows = _backend.Windows().Take(MaxWindows).Select(w => new
        {
            id = w.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            title = Cut(w.Title),
            w.App,
            w.AppName,
            w.Minimized,
            w.InFront,
        }).ToList();
        return Task.FromResult(RemoteReply.Ok(new { windows }).WithLogNote($"{windows.Count} windows"));
    }

    private Task<RemoteReply> ActivateWindow(RemoteCall call)
    {
        if (!long.TryParse(call.GetString("id", 20), out var id))
        {
            throw new RemoteArgumentException("id");
        }

        if (Refused(quiet: false) is { } refused)
        {
            return Task.FromResult(refused);
        }

        // Only a window from the list, never any handle.
        if (_backend.Windows().FirstOrDefault(w => w.Id == id) is not { } window)
        {
            return Task.FromResult(RemoteReply.Fail("window_gone", 404));
        }

        return Task.FromResult(_backend.Activate(id)
            ? RemoteReply.Ok(new { inFront = true }).WithLogNote(window.App)
            : RemoteReply.Fail("not_applied", 409, window.AppName));
    }

    private IReadOnlyList<InstalledApp> Apps() =>
        _backend.Apps().Where(a => LauncherTargets.IsAllowed("app", a.Id)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private Task<RemoteReply> AddToLauncher(RemoteCall call)
    {
        var kind = call.GetString("kind", 20);
        var target = call.GetString("target", LauncherStore.MaxTarget).Trim();
        var name = call.GetOptionalString("name", LauncherStore.MaxName);
        switch (kind)
        {
            case "website":
                if (LauncherTargets.Website(target) is not { } address)
                {
                    return Task.FromResult(RemoteReply.Fail("not_a_website"));
                }

                target = address;
                name ??= new Uri(address).Host is var host && host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
                break;
            case "app":
                // Only what Windows lists in the Start menu.
                if (Apps().FirstOrDefault(a => a.Id == target) is not { } app)
                {
                    return Task.FromResult(RemoteReply.Fail("not_found", 404));
                }

                name ??= app.Name;
                break;
            case "file":
                if (!LauncherTargets.IsLocalPath(target))
                {
                    return Task.FromResult(RemoteReply.Fail("not_a_local_path"));
                }

                if (!_backend.PathExists(target))
                {
                    return Task.FromResult(RemoteReply.Fail("not_found", 404));
                }

                name ??= Path.GetFileNameWithoutExtension(target.Replace('\\', '/').TrimEnd('/'));
                break;
            default:
                throw new RemoteArgumentException("kind");
        }

        if (!LauncherTargets.IsAllowed(kind, target))
        {
            throw new RemoteArgumentException("target");
        }

        return Task.FromResult(Launcher.Add(kind, name, target) is { } item ? RemoteReply.Ok(new { item }) : RemoteReply.Fail("launcher_full", 409));
    }

    private Task<RemoteReply> OpenFromLauncher(RemoteCall call)
    {
        if (Launcher.Find(call.GetString("id")) is not { } item)
        {
            return Task.FromResult(RemoteReply.Fail("not_found", 404));
        }

        if (Refused(quiet: false) is { } refused)
        {
            return Task.FromResult(refused);
        }

        if (_backend.Open(item) is { } error)
        {
            _logger.LogInformation("Couldn't open {Name}: {Error}", item.Name, error);
            return Task.FromResult(RemoteReply.Fail("not_opened", 409, error));
        }

        return Task.FromResult(RemoteReply.Ok(new { opened = item.Name }).WithLogNote(item.Name));
    }

    private Task<RemoteReply> SetPointerSize(RemoteCall call)
    {
        var step = call.GetInt("size", 1, PointerSizeKeeper.MaxStep);
        if (step > 1)
        {
            if (Refused(quiet: true) is { } refused)
            {
                return Task.FromResult(refused);
            }

            if (!IsControlled())
            {
                return Task.FromResult(RemoteReply.Fail("not_controlling", 409)); // nothing would put it back
            }
        }

        return Task.FromResult(Pointer.Set(step) ? RemoteReply.Ok(new { size = step }) : RemoteReply.Fail("not_applied", 409));
    }

    private static string Cut(string title)
    {
        var clean = new string(title.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > MaxTitle ? clean[..MaxTitle] + "…" : clean;
    }
}
