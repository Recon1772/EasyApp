using System.Runtime.InteropServices;
using System.Text;
using EasyStart.Interop;

namespace EasyStart.Services;

/// <summary>Battery, RAM and the user's display name. Everything local, no network.</summary>
public static class SystemInfoService
{
    /// <summary>Battery percent, or null when the device has no battery.</summary>
    public static (int? Percent, bool Charging) Battery()
    {
        try
        {
            // BatteryFlag 128 = no system battery, 255 = unknown; percent 255 = unknown.
            if (!NativeMethods.GetSystemPowerStatus(out var ps) ||
                (ps.BatteryFlag & 128) != 0 || ps.BatteryFlag == 255 || ps.BatteryLifePercent > 100)
                return (null, false);
            return (ps.BatteryLifePercent, ps.ACLineStatus == 1);
        }
        catch { return (null, false); }
    }

    public static int RamPercent()
    {
        var m = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        return NativeMethods.GlobalMemoryStatusEx(ref m) ? (int)m.dwMemoryLoad : 0;
    }

    /// <summary>First name for the greeting: display name, else local account full name, else login name.</summary>
    public static string FirstName()
    {
        string? full = null;
        try
        {
            uint size = 256;
            var sb = new StringBuilder((int)size);
            if (NativeMethods.GetUserNameEx(3 /* NameDisplay */, sb, ref size)) full = sb.ToString();
        }
        catch { }

        if (string.IsNullOrWhiteSpace(full))
        {
            try
            {
                if (NativeMethods.NetUserGetInfo(null, Environment.UserName, 10, out IntPtr buf) == 0 && buf != IntPtr.Zero)
                {
                    full = Marshal.PtrToStructure<NativeMethods.USER_INFO_10>(buf).usri10_full_name;
                    NativeMethods.NetApiBufferFree(buf);
                }
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(full)) full = Environment.UserName;
        string first = full.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? Environment.UserName;
        return first.Length > 0 ? char.ToUpper(first[0]) + first[1..] : first;
    }
}
