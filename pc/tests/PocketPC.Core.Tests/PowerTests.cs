using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Power;

namespace PocketPC.Core.Tests;

internal sealed class FakePowerBackend : IPowerBackend
{
    public bool KeepAwake { get; private set; }

    public List<PowerAction> Executed { get; } = [];

    public bool Refuse { get; set; }

    public bool? Night { get; set; } = false;

    public bool? Quiet { get; set; } = false;

    /// <summary>Windows ignores the change (an update changed the undocumented layout).</summary>
    public bool Ignore { get; set; }

    /// <summary>Runs while the action is "executing" (sleep only returns once the PC wakes up).</summary>
    public Action? During { get; set; }

    /// <summary>Why Windows refuses PocketPC's power request (null: it takes it).</summary>
    public string? KeepAwakeRefusal { get; set; }

    private bool _awake;

    public void SetKeepAwake(bool on)
    {
        KeepAwake = on;
        _awake = on && KeepAwakeRefusal is null;
    }

    KeepAwakeStatus? IPowerBackend.KeepAwake => new(KeepAwake, _awake, _awake == KeepAwake ? null : KeepAwakeRefusal);

    public bool Execute(PowerAction action)
    {
        During?.Invoke();
        if (Refuse)
        {
            return false;
        }

        Executed.Add(action);
        return true;
    }

    public bool? NightLight() => Night;

    public bool SetNightLight(bool on)
    {
        if (!Ignore)
        {
            Night = on;
        }

        return true;
    }

    public bool? NotificationsOff() => Quiet;

    public bool SetNotificationsOff(bool off)
    {
        if (!Ignore)
        {
            Quiet = off;
        }

        return true;
    }
}

public sealed class PowerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakePowerBackend _backend = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 22, 0, 0, TimeSpan.Zero));
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly DeviceStore _devices;
    private RemoteControl _remote = null!;
    private PowerController _power = null!;
    private readonly List<PendingPower?> _shown = [];

    public PowerTests()
    {
        _devices = new DeviceStore(_dir.Paths.Devices);
        _devices.Add(_phone);
        Create();
    }

    public void Dispose()
    {
        _power.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    private void Create()
    {
        _remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog), time: _time);
        _power = new PowerController(_backend, _remote, _dir.Paths.Power, time: _time);
        _power.PendingChanged += (_, pending) => _shown.Add(pending);
    }

    private void Restart()
    {
        _power.Dispose();
        _remote.Dispose();
        Create();
    }

    private Task<RemoteReply> Run(string action, object args) =>
        _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);

    private JsonElement Section => _remote.State.Snapshot()[PowerController.Section];

    private string Log => File.ReadAllText(_dir.Paths.CommandLog);

    [Fact]
    public async Task Keep_awake_with_a_timer_turns_itself_off()
    {
        Assert.True((await Run("power.keepAwake", new { on = true, minutes = 30 })).IsOk);
        Assert.True(_backend.KeepAwake);
        Assert.True(Section.GetProperty("keepAwake").GetProperty("on").GetBoolean());
        Assert.Equal(_time.GetUtcNow().AddMinutes(30), Section.GetProperty("keepAwake").GetProperty("until").GetDateTimeOffset());

        _time.Advance(TimeSpan.FromMinutes(29));
        Assert.True(_backend.KeepAwake);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(_backend.KeepAwake);
        Assert.False(Section.GetProperty("keepAwake").GetProperty("on").GetBoolean());
        Assert.Contains("PC (timer) | - | power.keepAwake | off (timer ended)", Log);
    }

    [Fact]
    public async Task Keep_awake_tells_the_phone_Windows_took_the_request()
    {
        Assert.True((await Run("power.keepAwake", new { on = true })).IsOk);
        var awake = Section.GetProperty("keepAwake");
        Assert.True(awake.GetProperty("on").GetBoolean());
        Assert.True(awake.GetProperty("active").GetBoolean());
        Assert.Equal(JsonValueKind.Null, awake.GetProperty("problem").ValueKind);

        Assert.True((await Run("power.keepAwake", new { on = false })).IsOk);
        Assert.False(Section.GetProperty("keepAwake").GetProperty("active").GetBoolean());
    }

    [Fact]
    public async Task Keep_awake_that_Windows_refused_is_a_failure_with_the_reason_not_an_OK()
    {
        _backend.KeepAwakeRefusal = "Windows refused PocketPC's power request (error 5).";

        var reply = await Run("power.keepAwake", new { on = true });

        Assert.False(reply.IsOk);
        Assert.Equal("not_applied", reply.Error);
        Assert.Equal(_backend.KeepAwakeRefusal, reply.Detail);
        var awake = Section.GetProperty("keepAwake");
        Assert.True(awake.GetProperty("on").GetBoolean()); // still wanted: retried on the next start
        Assert.False(awake.GetProperty("active").GetBoolean());
        Assert.Equal(_backend.KeepAwakeRefusal, awake.GetProperty("problem").GetString());
    }

    [Fact]
    public async Task Keep_awake_survives_a_restart_unless_its_time_ran_out()
    {
        await Run("power.keepAwake", new { on = true });
        _backend.SetKeepAwake(false); // the process ended: Windows dropped the power request
        Restart();
        Assert.True(_backend.KeepAwake);
        Assert.Equal(JsonValueKind.Null, Section.GetProperty("keepAwake").GetProperty("until").ValueKind);

        await Run("power.keepAwake", new { on = true, minutes = 10 });
        _backend.SetKeepAwake(false);
        _power.Dispose();
        _time.Advance(TimeSpan.FromMinutes(11)); // PocketPC was closed past the end
        _remote.Dispose();
        Create();
        Assert.False(_backend.KeepAwake);
        Assert.False(Section.GetProperty("keepAwake").GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task Power_actions_need_confirmation_and_run_after_the_countdown()
    {
        Assert.Equal("confirm_required", (await Run("power.action", new { action = "shutdown" })).Error);
        Assert.Equal("confirm_required", (await Run("power.action", new { action = "shutdown", confirm = false })).Error);
        Assert.Equal("invalid_args", (await Run("power.action", new { action = "explode", confirm = true })).Error);
        Assert.Empty(_shown);

        var reply = await Run("power.action", new { action = "shutdown", confirm = true });
        Assert.Equal(10, reply.Result!.Value.GetProperty("seconds").GetInt32());
        var pending = Section.GetProperty("pending");
        Assert.Equal("shutdown", pending.GetProperty("action").GetString());
        Assert.Equal(10, pending.GetProperty("secondsLeft").GetInt32());
        Assert.Equal("Pixel", pending.GetProperty("by").GetString());
        Assert.Equal(PowerAction.Shutdown, Assert.Single(_shown)!.Action); // the PC shows the countdown

        _time.Advance(TimeSpan.FromSeconds(9));
        Assert.Empty(_backend.Executed);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([PowerAction.Shutdown], _backend.Executed);
        Assert.Equal(JsonValueKind.Null, Section.GetProperty("pending").ValueKind);
        Assert.Null(_shown[^1]);
        Assert.Contains("PC (countdown) | - | power.shutdown | done (asked by Pixel)", Log);
    }

    [Fact]
    public async Task A_countdown_can_be_cancelled_from_the_phone_or_the_PC()
    {
        await Run("power.action", new { action = "restart", confirm = true, seconds = 30 });
        Assert.Equal("already_pending", (await Run("power.action", new { action = "sleep", confirm = true })).Error);

        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.True((await Run("power.cancel", new { })).IsOk);
        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.Empty(_backend.Executed);
        Assert.Equal("nothing_pending", (await Run("power.cancel", new { })).Error);

        await Run("power.action", new { action = "lock", confirm = true });
        _power.CancelFromPc();
        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.Empty(_backend.Executed);
        Assert.Contains("PC (countdown) | - | power.cancel | lock cancelled at the PC", Log);
        Assert.Equal("invalid_args", (await Run("power.action", new { action = "lock", confirm = true, seconds = 2 })).Error);
    }

    [Fact]
    public async Task The_phone_hears_the_countdown_ended_before_the_PC_sleeps()
    {
        JsonValueKind? pendingWhileAsleep = null;
        _backend.During = () => pendingWhileAsleep = Section.GetProperty("pending").ValueKind;
        await Run("power.action", new { action = "sleep", confirm = true });
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(JsonValueKind.Null, pendingWhileAsleep);
        Assert.Equal([PowerAction.Sleep], _backend.Executed);
    }

    [Fact]
    public async Task Windows_refusing_is_reported()
    {
        _backend.Refuse = true;
        await Run("power.action", new { action = "sleep", confirm = true });
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("sleep", Section.GetProperty("lastError").GetString());
        Assert.Contains("PC (countdown) | - | power.sleep | Windows refused", Log);
    }

    [Fact]
    public async Task Night_light_and_do_not_disturb_are_checked_after_changing()
    {
        Assert.True((await Run("power.nightLight", new { on = true })).IsOk);
        Assert.True(Section.GetProperty("nightLight").GetBoolean());
        Assert.True((await Run("power.doNotDisturb", new { on = true })).IsOk);
        Assert.True(Section.GetProperty("doNotDisturb").GetBoolean());

        _backend.Ignore = true;
        Assert.Equal("not_applied", (await Run("power.nightLight", new { on = false })).Error);

        _backend.Night = null;
        Assert.Equal("not_supported", (await Run("power.nightLight", new { on = true })).Error);
        Assert.Equal(JsonValueKind.Null, Section.GetProperty("nightLight").ValueKind);
    }
}
