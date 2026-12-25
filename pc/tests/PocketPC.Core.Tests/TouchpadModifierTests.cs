using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Input;

namespace PocketPC.Core.Tests;

/// <summary>Sticky modifiers on the PC: held around keys, clicks, drags and scrolling, and never left down.</summary>
public sealed class TouchpadModifierTests
{
    private readonly RecordingInputInjector _pc = new(1920, 1080);
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-25T12:00:00Z"));
    private readonly List<string> _log = [];
    private string? _gate;

    private TouchpadSession NewSession(PendingReleases? releases = null)
    {
        var session = new TouchpadSession(_pc, () => _gate, (what, result) => _log.Add(what + " | " + result), time: _time, releases: releases);
        session.Start();
        return session;
    }

    private static List<JsonElement> Send(TouchpadSession session, object message) =>
        session.Handle(JsonSerializer.Serialize(message)).Select(r => JsonSerializer.SerializeToElement(r)).ToList();

    private static string? Error(List<JsonElement> replies) =>
        replies.Where(r => r.GetProperty("t").GetString() == "error").Select(r => r.GetProperty("error").GetString()).FirstOrDefault();

    [Fact]
    public void Hello_says_what_this_pc_can_do()
    {
        var hello = JsonSerializer.SerializeToElement(new TouchpadSession(_pc, () => null, (_, _) => { }, time: _time).Start()[0]);
        Assert.Equal(["modifiers", "char", "nudge", "app"], hello.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
    }

    [Fact]
    public void A_one_shot_modifier_is_held_around_one_click_only()
    {
        var session = NewSession();
        Send(session, new { t = "click", b = "left", m = new[] { "ctrl" } });
        Send(session, new { t = "click", b = "left" });

        Assert.Equal(["key 11 down", "left down", "left up", "key 11 up", "left down", "left up"], _pc.Events);
        Assert.Empty(session.HeldModifiers);
        Assert.Contains("input.click ctrl+left | ok", _log);
    }

    [Fact]
    public void Modifiers_combine_with_keys_shortcuts_and_scrolling()
    {
        var session = NewSession();
        Send(session, new { t = "key", k = "tab", m = new[] { "ctrl", "shift" } });
        Assert.Equal(["key 11 down", "key 10 down", "key 09 down", "key 09 up", "key 10 up", "key 11 up"], _pc.Events);

        _pc.Clear();
        Send(session, new { t = "key", k = "ctrl+z", m = new[] { "ctrl", "shift" } }); // Ctrl isn't pressed twice
        Assert.Equal(["key 11 down", "key 10 down", "key 5A down", "key 5A up", "key 10 up", "key 11 up"], _pc.Events);

        _pc.Clear();
        Send(session, new { t = "scroll", v = 120, h = 0, m = new[] { "ctrl" } });
        Assert.Equal(["key 11 down", "wheel 120 0", "key 11 up"], _pc.Events);
    }

    [Fact]
    public void A_locked_modifier_stays_a_moment_so_alt_tab_walks_through_windows()
    {
        var session = NewSession();
        for (var i = 0; i < 3; i++)
        {
            Send(session, new { t = "key", k = "tab", m = new[] { "alt" }, keep = true });
            _time.Advance(TimeSpan.FromMilliseconds(400));
            session.Poll();
        }

        Assert.Single(_pc.Events, e => e == "key 12 down");
        Assert.Equal(3, _pc.Events.Count(e => e == "key 09 down"));
        Assert.Equal([KeyCombos.Alt], session.HeldModifiers);

        _time.Advance(TouchpadSession.ModifierLinger);
        session.Poll();
        Assert.Empty(_pc.HeldKeys); // let go by itself: nothing is held while nothing happens
        Assert.DoesNotContain("key E8 down", _pc.Events); // Tab was pressed with it: no menu would open

        Send(session, new { t = "key", k = "tab", m = new[] { "alt" }, keep = true });
        Assert.Equal(2, _pc.Events.Count(e => e == "key 12 down")); // still locked on the phone: pressed again
    }

    [Fact]
    public void Letting_go_of_alt_or_win_after_a_click_opens_no_menu()
    {
        var session = NewSession();
        Send(session, new { t = "click", b = "left", m = new[] { "alt" } });
        Assert.Equal(["key 12 down", "left down", "left up", "key E8 down", "key E8 up", "key 12 up"], _pc.Events);
    }

    [Fact]
    public void A_drag_keeps_its_modifier_until_the_drop()
    {
        var session = NewSession();
        Send(session, new { t = "button", b = "left", down = true, m = new[] { "ctrl" } });
        Send(session, new { t = "move", dx = 50, dy = 0 });
        _time.Advance(TimeSpan.FromSeconds(1.5));
        Send(session, new { t = "ping", i = 1 });
        session.Poll();
        Assert.Contains(KeyCombos.Control, _pc.HeldKeys);

        Send(session, new { t = "button", b = "left", down = false });
        Assert.Equal(["key 11 down", "left down", "move 50 0", "left up", "key 11 up"], _pc.Events);
    }

    [Theory]
    [InlineData("connection")]
    [InlineData("quiet")]
    [InlineData("local_input")]
    [InlineData("phone_input_off")]
    [InlineData("release")]
    public void Modifiers_are_always_let_go_of(string how)
    {
        var session = NewSession();
        Send(session, new { t = "button", b = "left", down = true, m = new[] { "ctrl", "shift", "alt", "win" } });
        Assert.Equal(4, _pc.HeldKeys.Count);

        switch (how)
        {
            case "connection":
                Assert.Equal(["left button", "ctrl key", "shift key", "alt key", "win key"], session.ReleaseAll("touchpad closed (connection lost)"));
                break;
            case "quiet":
                _time.Advance(TouchpadSession.QuietRelease);
                session.Poll();
                break;
            case "release":
                Send(session, new { t = "release" });
                break;
            default:
                _gate = how;
                session.Poll();
                break;
        }

        Assert.Empty(_pc.HeldKeys);
        Assert.Empty(_pc.HeldButtons);
        Assert.Empty(session.HeldModifiers);
    }

    [Fact]
    public void Nothing_is_pressed_while_the_pc_refuses_input()
    {
        var session = NewSession();
        _gate = "local_input";
        Send(session, new { t = "click", b = "left", m = new[] { "ctrl" } });
        Send(session, new { t = "char", c = "z", m = new[] { "ctrl" } });
        Assert.Empty(_pc.Events);
    }

    [Fact]
    public void A_release_windows_dropped_is_sent_again_once_input_gets_through()
    {
        using var releases = new PendingReleases(_pc, _time);
        var session = NewSession(releases);
        _pc.DropWhileBlocked = true;
        Send(session, new { t = "button", b = "left", down = true, m = new[] { "ctrl" } });

        // An administrator window comes to the front, then the connection drops: Windows ignores the releases.
        _pc.Block = new InputProbe("admin_window", "Task Manager");
        session.ReleaseAll("touchpad closed (connection lost)");
        Assert.Contains(KeyCombos.Control, _pc.HeldKeys);
        Assert.Contains(PointerButton.Left, _pc.HeldButtons);
        Assert.True(releases.Any);

        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Contains(KeyCombos.Control, _pc.HeldKeys);

        _pc.Block = InputProbe.Clear;
        _time.Advance(PendingReleases.RetryInterval);
        Assert.Empty(_pc.HeldKeys);
        Assert.Empty(_pc.HeldButtons);
        Assert.False(releases.Any);
    }

    [Fact]
    public void Letters_from_the_phones_keyboard_become_the_pcs_keys()
    {
        var session = NewSession();
        Send(session, new { t = "char", c = "Z", m = new[] { "ctrl" } }); // the keyboard's automatic capital: still Ctrl+Z
        Assert.Equal(["key 11 down", "key 5A down", "key 5A up", "key 11 up"], _pc.Events);

        _pc.Clear();
        Send(session, new { t = "char", c = "è", m = new[] { "ctrl" } }); // a key on the PC's (Italian) keyboard
        Assert.Contains("key BA down", _pc.Events);

        _pc.Clear();
        Send(session, new { t = "char", c = "ù", m = new[] { "ctrl" } }); // no key for it here: typed
        Assert.Equal("ù", _pc.Typed);
        Assert.Empty(_pc.HeldKeys);
        Assert.DoesNotContain(_log, l => l.Contains('ù') || l.Contains('è'));
    }

    [Fact]
    public void Nudge_moves_by_exact_pixels()
    {
        var session = NewSession();
        for (var i = 0; i < 3; i++)
        {
            Send(session, new { t = "nudge", dx = 1, dy = 0 });
        }

        Send(session, new { t = "nudge", dx = 0, dy = -1 });
        Assert.Equal((963, 539), _pc.Position);
    }

    [Fact]
    public void Ctrl_alt_del_cannot_be_put_together_from_modifiers()
    {
        var session = NewSession();
        Assert.Equal("ctrl_alt_del", Error(Send(session, new { t = "key", k = "delete", m = new[] { "ctrl", "alt" } })));
        Assert.Equal("ctrl_alt_del", Error(Send(session, new { t = "key", k = "alt+delete", m = new[] { "ctrl" } })));
        Assert.Empty(_pc.Events);
    }

    [Fact]
    public void Bad_modifiers_are_refused_and_press_nothing()
    {
        var session = NewSession();
        Assert.Equal("invalid", Error(Send(session, new { t = "click", b = "left", m = new[] { "hyper" } })));
        Assert.Equal("invalid", Error(Send(session, new { t = "click", b = "left", m = "ctrl" })));
        Assert.Equal("invalid", Error(Send(session, new { t = "char", c = "ab" })));
        Assert.Empty(_pc.Events);
    }

    [Fact]
    public void Accented_italian_text_arrives_as_written()
    {
        var session = NewSession();
        const string Sentence = "Perché no? È già lunedì: più tardi andrò in città, così finirà.";
        Send(session, new { t = "text", s = Sentence });
        Assert.Equal(Sentence, _pc.Typed);
    }

    [Theory]
    [InlineData("ctrl+plus", 0xBB)]
    [InlineData("ctrl+minus", 0xBD)]
    [InlineData("f13", 0x7C)]
    [InlineData("f24", 0x87)]
    public void New_key_names_parse(string name, ushort key)
    {
        Assert.True(KeyCombos.TryParse(name, out var keys, out _));
        Assert.Equal(key, keys[^1]);
    }

    [Fact]
    public void The_program_in_front_is_known_while_a_touchpad_is_open_but_published_only_for_a_stream()
    {
        using var dir = new TempDir();
        var devices = new DeviceStore(dir.Paths.Devices);
        var phone = new PairedDevice { Id = "0123456789abcdef", Name = "Phone", CertificateFingerprint = new string('a', 64), PairedAt = DateTimeOffset.UnixEpoch };
        devices.Add(phone);
        using var remote = new RemoteControl(devices, new CommandLog(dir.Paths.CommandLog), time: _time);
        var probe = new FakeForegroundApp { App = ForegroundApp.From("obs64", "OBS Studio") };
        using var watcher = new ForegroundAppWatcher(remote.State, probe, time: _time);

        var touchpad = watcher.BeginWatch();
        _time.Advance(ForegroundAppWatcher.Interval);
        Assert.Equal("obs64", watcher.Current?.App);
        Assert.False(remote.State.Snapshot().ContainsKey(ForegroundAppWatcher.Section));

        using (remote.State.Subscribe(phone, new LiveOptions(Streaming: true, Overlay: false)))
        {
            Assert.True(remote.State.Snapshot().ContainsKey(ForegroundAppWatcher.Section)); // the stream is told at once
        }

        Assert.False(remote.State.Snapshot().ContainsKey(ForegroundAppWatcher.Section));
        Assert.True(watcher.Watching);
        touchpad.Dispose();
        Assert.False(watcher.Watching);
        Assert.Null(watcher.Current);
    }
}
