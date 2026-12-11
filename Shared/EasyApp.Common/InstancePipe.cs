using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace EasyApp.Common;

/// <summary>
/// A named pipe that only the same Windows user can open: a second copy of an app hands its command line to the
/// running one and quits. One message per connection, UTF-8, at most 64 KB.
/// </summary>
public static class InstancePipe
{
    private const int MaxBytes = 64 * 1024;

    public static string NameFor(string app) => app + "." + (WindowsIdentity.GetCurrent().User?.Value ?? "user");

    /// <summary>Returns false when no copy is listening (or it didn't answer in time).</summary>
    public static bool Send(string name, string message, int timeoutMs = 3000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes, 0, Math.Min(bytes.Length, MaxBytes));
            return true;
        }
        catch { return false; }
    }

    /// <summary>Listens on a worker until cancelled; <paramref name="received"/> is called on that worker.</summary>
    public static void Listen(string name, Action<string> received, Action<string> warn, CancellationToken ct)
    {
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct);
                    using var ms = new MemoryStream();
                    var buf = new byte[4096];
                    int n;
                    while ((n = await server.ReadAsync(buf, ct)) > 0 && ms.Length < MaxBytes) ms.Write(buf, 0, n);
                    received(Encoding.UTF8.GetString(ms.ToArray()));
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    warn("Instance pipe: " + ex.Message);
                    try { await Task.Delay(500, ct); } catch (OperationCanceledException) { return; }
                }
            }
        }, ct);
    }
}
