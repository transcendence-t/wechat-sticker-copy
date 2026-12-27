using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace StickerSearch;

internal static class WeixinPanel
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { public int Left, Top, Right, Bottom; public int W => Right - Left; public int H => Bottom - Top; }
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] private static extern int GetClassName(nint hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(System.Drawing.Point position);

    private static string ClassOf(nint window)
    {
        var name = new StringBuilder(128);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private delegate bool EnumProc(nint hwnd, nint param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, nint param);

    private static string ProcessOf(nint window)
    {
        GetWindowThreadProcessId(window, out int pid);
        if (pid == 0) return "";
        using var process = Process.GetProcessById(pid);
        return process.ProcessName;
    }

    internal static bool IsSearchPage(string url) =>
        url.Split('?', '#')[0].Equals("weixin://resourceid/SearchEmotion/app.html", StringComparison.OrdinalIgnoreCase);

    private static AutomationElement? SearchDocument(nint web)
    {
        var root = AutomationElement.FromHandle(web);
        var docs = root.FindAll(TreeScope.Subtree,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
        foreach (AutomationElement doc in docs)
            if (doc.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
                IsSearchPage(((ValuePattern)pattern).Current.Value)) return doc;
        return null;
    }

    internal record Hit(AutomationElement Document, AutomationElement Cell, int Index, int Count, int Browser, double Scale, string[] Labels, int[] PageId)
    {
        internal System.Windows.Rect Tile => Cell.Cached.BoundingRectangle;
    }

    internal static Hit? Locate(System.Drawing.Point point, Action<string> status, Action<int, string[], int[]>? outsideGrid = null)
    {
        var hit = WindowFromPoint(point);
        if (ProcessOf(hit) is not ("Weixin" or "WeChatAppEx")) return null;
        status("收到微信右键");
        // 微信的网页、浮层和 Qt 面板可能是不同窗口。按屏幕位置找实际的搜索网页。
        var windows = new List<nint>();
        EnumWindows((w, _) =>
        {
            if (IsWindowVisible(w) && GetWindowRect(w, out var r) &&
                point.X >= r.Left && point.X < r.Right && point.Y >= r.Top && point.Y < r.Bottom &&
                ClassOf(w).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal))
                windows.Add(w);
            return true;
        }, 0);
        foreach (var candidate in windows)
        {
            var owner = GetWindow(candidate, 4);
            if (ProcessOf(owner) != "Weixin") continue;
            status("正在识别微信网页");
            var document = SearchDocument(candidate);
            if (document == null)
            {
                System.Threading.Thread.Sleep(140);
                document = SearchDocument(candidate);
            }
            if (document != null) return Read(candidate, document, point, status, outsideGrid);
        }
        status($"未定位到微信搜索页（候选 {windows.Count}）");
        return null;
    }

    internal static bool IsSticker(string classes) =>
        classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("sticker-item");

    // 仅观察线程使用。输入法获得焦点时，短暂跟踪原来已经确认的表情搜索窗口。
    private static nint waitingWindow;
    private static long waitUntil;

    internal static void PrimeVisible(Action<int, string[], int[]> prime)
    {
        if (waitingWindow != 0 && Environment.TickCount64 < waitUntil && IsWindowVisible(waitingWindow) &&
            ProcessOf(GetWindow(waitingWindow, 4)) == "Weixin" && SearchDocument(waitingWindow) is { } active)
        {
            Read(waitingWindow, active, new(int.MinValue, int.MinValue), _ => {}, prime);
            return;
        }
        if (ProcessOf(GetForegroundWindow()) is not ("Weixin" or "WeChatAppEx")) return;
        var windows = new List<nint>();
        EnumWindows((w, _) =>
        {
            if (IsWindowVisible(w) && ClassOf(w).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal) &&
                ProcessOf(GetWindow(w,4)) == "Weixin") windows.Add(w);
            return true;
        }, 0);
        foreach (var web in windows)
        {
            if (SearchDocument(web) is not { } doc) continue;
            Read(web, doc, new(int.MinValue, int.MinValue), _ => {}, prime);
            return;
        }
    }

    private static Hit? Read(nint web, AutomationElement doc, System.Drawing.Point point, Action<string> status, Action<int, string[], int[]>? outsideGrid)
    {
        if (!GetWindowRect(web, out var bounds)) return null;
        var request = new CacheRequest();
        request.Add(AutomationElement.ClassNameProperty);
        request.Add(AutomationElement.BoundingRectangleProperty);
        request.Add(AutomationElement.NameProperty);
        AutomationElement[] elements;
        using (request.Activate())
            elements = doc.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition).Cast<AutomationElement>().ToArray();
        var cells = elements.Where(c => IsSticker(c.Cached.ClassName)).ToArray();
        var areas = cells.Select(c => c.Cached.BoundingRectangle).ToArray();
        int index = Array.FindIndex(areas, area => area.Contains(point.X, point.Y));
        GetWindowThreadProcessId(web, out int pid);
        var labels = new string[cells.Length];
        int row = -1;
        foreach (var element in elements)
        {
            if (IsSticker(element.Cached.ClassName)) row++;
            if (row >= 0 && element.Cached.Name is string name && name.Contains("表情，"))
                labels[row] = name;
        }
        var pageId = doc.GetRuntimeId();
        if (outsideGrid != null)
        {
            if (cells.Length == 0 && waitingWindow != web)
            {
                waitingWindow = web;
                waitUntil = Environment.TickCount64 + 10000;
            }
            else if (cells.Length > 0) waitingWindow = 0;
        }
        if (index < 0) { outsideGrid?.Invoke(pid, labels, pageId); return null; }
        var cell = cells[index];
        var tile = areas[index];
        status($"已命中第 {index + 1} 张，共 {cells.Length} 张");
        if (tile.Left < bounds.Left || tile.Top < bounds.Top + 30 || tile.Right > bounds.Right ||
            tile.Bottom > bounds.Bottom || tile.Width < 16 || tile.Height < 16)
            throw new InvalidOperationException("请将表情滚动到完整可见后重试");

        return new(doc, cell, index + 1, cells.Length, pid, GetDpiForWindow(web) / 96.0, labels, pageId);
    }
}
