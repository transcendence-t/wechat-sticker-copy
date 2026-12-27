using System.Windows.Forms;

namespace StickerSearch;

internal sealed class TrayMenu : ContextMenuStrip
{
    internal readonly ToolStripMenuItem Original = new("只取原图") { CheckOnClick = true, Checked = true };
    internal readonly ToolStripMenuItem Files = new("仅复制文件") { CheckOnClick = true };
    internal readonly ToolStripMenuItem Retry = new() { Available = false };
    internal readonly ToolStripMenuItem Cdn = new("从腾讯 CDN 补取原图") { CheckOnClick = true, Checked = StickerCdn.Enabled };
    internal readonly ToolStripMenuItem Favorites = new("读取微信收藏") { CheckOnClick = true, Checked = WxEmoticon.Enabled };
    internal readonly ToolStripMenuItem WaitForSync = new("缺图时等待收藏同步（10 秒）") { CheckOnClick = true };
    internal readonly ToolStripMenuItem Live = new("连接收藏数据库…");
    internal readonly ToolStripMenuItem Library = new("选择本地表情目录…");
    internal readonly ToolStripMenuItem Metadata = new("导入表情元数据…");
    internal readonly ToolStripMenuItem ClearMetadata = new("清除已导入的元数据") { Available = false };
    internal readonly ToolStripMenuItem Key = new("设置表情文件密钥…");

    internal TrayMenu()
    {
        var settings = new ToolStripMenuItem("更多设置");
        settings.DropDownItems.AddRange(new ToolStripItem[] {
            Cdn, Favorites, WaitForSync, Live, new ToolStripSeparator(),
            Library, Metadata, ClearMetadata, Key
        });
        Items.AddRange(new ToolStripItem[] { Original, Files, Retry, settings, new ToolStripSeparator() });
        Items.Add("退出", null, (_, _) => Application.ExitThread());
        Favorites.CheckedChanged += (_, _) => WxEmoticon.Enabled = Favorites.Checked;
        Cdn.CheckedChanged += (_, _) => StickerCdn.Enabled = Cdn.Checked;
    }

    internal bool CanRecover => Favorites.Checked && (!Live.Checked || Cdn.Checked);

    internal void RefreshActions(string? pending)
    {
        WaitForSync.Enabled = CanRecover;
        Live.Enabled = Live.Checked || (Favorites.Checked && Cdn.Checked);
        Retry.Available = CanRecover && pending != null;
        if (pending != null) Retry.Text = $"从收藏找回并复制（{pending[..8]}）";
        ClearMetadata.Available = StickerCdn.Imported.Count > 0;
    }
}
