using System.Text.RegularExpressions;

namespace PocketPC.Core.Remote.Display;

/// <summary>
/// The VCP codes a monitor says it supports, parsed from its DDC/CI capabilities string (VESA MCCS), e.g.
/// <c>(prot(monitor)type(lcd)model(X)vcp(10 12 D6(01 04 05) 60(0F 11))mccs_ver(2.2))</c>.
/// Some monitors leave out the spaces (<c>vcp(1012D6(0105))</c>); both forms work.
/// </summary>
public sealed partial class MccsCapabilities
{
    public const byte Brightness = 0x10;
    public const byte Contrast = 0x12;
    public const byte PowerMode = 0xD6;

    /// <summary>D6 values: 01 on, 04 off (DPM, wakes with the PC's signal), 05 off (power button).</summary>
    public const uint PowerOn = 0x01;
    public const uint PowerStandby = 0x04;
    public const uint PowerOff = 0x05;

    private readonly Dictionary<byte, List<uint>> _codes;

    private MccsCapabilities(Dictionary<byte, List<uint>> codes, string? model)
    {
        _codes = codes;
        Model = model;
    }

    /// <summary>The <c>model(...)</c> field, when the monitor sends one.</summary>
    public string? Model { get; }

    /// <summary>True when the string had a vcp(...) list at all.</summary>
    public bool HasVcpList => _codes.Count > 0;

    public static MccsCapabilities Parse(string? capabilities)
    {
        var codes = new Dictionary<byte, List<uint>>();
        if (string.IsNullOrEmpty(capabilities))
        {
            return new MccsCapabilities(codes, null);
        }

        var model = ModelField().Match(capabilities) is { Success: true } m ? m.Groups[1].Value.Trim() : null;
        var vcp = VcpStart().Match(capabilities);
        if (!vcp.Success)
        {
            return new MccsCapabilities(codes, model);
        }

        var depth = 1;
        var digits = new System.Text.StringBuilder(2);
        int lastCode = -1;
        for (var i = vcp.Index + vcp.Length; i < capabilities.Length && depth > 0; i++)
        {
            var c = capabilities[i];
            if (Uri.IsHexDigit(c))
            {
                digits.Append(c);
                if (digits.Length == 2)
                {
                    var value = Convert.ToUInt32(digits.ToString(), 16);
                    if (depth == 1)
                    {
                        lastCode = (int)value;
                        codes[(byte)value] = [];
                    }
                    else if (depth == 2 && lastCode >= 0)
                    {
                        codes[(byte)lastCode].Add(value);
                    }

                    digits.Clear();
                }

                continue;
            }

            if (digits.Length == 1 && depth == 2 && lastCode >= 0)
            {
                codes[(byte)lastCode].Add(Convert.ToUInt32(digits.ToString(), 16));
            }

            digits.Clear();
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
        }

        return new MccsCapabilities(codes, model);
    }

    public bool Supports(byte code) => _codes.ContainsKey(code);

    /// <summary>The values listed for a code (empty when the monitor lists none, which means "any").</summary>
    public IReadOnlyList<uint> ValuesOf(byte code) => _codes.TryGetValue(code, out var values) ? values : [];

    /// <summary>
    /// The D6 value to turn the screen off with, or null if the monitor can't be turned off over DDC/CI.
    /// Standby (04) is preferred: the monitor wakes again with the PC's signal and keeps listening to DDC/CI.
    /// </summary>
    public uint? PowerOffValue()
    {
        if (!Supports(PowerMode))
        {
            return null;
        }

        var values = ValuesOf(PowerMode);
        if (values.Count == 0 || values.Contains(PowerStandby))
        {
            return PowerStandby;
        }

        return values.Contains(PowerOff) ? PowerOff : null;
    }

    [GeneratedRegex("(?i)(?<![a-z_])vcp\\(")]
    private static partial Regex VcpStart();

    [GeneratedRegex("(?i)(?<![a-z_])model\\(([^()]*)\\)")]
    private static partial Regex ModelField();
}
