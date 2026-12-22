using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Remote.Input;

namespace PocketPC.Core.Tests;

/// <summary>The phone's touchpad on the PC: mouse actions, keys, why input is blocked, and nothing left held.</summary>
public sealed class TouchpadTests
{
    private readonly RecordingInputInjector _pc = new(1920, 1080);
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-06T12:00:00Z"));
    private readonly List<string> _log = [];
    private string? _gate;

    private TouchpadSession NewSession()
    {
        var session = new TouchpadSession(_pc, () => _gate, (what, result) => _log.Add(what + " | " + result), time: _time);
        session.Start();
        return session;
    }

    private static IReadOnlyList<JsonElement> Send(TouchpadSession session, object message) =>
        session.Handle(JsonSerializer.Serialize(message)).Select(r => JsonSerializer.SerializeToElement(r)).ToList();

    private static JsonElement? Find(IReadOnlyList<JsonElement> replies, string type) =>
        replies.FirstOrDefault(r => r.GetProperty("t").GetString() == type) is { ValueKind: JsonValueKind.Object } found ? found : null;

    [Fact]
    public void Hello_tells_the_phone_the_screen_and_that_input_reaches_the_pc()
    {
        var session = new TouchpadSession(_pc, () => null, (_, _) => { }, time: _time);
        var start = session.Start().Select(r => JsonSerializer.SerializeToElement(r)).ToList();

        var hello = Find(start, "hello")!.Value;
        Assert.Equal(1, hello.GetProperty("v").GetInt32());
        Assert.Equal(1920, hello.GetProperty("screen").GetProperty("w").GetInt32());
        Assert.False(hello.GetProperty("elevated").GetBoolean());
        Assert.Equal("ok", Find(start, "status")!.Value.GetProperty("state").GetString());
    }

    [Fact]
    public void Moves_clicks_scrolls_and_keys_reach_the_pc()
    {
        var session = NewSession();

        Send(session, new { t = "move", dx = 100, dy = -50 });
        Assert.Equal((1060, 490), _pc.Position);

        Send(session, new { t = "abs", x = 0.25, y = 0.5 });
        Assert.Equal((480, 540), _pc.Position);

        _pc.Clear();
        Send(session, new { t = "click", b = "left" });
        Send(session, new { t = "click", b = "right" });
        Send(session, new { t = "click", b = "middle" });
        Send(session, new { t = "click", b = "left", n = 2 });
        Assert.Equal(
            ["left down", "left up", "right down", "right up", "middle down", "middle up", "left down", "left up", "left down", "left up"],
            _pc.Events);

        Send(session, new { t = "scroll", v = -240, h = 120 });
        Assert.Equal(-240, _pc.WheelVertical);
        Assert.Equal(120, _pc.WheelHorizontal);

        _pc.Clear();
        Send(session, new { t = "key", k = "alt+tab" });
        Assert.Equal(["key 12 down", "key 09 down", "key 09 up", "key 12 up"], _pc.Events);
        Assert.Empty(_pc.HeldKeys);

        Send(session, new { t = "text", s = "héllo\n" });
        Assert.Equal("héllo", _pc.Typed);
        Assert.Contains("key 0D down", _pc.Events);
        Assert.Equal(9, session.Injected); // one per message that reached the PC
    }

    [Fact]
    public void Drag_holds_the_button_until_let_go()
    {
        var session = NewSession();
        Send(session, new { t = "button", b = "left", down = true });
        Send(session, new { t = "move", dx = 40, dy = 10 });
        Assert.Contains(PointerButton.Left, _pc.HeldButtons);
        Assert.Contains(PointerButton.Left, session.Held);

        Send(session, new { t = "button", b = "left", down = false });
        Assert.Empty(_pc.HeldButtons);
        Assert.Empty(session.Held);
        Assert.Contains("input.button left down | ok", _log);
        Assert.Contains("input.button left up | ok", _log);
    }

    [Fact]
    public void Nothing_stays_held_when_the_connection_ends_mid_drag()
    {
        var session = NewSession();
        Send(session, new { t = "button", b = "left", down = true });
        Send(session, new { t = "button", b = "right", down = true });

        var released = session.ReleaseAll("touchpad closed (connection lost)");

        Assert.Equal(2, released.Count);
        Assert.Empty(_pc.HeldButtons);
        Assert.Contains(_log, l => l.StartsWith("input.release | touchpad closed (connection lost): let go of", StringComparison.Ordinal));
    }

    [Fact]
    public void A_phone_that_goes_quiet_lets_go_after_two_seconds()
    {
        var session = NewSession();
        Send(session, new { t = "button", b = "left", down = true });

        _time.Advance(TimeSpan.FromSeconds(1.5));
        Assert.DoesNotContain(session.Poll(), r => JsonSerializer.SerializeToElement(r).GetProperty("t").GetString() == "released");
        Assert.Contains(PointerButton.Left, _pc.HeldButtons);

        _time.Advance(TimeSpan.FromSeconds(0.6));
        var replies = session.Poll().Select(r => JsonSerializer.SerializeToElement(r)).ToList();
        Assert.NotNull(Find(replies, "released"));
        Assert.Empty(_pc.HeldButtons);
    }

    [Fact]
    public void Administrator_window_in_front_is_reported_and_nothing_is_sent()
    {
        var session = NewSession();
        _pc.Block = new InputProbe("admin_window", "Task Manager");
        _time.Advance(TouchpadSession.ProbeReuse);
        _pc.Clear();

        var replies = Send(session, new { t = "click", b = "left" });

        Assert.Empty(_pc.Events);
        var status = Find(replies, "status")!.Value;
        Assert.Equal("blocked", status.GetProperty("state").GetString());
        Assert.Equal("admin_window", status.GetProperty("reason").GetString());
        Assert.Equal("Task Manager", status.GetProperty("window").GetString());
        Assert.Contains("input.click left | blocked: admin_window", _log);

        // Back to a normal window: input reaches the PC again, and the phone is told.
        _pc.Block = InputProbe.Clear;
        _time.Advance(TouchpadSession.ProbeReuse);
        var again = Send(session, new { t = "click", b = "left" });
        Assert.Equal("ok", Find(again, "status")!.Value.GetProperty("state").GetString());
        Assert.Equal(["left down", "left up"], _pc.Events);
    }

    [Fact]
    public void Secure_desktop_is_reported_and_a_held_button_is_still_let_go()
    {
        var session = NewSession();
        Send(session, new { t = "button", b = "left", down = true });
        _pc.Block = new InputProbe("secure_desktop", null);
        _time.Advance(TouchpadSession.ProbeReuse);

        var pong = Find(Send(session, new { t = "ping", i = 7 }), "pong")!.Value;
        Assert.Equal("blocked", pong.GetProperty("state").GetString());
        Assert.Equal("secure_desktop", pong.GetProperty("reason").GetString());
        Assert.Equal(7, pong.GetProperty("i").GetInt32());

        // Letting go is always sent, blocked or not.
        Send(session, new { t = "button", b = "left", down = false });
        Assert.Empty(_pc.HeldButtons);
    }

    [Fact]
    public void Real_mouse_on_the_pc_wins_and_lets_go_of_the_phones_drag()
    {
        var session = NewSession();
        Send(session, new { t = "button", b = "left", down = true });

        _gate = "local_input";
        var replies = session.Poll().Select(r => JsonSerializer.SerializeToElement(r)).ToList();

        Assert.Empty(_pc.HeldButtons);
        Assert.Equal("local_input", Find(replies, "status")!.Value.GetProperty("reason").GetString());
        _pc.Clear();
        Send(session, new { t = "move", dx = 5, dy = 5 });
        Assert.Empty(_pc.Events);
        Assert.Contains(_log, l => l.Contains("the PC's own mouse or keyboard was used", StringComparison.Ordinal));
    }

    [Fact]
    public void Emergency_stop_blocks_the_touchpad()
    {
        var session = NewSession();
        Send(session, new { t = "button", b = "middle", down = true });
        _gate = "phone_input_off";

        var replies = session.Poll().Select(r => JsonSerializer.SerializeToElement(r)).ToList();

        Assert.Equal("phone_input_off", Find(replies, "status")!.Value.GetProperty("reason").GetString());
        Assert.Empty(_pc.HeldButtons);
    }

    [Fact]
    public void Ctrl_alt_del_and_unknown_keys_are_refused_with_a_reason()
    {
        var session = NewSession();
        var cad = Find(Send(session, new { t = "key", k = "ctrl+alt+del" }), "error")!.Value;
        Assert.Equal("ctrl_alt_del", cad.GetProperty("error").GetString());
        Assert.Contains("real keyboard", cad.GetProperty("detail").GetString());

        Assert.Equal("unknown_key", Find(Send(session, new { t = "key", k = "hyper+q" }), "error")!.Value.GetProperty("error").GetString());
        Assert.Empty(_pc.Events);
    }

    [Fact]
    public void Typed_text_is_logged_by_length_only()
    {
        var session = NewSession();
        Send(session, new { t = "text", s = "hunter2" });
        Assert.Equal("hunter2", _pc.Typed);
        Assert.Contains("input.text (7 characters) | ok", _log);
        Assert.DoesNotContain(_log, l => l.Contains("hunter2", StringComparison.Ordinal));
    }

    [Fact]
    public void Flooding_drops_movement_but_never_buttons()
    {
        var session = NewSession();
        for (var i = 0; i < TouchpadSession.MaxEventsPerSecond + 50; i++)
        {
            Send(session, new { t = "move", dx = 1, dy = 0 });
        }

        Assert.Equal(TouchpadSession.MaxEventsPerSecond, _pc.Events.Count(e => e.StartsWith("move", StringComparison.Ordinal)));
        Send(session, new { t = "click", b = "left" });
        Assert.Contains("left up", _pc.Events);
    }

    [Fact]
    public void Debug_trace_reports_each_step_with_timestamps()
    {
        var session = NewSession();
        Send(session, new { t = "hello", debug = true });
        var trace = Find(Send(session, new { t = "click", b = "left", i = 42 }), "trace")!.Value;

        Assert.Equal(42, trace.GetProperty("i").GetInt32());
        Assert.Equal("click", trace.GetProperty("type").GetString());
        Assert.Equal("ok", trace.GetProperty("result").GetString());
        Assert.True(trace.GetProperty("done").GetInt64() >= trace.GetProperty("rx").GetInt64());
    }

    [Fact]
    public void Bad_messages_get_an_error_not_a_crash()
    {
        var session = NewSession();
        Assert.Equal("invalid", Find(session.Handle("not json").Select(r => JsonSerializer.SerializeToElement(r)).ToList(), "error")!.Value.GetProperty("error").GetString());
        Assert.Equal("invalid", Find(Send(session, new { t = "move", dx = "far" }), "error")!.Value.GetProperty("error").GetString());
        Assert.Equal("invalid", Find(Send(session, new { t = "click", b = "fourth" }), "error")!.Value.GetProperty("error").GetString());
        Assert.Equal("unknown_type", Find(Send(session, new { t = "teleport" }), "error")!.Value.GetProperty("error").GetString());
        Assert.Empty(_pc.Events);
    }

    [Theory]
    [InlineData("enter", new ushort[] { 0x0D })]
    [InlineData("ctrl+c", new ushort[] { 0x11, 0x43 })]
    [InlineData("ctrl+shift+esc", new ushort[] { 0x11, 0x10, 0x1B })]
    [InlineData("win", new ushort[] { 0x5B })]
    [InlineData("win+d", new ushort[] { 0x5B, 0x44 })]
    [InlineData("F5", new ushort[] { 0x74 })]
    public void Key_names_parse(string name, ushort[] expected)
    {
        Assert.True(KeyCombos.TryParse(name, out var keys, out var error));
        Assert.Null(error);
        Assert.Equal(expected, keys);
    }

    [Theory]
    [InlineData("ctrl+alt+delete", "ctrl_alt_del")]
    [InlineData("ctrl", "unknown_key")]
    [InlineData("ctrl+ctrl+c", "unknown_key")]
    [InlineData("a+b", "unknown_key")]
    [InlineData("", "unknown_key")]
    public void Bad_key_names_are_refused(string name, string expectedError)
    {
        Assert.False(KeyCombos.TryParse(name, out _, out var error));
        Assert.Equal(expectedError, error);
    }
}
