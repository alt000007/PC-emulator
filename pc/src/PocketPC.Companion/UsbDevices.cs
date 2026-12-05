using System.Globalization;
using System.Runtime.InteropServices;

namespace PocketPC.Companion;

/// <summary>
/// Which USB devices are plugged in right now (vendor and product IDs), from Windows' device list (SetupAPI). No
/// administrator rights and no driver access: it only reads the IDs Windows already shows in Device Manager.
/// </summary>
internal static class UsbDevices
{
    /// <summary>SteelSeries' USB vendor ID.</summary>
    public const ushort SteelSeries = 0x1038;

    /// <summary>Logitech's USB vendor ID.</summary>
    public const ushort Logitech = 0x046D;

    private const uint DigcfPresent = 0x2;
    private const uint DigcfAllClasses = 0x4;
    private static readonly IntPtr InvalidHandle = new(-1);

    /// <summary>Every present USB device (and interface) as (vendor, product), without repeats.</summary>
    public static IReadOnlyList<(ushort Vendor, ushort Product)> Present() =>
        InstanceIds().Select(Parse).OfType<(ushort, ushort)>().Distinct().ToList();

    /// <summary>
    /// Instance IDs of every present device Windows lists under USB, e.g. <c>USB\VID_046D&amp;PID_C08B&amp;LAMPARRAY\…</c>
    /// for a mouse Windows Dynamic Lighting can drive.
    /// </summary>
    public static IReadOnlyList<string> InstanceIds()
    {
        var found = new List<string>();
        var set = SetupDiGetClassDevsW(IntPtr.Zero, "USB", IntPtr.Zero, DigcfPresent | DigcfAllClasses);
        if (set == InvalidHandle || set == IntPtr.Zero)
        {
            return found;
        }

        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            var buffer = new char[512];
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                if (SetupDiGetDeviceInstanceIdW(set, ref data, buffer, buffer.Length, out var needed) && needed > 1)
                {
                    found.Add(new string(buffer, 0, needed - 1));
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        return found;
    }

    /// <summary>Whether a device of this vendor is exposed to Windows Dynamic Lighting (a LampArray).</summary>
    public static bool HasLampArray(ushort vendor)
    {
        try
        {
            var vid = "VID_" + vendor.ToString("X4", CultureInfo.InvariantCulture);
            return InstanceIds().Any(id => id.Contains(vid, StringComparison.OrdinalIgnoreCase)
                && id.Contains("LAMPARRAY", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Whether any device from this vendor is plugged in; null when Windows' device list couldn't be read.</summary>
    public static bool? AnyFrom(ushort vendor)
    {
        try
        {
            return Present().Any(d => d.Vendor == vendor);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Whether this exact device is plugged in.</summary>
    public static bool IsPresent(ushort vendor, ushort product)
    {
        try
        {
            return Present().Contains((vendor, product));
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>(vendor, product) from an instance ID like <c>USB\VID_046D&amp;PID_C34A&amp;MI_00\7&amp;…</c>.</summary>
    internal static (ushort Vendor, ushort Product)? Parse(string instanceId)
    {
        var vid = instanceId.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        var pid = instanceId.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
        if (vid < 0 || pid < 0 || vid + 8 > instanceId.Length || pid + 8 > instanceId.Length)
        {
            return null;
        }

        return ushort.TryParse(instanceId.AsSpan(vid + 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            && ushort.TryParse(instanceId.AsSpan(pid + 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var p)
            ? (v, p)
            : null;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, [Out] char[] id, int size, out int needed);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }
}
