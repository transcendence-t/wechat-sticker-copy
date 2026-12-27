#nullable enable
using System;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace StickerSearch;

internal static class CdpSticker
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseCookies = false, UseProxy = false, AllowAutoRedirect = false
    }) { MaxResponseContentBufferSize = 1024 * 1024 };

    internal static Uri Target(JsonElement list, int port)
    {
        Uri? target = null;
        foreach (var page in list.EnumerateArray())
        {
            if (!page.TryGetProperty("type", out var type) || type.GetString() != "page" ||
                !page.TryGetProperty("url", out var url) || !WeixinPanel.IsSearchPage(url.GetString() ?? "")) continue;
            if (target != null) throw new InvalidOperationException("多个表情搜索页，暂时无法确定目标");
            // 只允许连接返回列表的同一个本机端口，拒绝转发到任意地址。
            if (!page.TryGetProperty("webSocketDebuggerUrl", out var socket) ||
                !Uri.TryCreate(socket.GetString(), UriKind.Absolute, out target) ||
                target.Scheme != "ws" || target.Host != "127.0.0.1" || target.Port != port ||
                target.UserInfo != "" || target.Fragment != "" ||
                !Regex.IsMatch(target.PathAndQuery, @"\A/devtools/page/[a-zA-Z0-9_-]+\z"))
                throw new InvalidOperationException("搜索页没有可用的本机 CDP 地址");
        }
        return target ?? throw new InvalidOperationException("CDP 未列出微信表情搜索页");
    }

    private static async Task<Uri> Find(int port, CancellationToken token)
    {
        var bytes = await Client.GetByteArrayAsync($"http://127.0.0.1:{port}/json/list", token);
        using var list = JsonDocument.Parse(bytes);
        return Target(list.RootElement, port);
    }

    internal static async Task<string> Read(Rect viewport, Rect tile, int port)
    {
        if (viewport.IsEmpty || !viewport.Contains(tile))
            throw new InvalidOperationException("表情超出网页范围，请重新右键");
        double[] bounds = [(tile.Left - viewport.Left) / viewport.Width,
            (tile.Top - viewport.Top) / viewport.Height, (tile.Right - viewport.Left) / viewport.Width,
            (tile.Bottom - viewport.Top) / viewport.Height];
        using var reader = new StreamReader(typeof(CdpSticker).Assembly.GetManifestResourceStream("ReadSticker.js")!);
        var expression = $"({reader.ReadToEnd()})({JsonSerializer.Serialize(bounds)})";
        using var timeout = new CancellationTokenSource(2500);
        var token = timeout.Token;
        try
        {
            var target = await Find(port, token);
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(target, Client, token);
            var key = await Query(socket, expression, 1, token);
            if (key != await Query(socket, expression, 2, token))
                throw new InvalidOperationException("表情已变化，请重新右键");
            return key;
        }
        catch (HttpRequestException) { throw new InvalidOperationException($"微信 CDP 未连接（端口 {port}），未复制"); }
        catch (OperationCanceledException) { throw new InvalidOperationException("CDP 读取超时，未复制"); }
        catch (WebSocketException) { throw new InvalidOperationException("无法连接表情页调试接口"); }
        catch (JsonException) { throw new InvalidOperationException("CDP 响应无法解析，未复制"); }
    }

    private static async Task<string> Query(ClientWebSocket socket, string expression, int id, CancellationToken token)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id, method = "Runtime.evaluate", @params = new { expression, returnByValue = true, silent = true }
        });
        await socket.SendAsync(payload.AsMemory(), WebSocketMessageType.Text, true, token);
        var buffer = new byte[16384];
        while (true)
        {
            int count = 0;
            ValueWebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(buffer.AsMemory(count), token);
                if (part.MessageType != WebSocketMessageType.Text)
                    throw new InvalidOperationException("表情页已断开，未复制");
                count += part.Count;
                if (count == buffer.Length && !part.EndOfMessage)
                    throw new InvalidOperationException("CDP 响应过长，未复制");
            } while (!part.EndOfMessage);

            using var reply = JsonDocument.Parse(buffer.AsMemory(0, count));
            var msg = reply.RootElement;
            if (!msg.TryGetProperty("id", out var seq) || seq.GetInt32() != id) continue;
            if (!msg.TryGetProperty("result", out var result) || result.TryGetProperty("exceptionDetails", out _) ||
                !result.TryGetProperty("result", out var remote) || !remote.TryGetProperty("value", out var value))
                throw new InvalidOperationException("CDP 无法读取表情样式");
            return value.GetString() switch
            {
                "page" => throw new InvalidOperationException("表情搜索页未显示"),
                "position" => throw new InvalidOperationException("格子位置不一致，未复制"),
                "loading" => throw new InvalidOperationException("图片尚未加载或存在多个候选"),
                var url => StickerIdentity.FromUrl(url) ?? throw new InvalidOperationException("没有可用的表情资源地址")
            };
        }
    }
}
