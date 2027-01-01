using System.IO.Pipes;
using System.Text;
using YuzuSoftSoundsForWindows.Core;

namespace YuzuSoftSoundsForWindows.Daemon;

/// <summary>守护进程 IPC：命名管道服务端，接收 STATUS / RELOAD / PING，返回当前运行摘要（JSON 一行）。</summary>
public static class DaemonPipeServer
{
    public const string PipeName = "YuzuSoftSoundsForWindows.Daemon";

    public static void Start(Action<string> log, Func<string> statusProvider, CancellationToken ct)
    {
        var thread = new Thread(() => Loop(log, statusProvider, ct)) { IsBackground = true, Name = "pipe-server" };
        thread.Start();
    }

    private static void Loop(Action<string> log, Func<string> statusProvider, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                using (ct.Register(() => { try { server.Dispose(); } catch { } }))
                {
                    server.WaitForConnection();
                }
                if (ct.IsCancellationRequested) break;

                using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                var cmd = reader.ReadLine() ?? "";
                if (cmd.Trim().Equals("PING", StringComparison.OrdinalIgnoreCase))
                {
                    writer.WriteLine("{\"ok\":true,\"pid\":" + Environment.ProcessId + "}");
                }
                else
                {
                    writer.WriteLine(statusProvider());
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log($"pipe error: {ex.Message}");
                Thread.Sleep(500);
            }
            catch
            {
                break;
            }
        }
    }
}
