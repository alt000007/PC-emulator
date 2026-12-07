using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using PocketPC.Core.Remote.Input;

namespace PocketPC.Companion;

/// <summary>
/// Whether a text box has the keyboard focus on this PC, through UI Automation (Windows' accessibility interface, the
/// one screen readers and the touch keyboard use): the focused element is an edit field, or an editable document, that
/// isn't read-only. Games draw their own text boxes inside one window, so they read as "no text box". If UI Automation
/// can't be used, a blinking text cursor (the classic caret) in the foreground window counts instead.
/// Only reads; nothing is changed, and only the yes/no is used.
/// </summary>
internal sealed class WindowsTextFocusProbe : ITextFocusProbe
{
    private const int UiaControlTypePropertyId = 30003;
    private const int UiaIsEnabledPropertyId = 30010;
    private const int UiaIsValuePatternAvailablePropertyId = 30043;
    private const int UiaValueIsReadOnlyPropertyId = 30046;
    private const int UiaIsTextPatternAvailablePropertyId = 30040;
    private const int UiaEditControlTypeId = 50004;
    private const int UiaDocumentControlTypeId = 50030;
    private const uint GuiCaretBlinking = 0x00000001;

    private readonly ILogger _logger;
    private readonly object _lock = new();
    private IUIAutomation? _automation;
    private bool _automationFailed;

    public WindowsTextFocusProbe(ILogger logger)
    {
        _logger = logger;
    }

    public bool FocusIsEditable()
    {
        var automation = Automation();
        if (automation is null)
        {
            return CaretBlinking();
        }

        IUIAutomationElement? element = null;
        try
        {
            if (automation.GetFocusedElement(out element) < 0 || element is null)
            {
                return false;
            }

            if (Property(element, UiaIsEnabledPropertyId) is false)
            {
                return false;
            }

            var controlType = Property(element, UiaControlTypePropertyId) is int type ? type : 0;
            var hasValue = Property(element, UiaIsValuePatternAvailablePropertyId) is true;
            var readOnly = Property(element, UiaValueIsReadOnlyPropertyId) is true;
            switch (controlType)
            {
                case UiaEditControlTypeId:
                    // A text field. Without a Value pattern it can't say it's read-only: count it.
                    return !(hasValue && readOnly);
                case UiaDocumentControlTypeId:
                    // A document is only a text box when it says it can be written (a web page reads as read-only).
                    return hasValue ? !readOnly : Property(element, UiaIsTextPatternAvailablePropertyId) is true && CaretBlinking();
                default:
                    return false;
            }
        }
        finally
        {
            if (element is not null)
            {
                Marshal.ReleaseComObject(element);
            }
        }
    }

    private IUIAutomation? Automation()
    {
        lock (_lock)
        {
            if (_automation is not null || _automationFailed)
            {
                return _automation;
            }

            try
            {
                _automation = (IUIAutomation)new CUIAutomation();
            }
            catch (Exception e) when (e is COMException or InvalidCastException)
            {
                _automationFailed = true;
                _logger.LogInformation("UI Automation isn't available ({Error}); text boxes are recognised by their cursor only", e.Message);
            }

            return _automation;
        }
    }

    private static object? Property(IUIAutomationElement element, int propertyId) =>
        element.GetCurrentPropertyValue(propertyId, out var value) < 0 ? null : value;

    /// <summary>The foreground window's thread shows a blinking text cursor (classic Windows text fields).</summary>
    private static bool CaretBlinking()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero)
        {
            return false;
        }

        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        var thread = GetWindowThreadProcessId(window, out _);
        return GetGUIThreadInfo(thread, ref info) && (info.Flags & GuiCaretBlinking) != 0 && info.Caret != IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public Rect CaretRect;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // UI Automation's COM interfaces, only as far as used. The unused methods before them keep the slots in order and
    // are never called.
    [ComImport]
    [Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    private class CUIAutomation
    {
    }

    [ComImport]
    [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements();

        void CompareRuntimeIds();

        void GetRootElement();

        void ElementFromHandle();

        void ElementFromPoint();

        [PreserveSig]
        int GetFocusedElement(out IUIAutomationElement? element);
    }

    [ComImport]
    [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus();

        void GetRuntimeId();

        void FindFirst();

        void FindAll();

        void FindFirstBuildCache();

        void FindAllBuildCache();

        void BuildUpdatedCache();

        [PreserveSig]
        int GetCurrentPropertyValue(int propertyId, out object? value);
    }
}
