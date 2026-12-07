using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Input;
using PocketPC.TestHost;
using Xunit;

namespace PocketPC.Core.Tests;

/// <summary>What the focus probe says on the PC, for the tests.</summary>
internal sealed class FakeTextFocus : ITextFocusProbe
{
    public bool Editable { get; set; }

    public Exception? Throw { get; set; }

    public int Calls { get; private set; }

    public bool FocusIsEditable()
    {
        Calls++;
        if (Throw is not null)
        {
            throw Throw;
        }

        return Editable;
    }
}

/// <summary>
/// The phone opens its keyboard by itself when a text box on the PC gets the focus: the PC says so (yes/no only) while
/// a phone streams, and looks at nothing otherwise.
/// </summary>
public sealed class TextFocusTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 7, 13, 0, 0, TimeSpan.Zero));
    private readonly FakeTextFocus _probe = new();
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Redmi",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly RemoteControl _remote;
    private readonly TextFocusWatcher _watcher;

    public TextFocusTests()
    {
        var devices = new DeviceStore(_dir.Paths.Devices);
        devices.Add(_phone);
        _remote = new RemoteControl(devices, new CommandLog(_dir.Paths.CommandLog), time: _time);
        _watcher = new TextFocusWatcher(_remote.State, _probe, time: _time);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void Nothing_is_looked_at_while_no_phone_streams()
    {
        _probe.Editable = true;
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.False(_watcher.Watching);
        Assert.Equal(0, _probe.Calls);
        Assert.False(Editable(), "no text box is reported without a stream");

        // The Remote tab alone (no stream) doesn't start it either.
        using var remoteTab = _remote.State.Subscribe(_phone);
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(0, _probe.Calls);
    }

    [Fact]
    public void A_streaming_phone_is_told_when_a_text_box_gets_and_loses_the_focus()
    {
        using var stream = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false));
        Assert.True(_watcher.Watching);
        Assert.False(Editable());

        _probe.Editable = true;
        _time.Advance(TextFocusWatcher.Interval);
        Assert.True(Editable(), "a text box has the focus");

        _probe.Editable = false;
        _time.Advance(TextFocusWatcher.Interval);
        Assert.False(Editable(), "focus moved on (a button, the game)");
    }

    [Fact]
    public void When_the_stream_ends_it_stops_looking_and_says_no_text_box()
    {
        var stream = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false));
        _probe.Editable = true;
        _time.Advance(TextFocusWatcher.Interval);
        Assert.True(Editable());

        stream.Dispose();
        var calls = _probe.Calls;
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.False(_watcher.Watching);
        Assert.Equal(calls, _probe.Calls);
        Assert.False(Editable(), "the next stream doesn't start with a stale yes");
    }

    [Fact]
    public void Only_a_yes_or_no_leaves_the_PC()
    {
        using var stream = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false));
        _probe.Editable = true;
        _time.Advance(TextFocusWatcher.Interval);

        var section = _remote.State.Snapshot()[TextFocusWatcher.Section];
        Assert.Equal("{\"editable\":true}", section.GetRawText());
    }

    [Fact]
    public void A_probe_that_fails_reads_as_no_text_box()
    {
        using var stream = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false));
        _probe.Editable = true;
        _time.Advance(TextFocusWatcher.Interval);
        Assert.True(Editable());

        _probe.Throw = new InvalidOperationException("UI Automation isn't available");
        _time.Advance(TextFocusWatcher.Interval);

        Assert.False(Editable());
        Assert.True(_watcher.Watching, "keeps trying: it may work again");
    }

    private bool Editable() =>
        _remote.State.Snapshot()[TextFocusWatcher.Section].GetProperty("editable").GetBoolean();
}
