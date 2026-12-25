using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Input;

namespace PocketPC.Companion;

/// <summary>
/// "PocketPC.exe --test-touchpad [file]": the touchpad's mouse and keyboard on this Windows, end to end from the
/// phone's messages: a test window is moved to, clicked (left, right, middle, double), dragged, scrolled and typed into,
/// and the report says what the window received. A drag is cut off like a dropped connection and the left button must
/// read as let go. When this runs as administrator (CI does), a second copy started as a normal user checks that the
/// window reads as an administrator window and that Windows really drops its click.
/// </summary>
internal static class TouchpadDiagnostics
{
    private const int VkLButton = 0x01;

    public static void Run(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-touchpad.json");
        object report;
        try
        {
            ApplicationConfiguration.Initialize();
            report = Test();
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        File.WriteAllText(file, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>"--touchpad-probe file": the normal-user copy. What would happen to the touchpad's input now?</summary>
    public static void Probe(string file)
    {
        object report;
        try
        {
            var injector = new WindowsInputInjector(NullLogger.Instance);
            var log = new List<string>();
            var session = new TouchpadSession(injector, () => null, (what, result) => log.Add(what + " | " + result));
            var start = session.Start();
            var probe = injector.Probe();

            // What the phone would get: the click refused with a reason.
            session.Handle("{\"t\":\"click\",\"b\":\"left\"}");

            // And what Windows does with input sent anyway: dropped (the parent counts what its window received).
            var sent = injector.Button(PointerButton.Left, true) & injector.Button(PointerButton.Left, false);
            report = new
            {
                elevated = injector.Elevated,
                reason = probe.BlockedReason,
                window = probe.Window,
                status = JsonSerializer.SerializeToElement(start[1]),
                log,
                sendInputAccepted = sent,
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        File.WriteAllText(file, JsonSerializer.Serialize(report));
    }

    private static object Test()
    {
        var injector = new WindowsInputInjector(NullLogger.Instance);
        var log = new List<string>();
        var session = new TouchpadSession(injector, () => null, (what, result) => log.Add(what + " | " + result));
        using var form = new TestForm();
        form.Show();
        form.Activate();
        Pump(700);

        void Send(object message)
        {
            session.Handle(JsonSerializer.Serialize(message));
            Pump(250);
        }

        var screen = injector.Screen;
        var target = form.TargetCenter;
        session.Start();

        // Absolute mode: the phone's screen maps to the PC's.
        Send(new { t = "abs", x = target.X / (double)(screen.Width - 1), y = target.Y / (double)(screen.Height - 1) });
        var afterAbs = Cursor.Position;
        Send(new { t = "move", dx = 20, dy = 10 });
        var afterMove = Cursor.Position;

        Send(new { t = "click", b = "left" });
        Send(new { t = "click", b = "right" });
        Send(new { t = "click", b = "middle" });
        Pump(600); // outside the double-click time of the earlier left click
        Send(new { t = "click", b = "left", n = 2 });
        var clicks = form.Counts();

        // Exactly three pixels, whatever Windows' mouse speed is.
        var beforeNudge = Cursor.Position;
        for (var i = 0; i < 3; i++)
        {
            Send(new { t = "nudge", dx = 1, dy = 0 });
        }

        var nudged = Cursor.Position.X - beforeNudge.X;

        // Sticky modifiers: Ctrl and Shift with a click reach the window, and are up again right after it.
        Pump(600);
        Send(new { t = "click", b = "left", m = new[] { "ctrl", "shift" } });
        var clickedWith = form.LastClickModifiers.ToString();
        var heldAfterClick = DesktopDiagnostics.HeldModifiers();

        // Locked (keep): held for a moment, then let go of without another message.
        Send(new { t = "click", b = "left", m = new[] { "ctrl" }, keep = true });
        var heldWhileLocked = DesktopDiagnostics.HeldModifiers();
        var lingerUntil = Stopwatch.GetTimestamp() + (2 * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < lingerUntil)
        {
            Pump(100);
            session.Poll();
        }

        var heldAfterLinger = DesktopDiagnostics.HeldModifiers();

        // A drag with Ctrl, then the connection drops: neither the button nor Ctrl stays down.
        Send(new { t = "button", b = "left", down = true, m = new[] { "ctrl" } });
        var heldInModifierDrag = DesktopDiagnostics.HeldModifiers();
        session.ReleaseAll("touchpad closed (connection lost)");
        Pump(250);
        var heldAfterModifierDrop = DesktopDiagnostics.HeldModifiers();

        // Drag, then the connection drops: the touchpad lets go.
        Send(new { t = "button", b = "left", down = true });
        Send(new { t = "move", dx = 30, dy = 0 });
        var heldDuringDrag = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;
        var released = session.ReleaseAll("touchpad closed (connection lost)");
        Pump(250);
        var heldAfterDrop = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;

        form.FocusTarget();
        Pump(200);
        var textFocusOnTarget = AskTextFocus();
        Send(new { t = "scroll", v = -240, h = 120 });
        var wheel = form.Counts();

        form.FocusText();
        Pump(200);
        var textFocusOnTextBox = AskTextFocus();
        Send(new { t = "text", s = "hi!" });
        Send(new { t = "key", k = "backspace" });
        var typed = form.TypedText;

        var probe = injector.Probe();
        var admin = injector.Elevated ? AdminWindowCheck(form) : new { ran = false, note = "not running as administrator: no administrator window to test against" } as object;
        return new
        {
            windowsVersion = Environment.OSVersion.Version.ToString(),
            elevated = injector.Elevated,
            screen = new { w = screen.Width, h = screen.Height },
            target = new { target.X, target.Y },
            afterAbs = new { afterAbs.X, afterAbs.Y },
            afterMove = new { afterMove.X, afterMove.Y },
            clicks,
            nudged,
            modifiers = new { clickedWith, heldAfterClick, heldWhileLocked, heldAfterLinger, heldInModifierDrag, heldAfterModifierDrop },
            heldDuringDrag,
            released,
            heldAfterDrop,
            wheel = new { vertical = wheel.WheelVertical, horizontal = wheel.WheelHorizontal },
            typed,
            textFocus = new
            {
                onTarget = textFocusOnTarget.Editable,
                onTextBox = textFocusOnTextBox.Editable,
                error = textFocusOnTarget.Error ?? textFocusOnTextBox.Error,
            },
            ownWindowProbe = probe.BlockedReason,
            admin,
            log,
        };
    }

    /// <summary>Runs the normal-user copy against this (administrator) window and reads what it found.</summary>
    private static object AdminWindowCheck(TestForm form)
    {
        var resultFile = Path.Combine(Path.GetTempPath(), "pocketpc-touchpad-probe-" + Environment.ProcessId + ".json");
        File.Delete(resultFile);
        form.Activate();
        Cursor.Position = form.TargetCenter;
        Pump(300);
        var before = form.Counts().Left;
        string? error = null;
        try
        {
            using var child = MediumIntegrity.Start(Environment.ProcessPath!, $"--touchpad-probe \"{resultFile}\"");
            var deadline = Stopwatch.GetTimestamp() + (long)(15 * (double)Stopwatch.Frequency);
            while (!child.HasExited && Stopwatch.GetTimestamp() < deadline)
            {
                Pump(50);
            }

            Pump(400);
        }
        catch (Exception e)
        {
            error = e.Message;
        }

        var result = File.Exists(resultFile) ? JsonDocument.Parse(File.ReadAllText(resultFile)).RootElement.Clone() : (JsonElement?)null;
        File.Delete(resultFile);
        return new
        {
            ran = result is not null,
            error,
            child = result,
            clickReachedAdminWindow = form.Counts().Left > before,
        };
    }

    /// <summary>
    /// Whether a text box has the focus, as a streaming phone would be told. Asked from another thread (like the
    /// companion's timer) while this window keeps answering.
    /// </summary>
    private static (bool Editable, string? Error) AskTextFocus()
    {
        var probe = new WindowsTextFocusProbe(NullLogger.Instance);
        var ask = Task.Run(probe.FocusIsEditable);
        var deadline = Stopwatch.GetTimestamp() + (long)(10 * (double)Stopwatch.Frequency);
        while (!ask.IsCompleted && Stopwatch.GetTimestamp() < deadline)
        {
            Pump(20);
        }

        if (!ask.IsCompleted)
        {
            return (false, "no answer within 10 s");
        }

        return ask.IsFaulted ? (false, ask.Exception!.GetBaseException().ToString()) : (ask.Result, null);
    }

    private static void Pump(int milliseconds)
    {
        var until = Stopwatch.GetTimestamp() + (long)(milliseconds / 1000.0 * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < until)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    internal sealed record ClickCounts(int Left, int Right, int Middle, int DoubleClicks, int WheelVertical, int WheelHorizontal);

    /// <summary>A plain window: a target area that counts buttons and wheel turns, and a text box.</summary>
    private sealed class TestForm : Form
    {
        private readonly CountingPanel _target = new() { Dock = DockStyle.Fill, BackColor = Color.LightSteelBlue };
        private readonly TextBox _text = new() { Dock = DockStyle.Top };

        public TestForm()
        {
            Text = "PocketPC touchpad test";
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(200, 200, 500, 400);
            TopMost = true;
            Controls.Add(_target);
            Controls.Add(_text);
        }

        public Point TargetCenter => _target.PointToScreen(new Point(_target.Width / 2, _target.Height / 2));

        public string TypedText => _text.Text;

        /// <summary>Ctrl, Shift and Alt as the window saw them at the last left click.</summary>
        public Keys LastClickModifiers => _target.LastModifiers;

        public ClickCounts Counts() => new(_target.Left, _target.Right, _target.Middle, _target.DoubleClicks, _target.WheelVertical, _target.WheelHorizontal);

        public void FocusTarget() => _target.Focus();

        public void FocusText() => _text.Focus();
    }

    private sealed class CountingPanel : Panel
    {
        public CountingPanel()
        {
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            TabStop = true;
        }

        public new int Left { get; private set; }

        public new int Right { get; private set; }

        public int Middle { get; private set; }

        public int DoubleClicks { get; private set; }

        public Keys LastModifiers { get; private set; }

        public int WheelVertical { get; private set; }

        public int WheelHorizontal { get; private set; }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x0201: // WM_LBUTTONDOWN
                case 0x0203: // WM_LBUTTONDBLCLK (the second press of a double click)
                    Left++;
                    LastModifiers = ModifierKeys;
                    if (m.Msg == 0x0203)
                    {
                        DoubleClicks++;
                    }

                    Focus();
                    break;
                case 0x0204:
                case 0x0206:
                    Right++;
                    break;
                case 0x0207:
                case 0x0209:
                    Middle++;
                    break;
                case 0x020A: // WM_MOUSEWHEEL
                    WheelVertical += (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                    break;
                case 0x020E: // WM_MOUSEHWHEEL
                    WheelHorizontal += (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                    break;
            }

            base.WndProc(ref m);
        }
    }

    /// <summary>Starts a program as a normal user (medium integrity) from an administrator process, as Windows' own docs describe.</summary>
    private static class MediumIntegrity
    {
        private const uint TokenDuplicate = 0x0002;
        private const uint TokenQuery = 0x0008;
        private const uint TokenAdjustDefault = 0x0080;
        private const uint TokenAssignPrimary = 0x0001;
        private const uint MaximumAllowed = 0x02000000;
        private const int TokenIntegrityLevel = 25;
        private const uint SeGroupIntegrity = 0x20;

        public static Process Start(string exe, string arguments)
        {
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TokenDuplicate | TokenQuery | TokenAdjustDefault | TokenAssignPrimary, out var token))
            {
                throw new System.ComponentModel.Win32Exception();
            }

            IntPtr medium = IntPtr.Zero, sid = IntPtr.Zero, label = IntPtr.Zero;
            try
            {
                if (!DuplicateTokenEx(token, MaximumAllowed, IntPtr.Zero, 2, 1, out medium)
                    || !ConvertStringSidToSid("S-1-16-8192", out sid))
                {
                    throw new System.ComponentModel.Win32Exception();
                }

                var size = Marshal.SizeOf<TokenMandatoryLabel>() + GetLengthSid(sid);
                label = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(new TokenMandatoryLabel { Sid = sid, Attributes = SeGroupIntegrity }, label, false);
                if (!SetTokenInformation(medium, TokenIntegrityLevel, label, size))
                {
                    throw new System.ComponentModel.Win32Exception();
                }

                var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
                if (!CreateProcessAsUser(medium, null, $"\"{exe}\" {arguments}", IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref startup, out var info))
                {
                    throw new System.ComponentModel.Win32Exception();
                }

                CloseHandle(info.Thread);
                var process = Process.GetProcessById(info.ProcessId);
                CloseHandle(info.Process);
                return process;
            }
            finally
            {
                if (label != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(label);
                }

                if (sid != IntPtr.Zero)
                {
                    LocalFree(sid);
                }

                if (medium != IntPtr.Zero)
                {
                    CloseHandle(medium);
                }

                CloseHandle(token);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenMandatoryLabel
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public string? Reserved;
            public string? Desktop;
            public string? Title;
            public int X;
            public int Y;
            public int XSize;
            public int YSize;
            public int XCountChars;
            public int YCountChars;
            public int FillAttribute;
            public int Flags;
            public short ShowWindow;
            public short Reserved2Size;
            public IntPtr Reserved2;
            public IntPtr StdInput;
            public IntPtr StdOutput;
            public IntPtr StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr Process;
            public IntPtr Thread;
            public int ProcessId;
            public int ThreadId;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int impersonation, int type, out IntPtr newToken);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ConvertStringSidToSid(string sid, out IntPtr result);

        [DllImport("advapi32.dll")]
        private static extern int GetLengthSid(IntPtr sid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessAsUser(
            IntPtr token, string? application, string commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inherit,
            uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation info);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
