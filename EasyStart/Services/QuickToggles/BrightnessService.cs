namespace EasyStart.Services.QuickToggles;

/// <summary>
/// Brightness of a built-in display through WMI (root\wmi: WmiMonitorBrightness and
/// WmiMonitorBrightnessMethods), the documented interface laptop panels expose. Desktop monitors
/// don't provide it, so the slider stays hidden there. WMI is called late-bound through
/// WbemScripting (part of Windows), so no package is needed. Calls take tens of milliseconds: never
/// call these on the UI thread.
/// </summary>
public static class BrightnessService
{
    /// <summary>0..100, or null when no display supports it.</summary>
    public static int? Read()
    {
        try
        {
            dynamic items = Query("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE");
            if ((int)items.Count == 0) return null;
            return (int)(byte)items.ItemIndex(0).CurrentBrightness;
        }
        catch (Exception ex)
        {
            // No WMI class on this hardware means "not supported"; logged once in case it is something else.
            if (!_loggedReadFailure) { _loggedReadFailure = true; Log.Info($"Brightness not available: {ex.Message}"); }
            return null;
        }
    }

    private static bool _loggedReadFailure;

    public static void Set(int percent)
    {
        try
        {
            dynamic items = Query("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
            if ((int)items.Count == 0) return;
            items.ItemIndex(0).WmiSetBrightness(1, (byte)Math.Clamp(percent, 0, 100));
        }
        catch (Exception ex) { Log.Warn($"Setting brightness failed: {ex.Message}"); }
    }

    private static dynamic Query(string wql)
    {
        var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator") ?? throw new PlatformNotSupportedException("WMI scripting is missing");
        dynamic locator = Activator.CreateInstance(type)!;
        dynamic services = locator.ConnectServer(".", @"root\wmi");
        return services.ExecQuery(wql);
    }
}
