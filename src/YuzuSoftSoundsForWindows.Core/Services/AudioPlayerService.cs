using System.Runtime.InteropServices;

namespace YuzuSoftSoundsForWindows.Core.Services;

/// <summary>主程序试听播放：异步 PlaySound + 冷却，避免叠音。</summary>
public interface IAudioPlayerService
{
    bool Play(string wavPath);
    void Stop();
}

public sealed class AudioPlayerService : IAudioPlayerService
{
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern bool PlaySound(string? sound, IntPtr hmod, uint flags);

    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_FILENAME = 0x00020000;
    private const uint SND_PURGE = 0x0040;

    public bool Play(string wavPath)
    {
        if (!File.Exists(wavPath)) return false;
        try
        {
            return PlaySound(wavPath, IntPtr.Zero, SND_FILENAME | SND_ASYNC | SND_NODEFAULT);
        }
        catch
        {
            return false;
        }
    }

    public void Stop()
    {
        try { PlaySound(null, IntPtr.Zero, SND_PURGE); } catch { }
    }
}
