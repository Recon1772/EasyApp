using System.Reflection;
using System.Runtime.CompilerServices;
using EasyStart.Services;
using Windows.Media.Control;

namespace EasyApp.Tests;

public class MediaServiceTests
{
    private static FieldInfo Field(string name) => typeof(MediaService).GetField(name, BindingFlags.Static | BindingFlags.NonPublic)!;

    /// <summary>After sleep, unsubscribing from a dead media session threw, and the widget stayed hidden until a restart.</summary>
    [Fact]
    public void Stop_WithADeadSession_LetsGoOfItInsteadOfThrowing()
    {
        // A session object without the Windows object behind it fails like a dead one.
        Field("_session").SetValue(null, RuntimeHelpers.GetUninitializedObject(typeof(GlobalSystemMediaTransportControlsSession)));
        try
        {
            MediaService.Stop();
            Assert.Null(Field("_session").GetValue(null));
            Assert.Null(Field("_manager").GetValue(null)); // so the next Start asks Windows for a new one
        }
        finally { Field("_session").SetValue(null, null); }
    }
}
