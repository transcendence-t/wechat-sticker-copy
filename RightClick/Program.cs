using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

namespace StickerSearch;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        using var instance = new Mutex(true, @"Local\StickerSearch.RightClick", out bool first);
        if (!first)
        {
            MessageBox.Show("请先在系统托盘退出已运行的右键复制工具，再启动此版本。", "微信表情右键复制");
            return;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        using var face = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        var version = typeof(Program).Assembly.GetName().Version!.ToString(2);
        var title = $"微信表情右键复制 v{version}";
        using var menu = new TrayMenu();
        using var icon = new NotifyIcon
        {
            Icon = face, Text = title, Visible = true, ContextMenuStrip = menu
        };
        using var hint = new CopyHint();
        var log = Path.Combine(Path.GetDirectoryName(StickerSource.Cache)!, $"RightClick-v{version}.txt");
        var history = new Queue<string>();
        void Status(string text)
        {
            var tooltip = title + "\n" + text;
            icon.Text = tooltip.Length <= 127 ? tooltip : tooltip[..126] + "…";
            history.Enqueue($"{DateTime.Now:HH:mm:ss} {text}");
            if (history.Count > 120) history.Dequeue();
            try { File.WriteAllLines(log, history); }
            catch (IOException) { /* 文件可能正被查看 */ }
        }
        void Report(Point point, string message)
        {
            Status(message);
            hint.ShowAt(point, message);
        }
        Directory.CreateDirectory(StickerSource.Cache);
        IProgress<string> progress = new Progress<string>(Status);
        using var watch = new PreviewWatch(progress.Report);
        void Notify(string message)
        {
            Status(message);
            icon.ShowBalloonTip(3500, title, message, ToolTipIcon.Info);
        }
        async Task CheckPending(string message, bool tryCdn = false)
        {
            try { Notify(await Task.Run(() => watch.RetryLastFile(tryCdn)) is string result ? message + "。" + result : message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or NotSupportedException)
            { Notify(message + "。上次的原图暂时无法读取"); }
        }
        menu.Library.Click += async (_, _) =>
        {
            using var picker = new FolderBrowserDialog
            {
                Description = "选择已导出的表情目录，按文件内容匹配原图",
                UseDescriptionForTitle = true, ShowNewFolderButton = false,
                InitialDirectory = StickerFiles.ParserFolder(AppContext.BaseDirectory) ?? ""
            };
            if (picker.ShowDialog() != DialogResult.OK) return;
            var folder = picker.SelectedPath;
            menu.Library.Enabled = false;
            try
            {
                int count = await Task.Run(() => StickerFiles.IndexFolder(folder));
                menu.Library.Text = $"选择本地表情目录…（{count} 张）";
                await CheckPending($"本次运行已索引 {count} 张图片");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Notify("无法读取所选目录，已保留原索引"); }
            finally { menu.Library.Enabled = true; }
        };
        string? AskKey(bool database)
        {
            using var dialog = new Form
            {
                Text = database ? "表情数据库密钥" : "表情文件密钥", ClientSize = new Size(390, 142), StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                AutoScaleMode = AutoScaleMode.Dpi
            };
            var info = new Label { Text = database ? "请输入已有的数据库密钥。明文数据库留空即可。" :
                "仅限已有的表情文件密钥。只在本次运行有效，留空可清除。", Left = 14, Top = 13, Width = 366, Height = 36 };
            var input = new TextBox { Left = 14, Top = 51, Width = 360, UseSystemPasswordChar = true,
                PlaceholderText = database ? "64 位十六进制字符" : "32 位十六进制字符" };
            var accept = new Button { Text = "确定", Left = 206, Top = 95, Width = 80, Height = 30, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "取消", Left = 294, Top = 95, Width = 80, Height = 30, DialogResult = DialogResult.Cancel };
            dialog.Controls.AddRange([info, input, accept, cancel]);
            dialog.AcceptButton = accept;
            dialog.CancelButton = cancel;
            return dialog.ShowDialog() == DialogResult.OK ? input.Text.Trim() : null;
        }
        menu.ClearMetadata.Click += (_, _) =>
        {
            StickerCdn.Imported = new();
            menu.ClearMetadata.Available = false;
            Notify("已清除本次导入的元数据");
        };
        menu.Metadata.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Title = "选择表情数据库、表情消息 XML、搜索结果 JSON 或 URL 清单",
                Filter = "表情元数据|*.db;*.sqlite;*.xml;*.json;*.txt" };
            menu.Metadata.Enabled = menu.ClearMetadata.Enabled = false;
            try
            {
                if (OriginalImages.AccountRoot() is string root)
                {
                    var databases = Directory.EnumerateDirectories(root)
                        .Select(dir => Path.Combine(dir, @"db_storage\emoticon\emoticon.db"))
                        .Where(File.Exists).Take(2).ToArray();
                    if (databases.Length == 1) picker.FileName = databases[0];
                    else picker.InitialDirectory = root;
                }
                if (picker.ShowDialog() != DialogResult.OK) return;
                var path = picker.FileName;
                var password = Path.GetExtension(path).ToLowerInvariant() is ".db" or ".sqlite" ? AskKey(true) : "";
                if (password == null) return;
                var entries = await Task.Run(() => StickerCdn.Load(path, password));
                if (entries.Count == 0) { Notify("没有可匹配的表情元数据，保留原清单"); return; }
                entries.Merge(StickerCdn.Imported);
                StickerCdn.Imported = entries;
                await CheckPending($"已载入 {entries.Count} 个表情，其中 {entries.KeyCount} 个有单图参数", true);
            }
            catch (System.Xml.XmlException) { Notify("表情消息 XML 格式不正确"); }
            catch (System.Text.Json.JsonException) { Notify("搜索结果 JSON 格式不正确"); }
            catch (Microsoft.Data.Sqlite.SqliteException) { Notify("无法读取表情数据库，请核对文件和数据库密钥"); }
            catch (ArgumentException e) { Notify(e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify("无法读取表情元数据文件"); }
            finally { menu.Metadata.Enabled = menu.ClearMetadata.Enabled = true; }
        };
        menu.Key.Click += async (_, _) =>
        {
            var value = AskKey(false);
            if (value == null) return;
            try { StickerFiles.SetKey(value); }
            catch (ArgumentException error) { Notify(error.Message); return; }
            if (value.Length == 0) Notify("表情文件密钥已清除");
            else await CheckPending("本次运行已设置表情文件密钥");
        };
        async Task Copy(string path, Point point, bool thumb)
        {
            Status("正在写入剪贴板");
            var format = StickerSource.Describe(path);
            ClipboardService.Copy(path, menu.Files.Checked, includeGifPreview: false);
            await VerifyCopy(path, System.Windows.Clipboard.GetFileDropList);
            Report(point, (thumb ? "已复制展示图 " : "已复制 ") + format);
        }
        using var recovery = new FavoriteMenu(menu, watch, () => AskKey(true), Copy, Report, progress, Notify);
        using var listener = new RightClickListener(hint, watch, () => menu.Original.Checked, Copy, Report, Status, recovery);
        Status("已就绪，在微信表情搜索结果上右键复制");
        foreach (var file in new DirectoryInfo(StickerSource.Cache).EnumerateFiles())
            if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7) &&
                (Path.GetFileNameWithoutExtension(file.Name).Length == 24 ||
                    (file.Extension == ".gif" && Path.GetFileNameWithoutExtension(file.Name).Length == 32 &&
                    Path.GetFileNameWithoutExtension(file.Name).All(char.IsAsciiHexDigit))) &&
                file.Extension is ".png" or ".jpg" or ".gif" or ".webp" or ".wxgf")
                try { file.Delete(); } catch (IOException) { /* 文件正在使用 */ }
        try { Application.Run(); }
        finally { StickerFiles.SetKey(""); }
    }

    // 写入只做一次。剪贴板忙或列表暂时为空时，等 UI 线程处理消息后复核。
    internal static async Task VerifyCopy(string path, Func<System.Collections.Specialized.StringCollection> read)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) await Task.Delay(60);
            try
            {
                var files = read();
                if (files.Count == 0) continue;
                if (string.Equals(files[0], path, StringComparison.OrdinalIgnoreCase)) return;
                break;
            }
            catch (ExternalException ex) when (ex.HResult == unchecked((int)0x800401D0) && attempt < 2) { }
        }
        throw new InvalidOperationException("剪贴板里没有表情文件，请重试");
    }
}

internal sealed class RightClickListener : IDisposable
{
    private delegate nint MouseCallback(int code, nint message, nint data);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookExW(int type, MouseCallback callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    private readonly MouseCallback callback;
    private readonly nint hook;
    private bool busy;

    internal RightClickListener(Control ui, PreviewWatch watch, Func<bool> originalOnly, Func<string, Point, bool, Task> copy,
        Action<Point, string> report, Action<string> status, FavoriteMenu recovery)
    {
        _ = ui.Handle;
        callback = (code, message, data) =>
        {
            if (code >= 0 && message is 0x201 or 0x20A or 0x20E) watch.Invalidate();
            if (code >= 0 && message == 0x204 && !busy) // WM_RBUTTONDOWN
            {
                var point = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
                ui.BeginInvoke(() => Resolve(point));
            }
            return CallNextHookEx(0, code, message, data);
        };
        hook = SetWindowsHookExW(14, callback, 0, 0); // WH_MOUSE_LL
        if (hook == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        async void Resolve(Point point)
        {
            if (busy) return;
            busy = true;
            recovery.Cancel();
            var sequence = FavoriteMenu.GetClipboardSequenceNumber();
            try
            {
                IProgress<string> progress = new Progress<string>(status);
                bool strict = originalOnly();
                var path = await Task.Run(() => watch.Resolve(point, progress.Report, strict));
                if (path is { } selected) await copy(selected.Path, point, selected.Thumbnail);
            }
            catch (EncryptedMiss ex) { recovery.Missed(ex, point, sequence); }
            catch (InvalidOperationException ex) { report(point, ex.Message); }
            catch (ExternalException) { report(point, "剪贴板或面板忙，请重试"); }
            catch (Exception ex) when (ex is ElementNotAvailableException or IOException or
                UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException)
            { report(point, "无法读取表情，请重试"); }
            finally { busy = false; }
        }
    }

    public void Dispose()
    {
        UnhookWindowsHookEx(hook);
        GC.KeepAlive(callback);
    }
}

internal sealed class CopyHint : Form
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 2200 };
    private readonly Label label = new() { AutoSize = true, Padding = new Padding(12, 8, 12, 8) };
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var options = base.CreateParams;
            options.ExStyle |= 0x08000000 | 0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return options;
        }
    }

    internal CopyHint()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.FromArgb(33, 42, 39);
        ForeColor = Color.White;
        Controls.Add(label);
        timer.Tick += (_, _) => { timer.Stop(); Hide(); };
    }

    internal void ShowAt(Point point, string message)
    {
        label.Text = message;
        ClientSize = label.PreferredSize;
        var area = Screen.FromPoint(point).WorkingArea;
        Location = new Point(Math.Clamp(point.X - Width / 2, area.Left, area.Right - Width),
            point.Y - Height - 24 < area.Top ? point.Y + 24 : point.Y - Height - 24);
        Show();
        timer.Stop();
        timer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}
