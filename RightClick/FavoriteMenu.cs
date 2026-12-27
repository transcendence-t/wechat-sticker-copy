using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StickerSearch;

internal sealed class FavoriteMenu : IDisposable
{
    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    private readonly TrayMenu menu;
    private readonly Action<Point, string> report;
    private readonly Func<string, Point, bool, Task> copy;
    private readonly IProgress<string> status;
    private readonly PreviewWatch watch;
    private FavoriteRecovery source = new(WxEmoticon.Local);
    private CancellationTokenSource? waiting;

    internal FavoriteMenu(TrayMenu menu,
        PreviewWatch watch, Func<string?> ask, Func<string,Point,bool,Task> copy, Action<Point,string> report,
        IProgress<string> status, Action<string> notify)
    {
        this.menu = menu;
        this.watch = watch;
        this.copy = copy;
        this.report = report;
        this.status = status;
        var live = menu.Live;
        var select = live.Text;
        menu.Opening += (_, _) => menu.RefreshActions(watch.Pending);
        menu.Retry.Click += (_, _) =>
        {
            if (watch.Pending is string id) Recover(id, GetClipboardSequenceNumber(), Cursor.Position);
        };
        menu.Favorites.CheckedChanged += (_, _) => Cancel();
        menu.WaitForSync.CheckedChanged += (_, _) => Cancel();
        menu.Cdn.CheckedChanged += (_, _) => Cancel();
        live.Click += (_, _) =>
        {
            Cancel();
            if (live.Checked)
            {
                source = new(WxEmoticon.Local);
                live.Checked = false;
                live.Text = select;
                notify("已断开实时收藏数据库");
                return;
            }
            using var picker = new OpenFileDialog { Title = "只读查询微信收藏，密钥仅保留到断开或退出", Filter = "微信表情库|*.db;*.sqlite" };
            var accounts = WeChatFolders.Accounts();
            if (accounts.Length == 1) picker.FileName = accounts[0].Database;
            if (picker.ShowDialog() != DialogResult.OK || ask() is not string password) return;
            try
            {
                StickerCdn.ReadDatabase(picker.FileName, password, new string('0', 32));
                source = new(WxEmoticon.Local, picker.FileName, password);
                live.Checked = true;
                live.Text = "断开收藏数据库";
                notify("已连接收藏数据库，仅本次运行有效");
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or ArgumentException or IOException or InvalidDataException)
            { notify("无法读取表情数据表，请核对表情数据库和密钥"); }
        };
    }

    internal void Missed(EncryptedMiss miss, Point point, uint sequence)
    {
        if (!menu.CanRecover) report(point, miss.Message);
        else if (menu.WaitForSync.Checked) Recover(miss.Id, sequence, point);
        else report(point, miss.Message + "。可从托盘重查收藏");
    }

    internal void Cancel() => waiting?.Cancel();
    public void Dispose() => Cancel();

    private async void Recover(string id, uint sequence, Point point)
    {
        Cancel();
        using var task = new CancellationTokenSource();
        waiting = task;
        var lookup = source;
        report(point, $"正在检查收藏 {id[..8]}，最多等待同步 10 秒");
        try
        {
            var path = await Task.Run(() => lookup.Wait(id, status.Report, task.Token), task.Token);
            if (task.IsCancellationRequested) return;
            if (path == null) { report(point, "收藏中未取得原图，刷新收藏后可在托盘重查"); return; }
            if (!FavoriteRecovery.CanCopy(sequence, GetClipboardSequenceNumber(), task.Token))
            {
                report(point, "已找回原图，剪贴板有变化，请从托盘重新复制");
                return;
            }
            await copy(path, point, false);
            watch.Complete(id);
        }
        catch (OperationCanceledException) when (task.IsCancellationRequested) { }
        catch (InvalidOperationException e) { if (!task.IsCancellationRequested) report(point, e.Message); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidDataException or UnauthorizedAccessException
            or ExternalException or NotSupportedException or FormatException or ArgumentException)
        { if (!task.IsCancellationRequested) report(point, $"收藏补图未完成（{e.GetType().Name}）"); }
        finally { if (waiting == task) waiting = null; }
    }
}
