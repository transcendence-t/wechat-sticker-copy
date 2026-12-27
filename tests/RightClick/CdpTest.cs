using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using StickerSearch;

static class CdpTest
{
    const string Page = "weixin://resourceid/SearchEmotion/app.html?test=1";
    static readonly Rect Viewport = new(-500, 200, 500, 500);
    static readonly Rect Tile = new(-400, 300, 100, 100);

    public static async Task Run(string resource, string profiles, string output, byte[] gif, Action<bool, string> check)
    {
        using var reserve = new TcpListener(IPAddress.Loopback, 0);
        reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        reserve.Stop();
        var ws = $"ws://127.0.0.1:{port}/devtools/page/test";
        object PageEntry(string url, string socket) => new { type = "page", url, webSocketDebuggerUrl = socket };
        bool Rejected(params object[] entries)
        {
            try { CdpSticker.Target(JsonSerializer.SerializeToElement(entries), port); return false; }
            catch (InvalidOperationException) { return true; }
        }
        var target = PageEntry(Page, ws);
        check(Rejected(PageEntry("https://example.org/SearchEmotion/app.html", ws)) &&
              Rejected(target, target), "拒绝其他页面及多个搜索目标");
        check(Rejected(PageEntry(Page, ws.Replace("127.0.0.1", "example.org"))) &&
              Rejected(PageEntry(Page, ws.Replace($":{port}/", ":80/"))) &&
              Rejected(PageEntry(Page, ws.Replace("/page/", "/browser/"))), "拒绝跨主机、跨端口和浏览器级调试地址");

        using var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        using var timeout = new CancellationTokenSource(7000);
        var token = timeout.Token;
        async Task Serve(string second, Task received)
        {
            var list = await server.GetContextAsync().WaitAsync(token);
            if (list.Request.RawUrl != "/json/list") throw new Exception("错误的列表地址");
            list.Response.Close(JsonSerializer.SerializeToUtf8Bytes(new[] {
                PageEntry("https://example.org/", "ws://example.org/"), target }), false);
            var context = await server.GetContextAsync().WaitAsync(token);
            if (context.Request.RawUrl != "/devtools/page/test") throw new Exception("错误的页面");
            using var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
            foreach (int id in new[] { 1, 2 })
            {
                var bytes = new byte[8192];
                int count = 0;
                ValueWebSocketReceiveResult part;
                do
                {
                    part = await socket.ReceiveAsync(bytes.AsMemory(count), token);
                    count += part.Count;
                } while (!part.EndOfMessage);
                using var request = JsonDocument.Parse(bytes.AsMemory(0, count));
                var msg = request.RootElement;
                var js = msg.GetProperty("params").GetProperty("expression").GetString();
                if (msg.GetProperty("method").GetString() != "Runtime.evaluate" ||
                    !js.Contains("getComputedStyle") || !js.EndsWith("([0.2,0.2,0.4,0.4])"))
                    throw new Exception("坐标换算或资源读取脚本有误");
                await socket.SendAsync("{\"method\":\"event\"}"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, token);
                var reply = JsonSerializer.SerializeToUtf8Bytes(new {
                    id, result = new { result = new { type = "string", value = id == 1 ? resource : second } }
                });
                await socket.SendAsync(reply.AsMemory(0, 9), WebSocketMessageType.Text, false, token);
                await socket.SendAsync(reply.AsMemory(9), WebSocketMessageType.Text, true, token);
            }
            // 客户端读完最后一片再释放模拟连接，避免提前重置套接字。
            await received.WaitAsync(token);
        }

        async Task<string> ReadFromServer(string second)
        {
            var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var service = Serve(second, received.Task);
            try { return await CdpSticker.Read(Viewport, Tile, port); }
            finally { received.TrySetResult(); await service; }
        }
        var resourceId = await ReadFromServer(resource);
        check(File.ReadAllBytes(StickerSource.ByResource(resourceId, profiles, output)).SequenceEqual(gif),
            "本机模拟 CDP 列表、分帧响应、坐标换算和 GIF 原文件读取");
        try { await ReadFromServer("https://mmbiz.qpic.cn/mmemoticon/test/0"); throw new Exception("未拒绝换图"); }
        catch (InvalidOperationException ex) { check(ex.Message.Contains("表情已变化"), "两次读取间内容变化则停止复制"); }
    }
}
