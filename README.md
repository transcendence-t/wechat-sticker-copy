# 微信表情右键复制

**在微信里搜表情，右键复制，去别的聊天软件按 Ctrl + V 粘贴。**

微信的表情搜索很好用。可换到别的聊天软件，我经常就搜不到想用的图。比如 QQ 里搜出来的表情，我总觉得有点低龄化，画风也不太好看，很多梗都过时了。

偏偏微信的表情搜索结果没有复制入口。为了把搜到的表情用到别处，我做了这个 Windows 小工具。

## 下载与使用

[下载 1.0 版（Windows x64）](https://github.com/transcendence-t/wechat-sticker-copy/releases/download/v1.0/WeChatStickerCopy.exe) · [查看发布页](https://github.com/transcendence-t/wechat-sticker-copy/releases/tag/v1.0)

需要电脑版微信和 [.NET 10 桌面运行时（x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。

1. 双击运行 `WeChatStickerCopy.exe`，任务栏托盘里会出现 😋 图标。
2. 在微信表情面板里搜索，等图片加载完成，**右键单击想要的表情**。左键仍会直接发送。
3. 看到“已复制”后，切换到其他聊天软件，按 **Ctrl + V** 粘贴。

如果粘贴动图时只显示第一帧，可以右键托盘图标，勾选“仅复制文件”再试一次。

## 哪些表情能复制？

目前大多数表情都能直接复制，包括 GIF 动图。默认只取原图，复制失败时会保留剪贴板原有内容。

少数加密专辑表情无法直接复制。可以先在手机微信把这张图添加到表情，等电脑端同步后，在托盘的“更多设置”里选择“连接收藏数据库…”，用已有的数据库密钥连接，再点“从收藏找回并复制”。如果收藏记录提供了所需的解密信息，就有机会取回原图。**这套操作比较麻烦，不建议专门为此折腾。**

## 工作方式

工具在本机只读检查微信表情搜索页的渲染进程和图片缓存，按内容校验原图。默认也会读取本地导出的微信收藏，缺图时尝试从腾讯 CDN 下载。这两项都可以在“更多设置”中关闭。工具不会自动发送消息或增删收藏。

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK 后，在仓库根目录运行以下命令。

```powershell
dotnet publish RightClick/RightClick.csproj -c Release -p:DebugType=None -o dist
dotnet run -c Release --project tests/RightClick/RightClickSmoke.csproj
```

托盘图标由 [Twemoji 😋](https://github.com/twitter/twemoji/blob/v14.0.2/assets/72x72/1f60b.png) 转为 ICO，© Twitter, Inc and other contributors，采用 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) 许可。
