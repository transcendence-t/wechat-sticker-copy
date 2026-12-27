using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace StickerSearch;

// 入口限定为已由 UIA 确认的 SearchEmotion 页面。普通权限，只读一个微信网页渲染子进程。
internal sealed class PreviewMemory : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Region
    {
        public nint Base, Allocation;
        public uint Initial;
        public ushort Partition;
        public nint Size;
        public uint State, Access, Type;
    }
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern nuint VirtualQueryEx(SafeProcessHandle h, nint address, out Region region, nuint size);
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(SafeProcessHandle h, nint address, byte[] block, nuint length, out nuint got);
    private readonly SafeProcessHandle handle;
    internal DateTime Started { get; }
    private readonly byte[] block = new byte[1024 * 1024];

    internal PreviewMemory(int browserId)
    {
        using var browser = Process.GetProcessById(browserId);
        if (browser.ProcessName != "WeChatAppEx") throw new InvalidOperationException("搜索窗口不属于微信网页进程");
        var runtime = browser.MainModule!.FileName;
        if (!runtime.Contains(@"\xwechat\xplugin\plugins\RadiumWMPF\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("未识别微信网页运行时");
        // 本机版本使用预热渲染器。排除还未承载页面的空闲进程，选最近启用的多标签页渲染器。
        using var query = new ManagementObjectSearcher(
            $"SELECT ProcessId, CreationDate FROM Win32_Process WHERE ParentProcessId={browserId} AND Name='WeChatAppEx.exe' " +
            "AND ThreadCount>=18 AND CommandLine LIKE '%--type=renderer %' AND CommandLine LIKE '%--wmpf-render-type=7 %'");
        using var matches = query.Get();
        var newest = matches.Cast<ManagementObject>().MaxBy(m => (string)m["CreationDate"], StringComparer.Ordinal)
            ?? throw new InvalidOperationException("未定位到搜索页渲染器");
        using var renderer = Process.GetProcessById((int)(uint)newest["ProcessId"]);
        Started = renderer.StartTime;
        if (!string.Equals(renderer.MainModule?.FileName, runtime, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("渲染器已变化");
        handle = OpenProcess(0x410, false, renderer.Id);
        if (handle.IsInvalid) throw new InvalidOperationException("当前权限无法读取表情页");
    }

    internal Dictionary<PreviewRecord, int> Read(StickerList? list = null)
    {
        var rows = new Dictionary<PreviewRecord, int>();
        bool page = false, grid = false;
        nint next = 0;
        try
        {
            while (VirtualQueryEx(handle, next, out var region, (nuint)Marshal.SizeOf<Region>()) != 0)
            {
                next = region.Base + region.Size;
                if (region.State != 0x1000 || region.Type != 0x20000 || region.Access != 4) continue;
                for (nint pos = region.Base; pos < next; )
                {
                    int size = (int)Math.Min(block.Length, (long)(next - pos));
                    if (ReadProcessMemory(handle, pos, block, (nuint)size, out var got) && got == (nuint)size)
                    {
                        var bytes = block.AsSpan(0, size);
                        page |= bytes.IndexOf("SearchEmotion/app.html"u8) >= 0;
                        grid |= bytes.IndexOf("sticker-item"u8) >= 0;
                        list?.Read(bytes);
                        PreviewRecord.Count(bytes, rows, pos == region.Base ? 0 : 4096,
                            pos + size == next ? size : size - 128, list?.Originals);
                    }
                    if (pos + size == next) break;
                    pos += size - 4224;
                }
            }
        }
        finally { Array.Clear(block); }
        // 首次预览前还可能没有序列化的 previewEmoticon，空快照也要保留作对照。
        if (!page || !grid) throw new InvalidOperationException("未确认表情页渲染器，请重新打开表情搜索");
        return rows;
    }
    public void Dispose() => handle.Dispose();
}
