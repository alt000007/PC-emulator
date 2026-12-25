using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Desktop;
using PocketPC.Core.Security;
using PocketPC.TestHost;

namespace PocketPC.Core.Tests;

/// <summary>Clipboard, window list, quick launcher and the bigger pointer, with their safety rules.</summary>
public sealed class DesktopTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-25T12:00:00Z"));
    private readonly SimulatedDesktop _pc = new();
    private readonly RemoteControl _remote;
    private readonly CommandLog _log;
    private readonly DesktopController _desktop;
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Phone",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private string? _gate;

    public DesktopTests()
    {
        var devices = new DeviceStore(_dir.Paths.Devices);
        devices.Add(_phone);
        _log = new CommandLog(_dir.Paths.CommandLog);
        _remote = new RemoteControl(devices, _log, time: _time);
        _desktop = NewController();
    }

    public void Dispose()
    {
        _desktop.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    private DesktopController NewController() =>
        new(_remote, _pc, () => _gate, _dir.Paths.Launcher, _dir.Paths.PointerSize, time: _time);

    private async Task<RemoteReply> Run(string action, object? args = null) =>
        await _remote.Commands.ExecuteAsync(_phone, "192.168.1.5", action, args is null ? null : JsonSerializer.SerializeToElement(args), default);

    private string LogText() => File.ReadAllText(_log.FilePath);

    [Fact]
    public async Task Clipboard_goes_both_ways_and_is_never_logged()
    {
        const string Text = "Perché così? È già\nlunedì 🙂";
        Assert.True((await Run("clipboard.set", new { text = Text })).IsOk);
        Assert.Equal("Perché così? È già\r\nlunedì 🙂", _pc.Clipboard.Text); // Windows line ends

        var back = await Run("clipboard.get");
        Assert.Equal(Text, back.Result!.Value.GetProperty("text").GetString());
        Assert.False(back.Result.Value.GetProperty("cut").GetBoolean());

        Assert.Contains($"({Text.Length} characters)", LogText());
        Assert.DoesNotContain("Perch", LogText());
        Assert.DoesNotContain("luned", LogText());
    }

    [Fact]
    public async Task A_refused_clipboard_text_isnt_logged_either()
    {
        await Run("clipboard.set", new { text = new string('x', DesktopController.MaxClipboardIn) + "secret" });
        await Run("clipboard.set", new { txt = "secret" });
        Assert.DoesNotContain("secret", LogText());
    }

    [Theory]
    [InlineData("empty", "clipboard_empty")]
    [InlineData("other", "clipboard_not_text")]
    [InlineData("private", "clipboard_private")]
    [InlineData("busy", "clipboard_busy")]
    public async Task What_isnt_plain_text_is_explained(string kind, string error)
    {
        _pc.Clipboard = new ClipboardContent(kind);
        Assert.Equal(error, (await Run("clipboard.get")).Error);
    }

    [Fact]
    public async Task A_long_clipboard_is_cut_and_says_so()
    {
        _pc.Clipboard = new ClipboardContent("text", new string('a', DesktopController.MaxClipboardOut - 1) + "🙂 more");
        var reply = await Run("clipboard.get");
        Assert.True(reply.Result!.Value.GetProperty("cut").GetBoolean());
        Assert.Equal(DesktopController.MaxClipboardOut - 1, reply.Result.Value.GetProperty("text").GetString()!.Length); // no half emoji
    }

    [Fact]
    public async Task The_chosen_window_comes_to_the_front()
    {
        var list = (await Run("windows.list")).Result!.Value.GetProperty("windows").EnumerateArray().ToList();
        Assert.Equal(3, list.Count);
        var obs = list.Single(w => w.GetProperty("app").GetString() == "obs64");
        Assert.True(obs.GetProperty("minimized").GetBoolean());

        Assert.True((await Run("windows.activate", new { id = obs.GetProperty("id").GetString() })).IsOk);
        Assert.Equal("obs64", _pc.Windows().Single(w => w.InFront).App);
        Assert.DoesNotContain("Example Mail", LogText()); // titles stay out of the log

        Assert.Equal("window_gone", (await Run("windows.activate", new { id = "999" })).Error);
        _pc.RefuseActivate = true;
        Assert.Equal("not_applied", (await Run("windows.activate", new { id = "101" })).Error); // verified, never assumed
    }

    [Theory]
    [InlineData("phone_input_off")]
    [InlineData("safe_mode")]
    public async Task Nothing_works_while_phone_control_is_off(string reason)
    {
        await Run("launcher.add", new { kind = "website", target = "example.com" });
        var id = _desktop.Launcher.Items[0].Id;
        _gate = reason;
        Assert.Equal(reason, (await Run("clipboard.set", new { text = "x" })).Error);
        Assert.Equal(reason, (await Run("clipboard.get")).Error);
        Assert.Equal(reason, (await Run("windows.list")).Error);
        Assert.Equal(reason, (await Run("windows.activate", new { id = "102" })).Error);
        Assert.Equal(reason, (await Run("launcher.open", new { id })).Error);
        Assert.Empty(_pc.Opened);
        Assert.Equal("empty", _pc.Clipboard.Kind);
    }

    [Fact]
    public async Task Someone_at_the_pc_isnt_interrupted()
    {
        await Run("launcher.add", new { kind = "website", target = "example.com" });
        _gate = "local_input";
        Assert.Equal("local_input", (await Run("windows.activate", new { id = "102" })).Error);
        Assert.Equal("local_input", (await Run("launcher.open", new { id = _desktop.Launcher.Items[0].Id })).Error);
        Assert.True((await Run("clipboard.set", new { text = "x" })).IsOk); // takes nothing away from them
    }

    [Fact]
    public async Task Launcher_pins_open_and_survive_a_restart()
    {
        Assert.True((await Run("launcher.add", new { kind = "website", target = "www.youtube.com/feed" })).IsOk);
        Assert.True((await Run("launcher.add", new { kind = "app", target = "Example.Notepad!App" })).IsOk);
        Assert.True((await Run("launcher.add", new { kind = "file", target = @"C:\Users\Public\Notes.txt", name = "My notes" })).IsOk);
        Assert.True((await Run("launcher.add", new { kind = "app", target = "Example.Notepad!App" })).IsOk); // already there

        var reloaded = new LauncherStore(_dir.Paths.Launcher).Items;
        Assert.Equal(["youtube.com", "Notepad", "My notes"], reloaded.Select(i => i.Name));
        Assert.Equal("https://www.youtube.com/feed", reloaded[0].Target);

        await Run("launcher.open", new { id = reloaded[0].Id });
        Assert.Equal(["website:https://www.youtube.com/feed"], _pc.Opened);

        await Run("launcher.remove", new { id = reloaded[0].Id });
        Assert.Equal(2, _desktop.Launcher.Items.Count);
        Assert.Equal("not_found", (await Run("launcher.open", new { id = reloaded[0].Id })).Error);
    }

    [Theory]
    [InlineData("website", "file:///C:/Windows/System32/cmd.exe", "not_a_website")]
    [InlineData("website", "ms-settings://x", "not_a_website")]
    [InlineData("website", "javascript:alert(1)", "not_a_website")]
    [InlineData("file", @"\\server\share\run.exe", "not_a_local_path")]
    [InlineData("file", @"\\?\C:\x.exe", "not_a_local_path")]
    [InlineData("file", @"C:\Users\Public\..\..\Windows\x.exe", "not_a_local_path")]
    [InlineData("file", @"C:\Missing\file.txt", "not_found")]
    [InlineData("app", "Made.Up!App", "not_found")]
    public async Task Launcher_refuses_what_isnt_an_app_file_or_website(string kind, string target, string error)
    {
        Assert.Equal(error, (await Run("launcher.add", new { kind, target })).Error);
        Assert.Empty(_desktop.Launcher.Items);
    }

    [Fact]
    public void A_tampered_launcher_file_loses_the_bad_items_only()
    {
        File.WriteAllText(_dir.Paths.Launcher,
            """[{"id":"1","kind":"file","name":"x","target":"\\\\evil\\share\\x.exe"},{"id":"2","kind":"website","name":"ok","target":"https://example.com/"}]""");
        Assert.Equal(["ok"], new LauncherStore(_dir.Paths.Launcher).Items.Select(i => i.Name));
        File.WriteAllText(_dir.Paths.Launcher, "not json");
        Assert.Empty(new LauncherStore(_dir.Paths.Launcher).Items);
    }

    [Fact]
    public async Task The_bigger_pointer_goes_back_when_the_phone_is_done()
    {
        Assert.Equal("not_controlling", (await Run("pointer.size", new { size = 5 })).Error);

        var stream = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false));
        Assert.True((await Run("pointer.size", new { size = 5 })).IsOk);
        Assert.Equal(96, _pc.PointerSize);

        // A short reconnect doesn't make it flicker.
        stream.Dispose();
        _time.Advance(TimeSpan.FromSeconds(3));
        stream = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false));
        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(96, _pc.PointerSize);

        stream.Dispose();
        _time.Advance(PointerSizeKeeper.RestoreAfter);
        Assert.Equal(32, _pc.PointerSize);
        Assert.False(File.Exists(_dir.Paths.PointerSize));
    }

    [Fact]
    public async Task The_pointer_goes_back_after_a_crash()
    {
        using var stream = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false));
        await Run("pointer.size", new { size = 8 });
        Assert.Equal(144, _pc.PointerSize);
        Assert.Equal("32", File.ReadAllText(_dir.Paths.PointerSize));

        // PocketPC stopped without closing; the next start finds the file.
        using var next = new PointerSizeKeeper(_pc, _dir.Paths.PointerSize, () => false, time: _time);
        Assert.Equal(32, _pc.PointerSize);
        Assert.False(File.Exists(_dir.Paths.PointerSize));
    }

    [Fact]
    public void Reading_and_pinning_ask_for_the_passkey_unless_the_touchpad_is_open()
    {
        foreach (var action in new[] { "clipboard.get", "windows.list", "launcher.add" })
        {
            Assert.NotNull(RiskyActions.Describe(action, null));
            Assert.True(RiskyActions.CoveredByTouchpad(action));
        }

        Assert.Null(RiskyActions.Describe("clipboard.set", null));
        Assert.False(RiskyActions.CoveredByTouchpad("power.action"));
        Assert.False(RiskyActions.CoveredByTouchpad("status.peek"));
    }
}
