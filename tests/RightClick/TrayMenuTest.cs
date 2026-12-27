using System;
using System.Linq;
using System.Windows.Forms;
using StickerSearch;

static class TrayMenuTest
{
    internal static void Run(Action<bool, string> check)
    {
        using var menu = new TrayMenu();
        string[] Commands(ToolStripItemCollection items) =>
            items.OfType<ToolStripMenuItem>().Where(item => item.Available).Select(item => item.Text).ToArray();
        menu.RefreshActions(null);
        check(Commands(menu.Items).SequenceEqual(new[] { "只取原图", "仅复制文件", "更多设置", "退出" }),
            "托盘主菜单默认只有四项");
        var settings = menu.Items.OfType<ToolStripMenuItem>().Single(item => item.HasDropDownItems);
        check(Commands(settings.DropDownItems).Length == 7 && !menu.ClearMetadata.Available,
            "来源和导入选项集中在更多设置，无导入时隐藏清除入口");
        check(menu.Original.Checked && !menu.Files.Checked && !menu.WaitForSync.Checked, "保留默认复制与收藏设置");
        menu.Files.PerformClick();
        check(menu.Files.Checked && menu.Original.Checked, "文件模式不改变原图开关");
        const string id = "ABCDEF0123456789ABCDEF0123456789";
        menu.RefreshActions(id);
        check(menu.Retry.Available && menu.Retry.Text.Contains(id[..8]), "有缺图时显示找回入口和目标编号");
        menu.Favorites.PerformClick();
        menu.RefreshActions(id);
        check(!WxEmoticon.Enabled && !menu.Retry.Available && !menu.WaitForSync.Enabled && !menu.Live.Enabled,
            "关闭收藏时隐藏找回入口并停用同步选项");
        menu.Favorites.PerformClick();
        menu.Cdn.PerformClick();
        menu.RefreshActions(id);
        check(!StickerCdn.Enabled && menu.Retry.Available && !menu.Live.Enabled, "关闭 CDN 后可从本地收藏找回");
        menu.Live.Checked = true;
        menu.RefreshActions(id);
        check(!menu.Retry.Available && menu.Live.Enabled, "实时库缺少 CDN 时仍可断开连接");
        menu.Cdn.PerformClick();
        StickerCdn.Imported.Add(id, "https://mmbiz.qpic.cn/mmemoticon/test/0");
        menu.RefreshActions(null);
        check(!menu.Retry.Available && menu.ClearMetadata.Available, "缺图解决后隐藏重试，导入后显示清除入口");
        StickerCdn.Imported = new();
    }
}
