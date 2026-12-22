using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Status;

namespace PocketPC.Core.Tests;

public sealed class StatusTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 20, 0, 0, TimeSpan.Zero));
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly DeviceStore _devices;
    private readonly FakeSampler _sampler = new();
    private readonly FakeObs _obs = new();
    private readonly FakePeek _peek = new();
    private RemoteControl _remote = null!;
    private StatusController _status = null!;

    public StatusTests()
    {
        _devices = new DeviceStore(_dir.Paths.Devices);
        _devices.Add(_phone);
        Create(_obs, _peek);
    }

    public void Dispose()
    {
        _status.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    private void Create(IObs? obs, IPeekSource? peek)
    {
        _remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog), time: _time);
        _status = new StatusController(_sampler, obs, peek, _remote, _dir.Paths.Status, time: _time);
    }

    /// <summary>Like restarting the companion: settings and the log stay on disk.</summary>
    private void Restart(IObs? obs, IPeekSource? peek)
    {
        _status.Dispose();
        _remote.Dispose();
        Create(obs, peek);
    }

    private JsonElement Section => _remote.State.Snapshot()[StatusController.Section];

    private string Log => File.Exists(_dir.Paths.CommandLog) ? File.ReadAllText(_dir.Paths.CommandLog) : "";

    private Task<RemoteReply> Run(string action, object args) =>
        _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);

    [Fact]
    public void Nothing_is_measured_while_no_phone_watches()
    {
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(0, _sampler.Starts);
        Assert.Equal(0, _sampler.Samples);
        Assert.Equal(0, _obs.Starts);
        Assert.False(_status.Watching);
        var section = Section;
        Assert.False(section.GetProperty("watching").GetBoolean());
        Assert.Equal(JsonValueKind.Null, section.GetProperty("cpu").ValueKind);
        Assert.Equal(JsonValueKind.Null, section.GetProperty("streamPilot").ValueKind);
        Assert.False(section.GetProperty("peekAllowed").GetBoolean());
        Assert.Equal(2, section.GetProperty("sampleSeconds").GetInt32());
    }

    [Fact]
    public void Samples_every_two_seconds_only_while_a_phone_watches()
    {
        var subscription = _remote.State.Subscribe(_phone);

        Assert.True(_status.Watching);
        Assert.Equal(1, _sampler.Starts);
        Assert.Equal(1, _sampler.Samples); // right away, not after the first interval
        var section = Section;
        Assert.True(section.GetProperty("watching").GetBoolean());
        Assert.Equal(12.3, section.GetProperty("cpu").GetDouble());
        Assert.Equal(8192, section.GetProperty("ramUsedMb").GetInt64());
        Assert.Equal(32768, section.GetProperty("ramTotalMb").GetInt64());
        Assert.Equal(45.7, section.GetProperty("gpu").GetDouble()); // rounded to one decimal
        Assert.Equal(61.0, section.GetProperty("gpuTemp").GetDouble());
        Assert.Equal("LibreHardwareMonitor", section.GetProperty("cpuTempSource").GetString());
        Assert.True(section.GetProperty("streamPilot").GetBoolean());

        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(2, _sampler.Samples);
        _sampler.Next = _sampler.Next with { Cpu = 80 };
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(3, _sampler.Samples);
        Assert.Equal(80, Section.GetProperty("cpu").GetDouble());

        // A second phone doesn't start a second sampler.
        var second = _remote.State.Subscribe(_phone);
        Assert.Equal(1, _sampler.Starts);
        second.Dispose();
        Assert.True(_status.Watching);

        subscription.Dispose();
        Assert.False(_status.Watching);
        Assert.Equal(1, _sampler.Stops);
        section = Section;
        Assert.False(section.GetProperty("watching").GetBoolean());
        Assert.Equal(JsonValueKind.Null, section.GetProperty("cpu").ValueKind); // no stale numbers
        Assert.Equal(JsonValueKind.Null, section.GetProperty("ramTotalMb").ValueKind);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(3, _sampler.Samples);
    }

    [Fact]
    public void A_failing_sampler_leaves_the_numbers_empty()
    {
        _sampler.Throw = true;
        using var subscription = _remote.State.Subscribe(_phone);
        _time.Advance(TimeSpan.FromSeconds(4));

        Assert.True(Section.GetProperty("watching").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Section.GetProperty("cpu").ValueKind);

        _sampler.Throw = false;
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(12.3, Section.GetProperty("cpu").GetDouble());
    }

    [Fact]
    public void OBS_connects_while_watching_and_stays_for_the_grace_period()
    {
        Assert.Equal(JsonValueKind.Object, Section.GetProperty("obs").ValueKind);
        Assert.Equal("stopped", Section.GetProperty("obs").GetProperty("state").GetString());

        var subscription = _remote.State.Subscribe(_phone);
        Assert.True(_obs.Running);
        Assert.Equal(1, _obs.Starts);

        _obs.Set(new ObsState("connected", Streaming: true, Recording: false));
        var obs = Section.GetProperty("obs");
        Assert.Equal("connected", obs.GetProperty("state").GetString());
        Assert.True(obs.GetProperty("streaming").GetBoolean());
        Assert.False(obs.GetProperty("recording").GetBoolean());

        // The phone leaves for a moment and comes back: OBS stays connected.
        subscription.Dispose();
        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.True(_obs.Running);
        subscription = _remote.State.Subscribe(_phone);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.True(_obs.Running);
        Assert.Equal(0, _obs.Stops);

        // Gone for good: OBS is let go after the grace period.
        subscription.Dispose();
        _time.Advance(StatusController.ObsGrace - TimeSpan.FromSeconds(1));
        Assert.True(_obs.Running);
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.False(_obs.Running);
        Assert.Equal(1, _obs.Stops);
        Assert.Equal("stopped", Section.GetProperty("obs").GetProperty("state").GetString());
    }

    [Fact]
    public void Without_OBS_support_the_section_says_null()
    {
        Restart(null, null);

        Assert.Equal(JsonValueKind.Null, Section.GetProperty("obs").ValueKind);
    }

    [Fact]
    public async Task Peek_is_off_by_default_and_the_phone_cannot_switch_it_on()
    {
        Assert.False(_status.PeekAllowed);
        var reply = await Run("status.peek", new { });

        Assert.Equal("peek_off", reply.Error);
        Assert.Equal(403, reply.Status);
        Assert.Equal(0, _peek.Captures);
        Assert.Contains("| Pixel [01234567] | - | status.peek | peek_off |", Log);

        // There is no phone command that switches it on.
        Assert.Equal("unknown_action", (await Run("status.setPeekAllowed", new { allowed = true })).Error);
        Assert.Equal("unknown_action", (await Run("status.peekAllowed", new { on = true })).Error);
        Assert.False(_status.PeekAllowed);
    }

    [Fact]
    public async Task Peek_switched_on_at_the_PC_sends_a_small_screenshot_and_logs_it()
    {
        _status.SetPeekAllowed(true, "tray");

        Assert.True(_status.PeekAllowed);
        Assert.True(Section.GetProperty("peekAllowed").GetBoolean());
        Assert.Contains("PC (tray) | - | status.peekAllowed | on", Log);

        var reply = await Run("status.peek", new { maxWidth = 320 });

        Assert.True(reply.IsOk, reply.Error);
        Assert.Equal(320, _peek.LastMaxWidth);
        var result = reply.Result!.Value;
        Assert.Equal(_peek.Jpeg, Convert.FromBase64String(result.GetProperty("image").GetString()!));
        Assert.Equal(320, result.GetProperty("width").GetInt32());
        Assert.Equal(180, result.GetProperty("height").GetInt32());
        Assert.True(result.TryGetProperty("at", out _));
        Assert.Contains("| Pixel [01234567] | - | status.peek {\"maxWidth\":320} | ok: screenshot sent (320×180) |", Log);
        Assert.DoesNotContain(result.GetProperty("image").GetString()!, Log); // the picture itself is never logged

        // Default size.
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await Run("status.peek", new { })).IsOk);
        Assert.Equal(StatusController.DefaultPeekWidth, _peek.LastMaxWidth);

        // Remembered across restarts; switched off again at the PC.
        Restart(_obs, _peek);
        Assert.True(_status.PeekAllowed);
        _status.SetPeekAllowed(false, "tray");
        Assert.Contains("PC (tray) | - | status.peekAllowed | off", Log);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("peek_off", (await Run("status.peek", new { })).Error);
        Restart(_obs, _peek);
        Assert.False(_status.PeekAllowed);
    }

    [Fact]
    public async Task Peek_is_rate_limited_checks_its_size_and_reports_capture_failures()
    {
        _status.SetPeekAllowed(true, "tray");

        Assert.True((await Run("status.peek", new { })).IsOk);
        var again = await Run("status.peek", new { });
        Assert.Equal("rate_limited", again.Error);
        Assert.Equal(429, again.Status);
        Assert.Equal(1, _peek.Captures);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await Run("status.peek", new { })).IsOk);

        Assert.Equal("invalid_args", (await Run("status.peek", new { maxWidth = 100 })).Error);
        Assert.Equal("invalid_args", (await Run("status.peek", new { maxWidth = 5000 })).Error);

        _time.Advance(TimeSpan.FromSeconds(1));
        _peek.Fail = true;
        var failed = await Run("status.peek", new { });
        Assert.Equal("capture_failed", failed.Error);
        Assert.Equal(502, failed.Status);
    }

    [Fact]
    public void Disposing_stops_sampling_and_OBS()
    {
        using var subscription = _remote.State.Subscribe(_phone);
        Assert.True(_obs.Running);

        _status.Dispose();

        Assert.False(_obs.Running);
        Assert.True(_sampler.Stops >= 1);
        var samples = _sampler.Samples;
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(samples, _sampler.Samples);
    }

    [Fact]
    public void A_missing_reading_comes_with_why_and_the_one_step_that_fixes_it()
    {
        const string fix = "In LibreHardwareMonitor: Options > Remote Web Server > Run.";
        _sampler.Next = _sampler.Next with
        {
            CpuTemp = null,
            CpuTempSource = null,
            Notes = new Dictionary<string, MetricNote>
            {
                [StatusSample.CpuTempKey] = MetricNote.NeedsSetup("LibreHardwareMonitor runs, but its web server is off.", fix),
            },
        };

        using var watching = _remote.State.Subscribe(_phone);

        var section = Section;
        Assert.Equal(JsonValueKind.Null, section.GetProperty("cpuTemp").ValueKind);
        var note = section.GetProperty("notes").GetProperty("cpuTemp");
        Assert.Equal("needs_setup", note.GetProperty("state").GetString());
        Assert.Contains("web server", note.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal(fix, note.GetProperty("fix").GetString());

        // Readings that are there carry no note.
        Assert.False(section.GetProperty("notes").TryGetProperty("cpu", out _));
        Assert.False(section.GetProperty("notes").TryGetProperty("gpuTemp", out _));
    }

    [Fact]
    public void A_reading_left_empty_without_a_reason_is_still_explained()
    {
        _sampler.Next = _sampler.Next with { Gpu = null, GpuMemoryUsedMb = null, Notes = null };

        using var watching = _remote.State.Subscribe(_phone);

        var notes = Section.GetProperty("notes");
        foreach (var key in new[] { "gpu", "gpuMemory" })
        {
            Assert.Equal("unavailable", notes.GetProperty(key).GetProperty("state").GetString());
            Assert.Equal(StatusController.NoReason, notes.GetProperty(key).GetProperty("reason").GetString());
        }
    }

    [Fact]
    public void The_phone_sees_which_card_the_GPU_numbers_come_from_and_its_memory_size()
    {
        _sampler.Next = _sampler.Next with
        {
            GpuSource = "AMD ADL",
            GpuName = "Radeon RX 580 Series",
            GpuMemoryUsedMb = 3163,
            GpuMemoryTotalMb = 8192,
        };

        using var watching = _remote.State.Subscribe(_phone);

        var section = Section;
        Assert.Equal("AMD ADL", section.GetProperty("gpuSource").GetString());
        Assert.Equal("Radeon RX 580 Series", section.GetProperty("gpuName").GetString());
        Assert.Equal(3163, section.GetProperty("gpuMemoryUsedMb").GetInt64());
        Assert.Equal(8192, section.GetProperty("gpuMemoryTotalMb").GetInt64());
    }

    [Theory]
    [InlineData("45.0 °C", 45.0)]
    [InlineData("45,5 °C", 45.5)] // languages with a decimal comma (e.g. Italian Windows)
    [InlineData(" 61 °C", 61.0)]
    [InlineData("0.0 °C", null)] // a sensor that reads nothing
    [InlineData("255.0 °C", null)] // not a plausible CPU temperature
    [InlineData("", null)]
    [InlineData(null, null)]
    public void LibreHardwareMonitor_values_are_read_in_any_language(string? text, double? celsius) =>
        Assert.Equal(celsius, LhmData.Celsius(text));

    [Fact]
    public void LibreHardwareMonitor_CPU_temperature_is_found_and_the_GPU_and_disks_are_ignored()
    {
        const string tree = """
            {"Text":"Sensor","Children":[{"Text":"DESKTOP","Children":[
              {"Text":"Intel Core i7-9700K","ImageURL":"images_icon/cpu.png","Children":[
                {"Text":"Temperatures","ImageURL":"images_icon/temperature.png","Children":[
                  {"Text":"CPU Core #1","Value":"48,0 °C","Type":"Temperature","SensorId":"/intelcpu/0/temperature/0"},
                  {"Text":"CPU Package","Value":"52,0 °C","Type":"Temperature","SensorId":"/intelcpu/0/temperature/8"}]}]},
              {"Text":"Radeon RX 580 Series","ImageURL":"images_icon/ati.png","Children":[
                {"Text":"Temperatures","Children":[
                  {"Text":"GPU Core","Value":"70,0 °C","Type":"Temperature","SensorId":"/gpu-amd/0/temperature/0"}]}]},
              {"Text":"Samsung SSD","ImageURL":"images_icon/hdd.png","Children":[
                {"Text":"Temperature","Value":"39,0 °C","Type":"Temperature","SensorId":"/nvme/0/temperature/0"}]}]}]}
            """;
        using var json = JsonDocument.Parse(tree);

        var reading = LhmData.CpuTemperature(json.RootElement);

        Assert.True(reading.CpuFound);
        Assert.Equal("CPU Package", reading.Sensor); // the package, not the hottest core or the GPU
        Assert.Equal(52.0, reading.Celsius);
        Assert.Equal(2, reading.TemperatureSensors);
    }

    [Fact]
    public void LibreHardwareMonitor_without_admin_shows_the_CPU_but_no_temperatures()
    {
        const string tree = """
            {"Text":"Sensor","Children":[{"Text":"DESKTOP","Children":[
              {"Text":"Intel Core i7-9700K","ImageURL":"images_icon/cpu.png","Children":[
                {"Text":"Load","Children":[{"Text":"CPU Total","Value":"12,0 %","Type":"Load","SensorId":"/intelcpu/0/load/0"}]}]}]}]}
            """;
        using var json = JsonDocument.Parse(tree);

        var reading = LhmData.CpuTemperature(json.RootElement);

        Assert.True(reading.CpuFound);
        Assert.Null(reading.Celsius);
        Assert.Equal(0, reading.TemperatureSensors);
    }

    [Fact]
    public void A_broken_settings_file_means_Peek_off()
    {
        File.WriteAllText(_dir.Paths.Status, "{ not json");
        Restart(_obs, _peek);

        Assert.False(_status.PeekAllowed);
        _status.SetPeekAllowed(true, "window");
        Assert.Contains("\"peekAllowed\": true", File.ReadAllText(_dir.Paths.Status));
    }

    private sealed class FakeSampler : IStatusSampler
    {
        public int Starts;
        public int Stops;
        public int Samples;
        public bool Throw;

        public StatusSample Next { get; set; } = new()
        {
            Cpu = 12.34,
            RamUsedMb = 8192,
            RamTotalMb = 32768,
            Gpu = 45.66,
            GpuMemoryUsedMb = 2048,
            GpuTemp = 61,
            CpuTemp = 55.5,
            CpuTempSource = "LibreHardwareMonitor",
            StreamPilot = true,
        };

        public void Start() => Starts++;

        public StatusSample Sample()
        {
            Samples++;
            return Throw ? throw new InvalidOperationException("counter gone") : Next;
        }

        public void Stop() => Stops++;
    }

    private sealed class FakeObs : IObs
    {
        public int Starts;
        public int Stops;
        public bool Running;

        public event EventHandler? Changed;

        public ObsState Current { get; private set; } = ObsState.Stopped;

        public void Set(ObsState state)
        {
            Current = state;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Start()
        {
            if (!Running)
            {
                Running = true;
                Starts++;
                Set(new ObsState("connecting", false, false));
            }
        }

        public void Stop()
        {
            if (Running)
            {
                Running = false;
                Stops++;
                Set(ObsState.Stopped);
            }
        }

        public void Dispose() => Stop();
    }

    private sealed class FakePeek : IPeekSource
    {
        public readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9];
        public int Captures;
        public int LastMaxWidth;
        public bool Fail;

        public PeekImage? Capture(int maxWidth)
        {
            Captures++;
            LastMaxWidth = maxWidth;
            return Fail ? null : new PeekImage(Jpeg, maxWidth, maxWidth * 9 / 16);
        }
    }
}
