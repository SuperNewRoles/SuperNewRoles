using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Il2CppInterop.Runtime;
using SuperNewRoles.AiAssist.MiniJson;

namespace SuperNewRoles.AiAssist;

/// <summary>
/// AIアシストの MCP サーバー（Streamable HTTP のうち、JSON で返す最小限の形）。
/// 自分の PC（127.0.0.1）からだけ接続でき、ゲームの操作はメインスレッドで実行する。
/// </summary>
public static class AiAssistMcp
{
    public const int BasePort = 38710;
    private const int PortRange = 10;
    private const string ProtocolVersion = "2025-06-18";
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxBodyBytes = 2 * 1024 * 1024;
    private const int MainThreadTimeoutMs = 15000;
    private const int MaxActionsPerFrame = 20;

    public static int Port { get; private set; }
    public static bool Running => listener != null;
    public static string Url => $"http://127.0.0.1:{Port}/mcp";
    /// <summary>最後に AI から通信があった時刻（UTC）</summary>
    public static DateTime LastRequestUtc { get; private set; } = DateTime.MinValue;
    /// <summary>接続してきた AI の名前（initialize の clientInfo）</summary>
    public static string ClientName { get; private set; } = "";
    public static string LastError { get; private set; } = "";

    private static TcpListener listener;
    private static volatile bool stopping;
    /// <summary>バージョン表示（メインスレッドで先に読んでおく）</summary>
    private static string serverVersion = "";
    private static readonly ConcurrentQueue<Action> mainQueue = new();

    public static void Start()
    {
        if (Running) return;
        LastError = "";
        try { serverVersion = Statics.VersionString; } catch { }
        for (int port = BasePort; port < BasePort + PortRange; port++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                listener = l;
                Port = port;
                stopping = false;
                // ゲームの中では非同期 I/O がうまく回らないので、専用スレッドで受け付ける
                new Thread(() => RunAttached(() => AcceptLoop(l))) { IsBackground = true, Name = "AiAssistMcp" }.Start();
                Logger.Info($"[AiAssist] MCP サーバーを開始しました: {Url}");
                return;
            }
            catch (SocketException)
            {
                // 使われているポートなら次を試す
            }
        }
        LastError = ModTranslation.GetString("AiAssist.NoFreePort");
    }

    public static void Stop()
    {
        if (!Running) return;
        stopping = true;
        try { listener.Stop(); } catch { }
        listener = null;
        Logger.Info("[AiAssist] MCP サーバーを止めました");
    }

    /// <summary>メインスレッド（HudManager.Update）から毎フレーム呼ぶ</summary>
    public static void RunPending()
    {
        for (int n = 0; n < MaxActionsPerFrame && mainQueue.TryDequeue(out var action); n++)
        {
            try { action(); }
            catch (Exception e) { Logger.Error("[AiAssist] " + e); }
        }
    }

    /// <summary>ゲームの操作をメインスレッドで実行して結果を待つ</summary>
    private static JsonNode InvokeMain(Func<JsonNode> func)
    {
        var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        mainQueue.Enqueue(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception e) { tcs.SetException(e); }
        });
        if (!tcs.Task.Wait(MainThreadTimeoutMs))
            throw new AiAssistException("ゲームが応答しません（ロビーを離れたか、ゲームが止まっている可能性があります）");
        return tcs.Task.Result;
    }

    /// <summary>このスレッドをゲーム（IL2CPP）に登録してから動かす。登録しないと固まることがある</summary>
    private static void RunAttached(Action action)
    {
        IntPtr thread = IntPtr.Zero;
        try
        {
            if (IL2CPP.il2cpp_thread_current() == IntPtr.Zero)
                thread = IL2CPP.il2cpp_thread_attach(IL2CPP.il2cpp_domain_get());
        }
        catch { }
        try { action(); }
        catch (Exception e) { LastError = e.Message; }
        finally
        {
            if (thread != IntPtr.Zero)
            {
                try { IL2CPP.il2cpp_thread_detach(thread); } catch { }
            }
        }
    }

    private static void AcceptLoop(TcpListener l)
    {
        while (!stopping)
        {
            TcpClient client;
            try { client = l.AcceptTcpClient(); }
            catch { break; }
            new Thread(() => RunAttached(() => HandleClient(client))) { IsBackground = true, Name = "AiAssistMcpClient" }.Start();
        }
    }

    // ───────── HTTP ─────────

    private static void HandleClient(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 10000;
                var network = client.GetStream();
                // 1 バイトずつ読むので、バッファを挟んでシステムコールを減らす
                var input = new BufferedStream(network, 8192);
                if (!ReadRequest(input, out string method, out string path, out var headers, out string body))
                {
                    WriteResponse(network, 400, "Bad Request", null, null);
                    return;
                }

                // ブラウザのページからの接続（DNS リバインディングなど）は断る
                if (headers.TryGetValue("origin", out var origin) && !IsLocalOrigin(origin))
                {
                    WriteResponse(network, 403, "Forbidden", null, null);
                    return;
                }

                string p = path.Split('?')[0].TrimEnd('/');
                if (p != "/mcp" && p != "")
                {
                    WriteResponse(network, 404, "Not Found", null, null);
                    return;
                }
                switch (method)
                {
                    case "POST":
                        break;
                    case "DELETE":
                        WriteResponse(network, 200, "OK", null, null);
                        return;
                    default:
                        // サーバーからのイベント配信（SSE）は使わない
                        WriteResponse(network, 405, "Method Not Allowed", null, null, "Allow: POST\r\n");
                        return;
                }

                LastRequestUtc = DateTime.UtcNow;
                JsonNode response = HandleJsonRpcText(body);
                if (response == null)
                    WriteResponse(network, 202, "Accepted", null, null);
                else
                    WriteResponse(network, 200, "OK", "application/json", response.ToJsonString());
            }
            catch (Exception e)
            {
                LastError = e.Message;
            }
        }
    }

    private static bool IsLocalOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        return uri.Host is "127.0.0.1" or "localhost" or "[::1]" or "::1";
    }

    private static bool ReadRequest(Stream stream, out string method, out string path, out Dictionary<string, string> headers, out string body)
    {
        method = path = body = "";
        headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // ヘッダー部分（\r\n\r\n まで）を読む
        var head = new List<byte>(1024);
        while (true)
        {
            if (head.Count >= MaxHeaderBytes) return false;
            int b = stream.ReadByte();
            if (b < 0) return false;
            head.Add((byte)b);
            int n = head.Count;
            if (n >= 4 && head[n - 4] == '\r' && head[n - 3] == '\n' && head[n - 2] == '\r' && head[n - 1] == '\n') break;
        }
        string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n");
        string[] first = lines[0].Split(' ');
        if (first.Length < 2) return false;
        method = first[0].ToUpperInvariant();
        path = first[1];
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0) headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        int length = 0;
        if (headers.TryGetValue("content-length", out var lenText) && !int.TryParse(lenText, out length)) return false;
        if (length < 0 || length > MaxBodyBytes) return false;
        var buf = new byte[length];
        int read = 0;
        while (read < length)
        {
            int r = stream.Read(buf, read, length - read);
            if (r <= 0) return false;
            read += r;
        }
        body = Encoding.UTF8.GetString(buf);
        return true;
    }

    private static void WriteResponse(Stream stream, int status, string reason, string contentType, string body, string extraHeaders = "")
    {
        byte[] bytes = body == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(body);
        var sb = new StringBuilder(128);
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
        if (contentType != null) sb.Append("Content-Type: ").Append(contentType).Append("; charset=utf-8\r\n");
        sb.Append("Content-Length: ").Append(bytes.Length).Append("\r\n");
        sb.Append("Connection: close\r\n");
        sb.Append(extraHeaders);
        sb.Append("\r\n");
        byte[] headBytes = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(headBytes, 0, headBytes.Length);
        if (bytes.Length > 0) stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    // ───────── JSON-RPC / MCP ─────────

    private static JsonNode HandleJsonRpcText(string body)
    {
        JsonNode node;
        try { node = JsonNode.Parse(body); }
        catch { return RpcError(null, -32700, "JSON が読めません"); }

        if (node is JsonArray batch)
        {
            var results = new JsonArray();
            foreach (var item in batch)
            {
                var r = HandleJsonRpc(item as JsonObject);
                if (r != null) results.Add(r);
            }
            return results.Count == 0 ? null : results;
        }
        return HandleJsonRpc(node as JsonObject);
    }

    private static JsonNode HandleJsonRpc(JsonObject req)
    {
        if (req == null) return RpcError(null, -32600, "リクエストの形が正しくありません");
        // パースした木は他のスレッドと共有しないので、そのまま使ってよい
        JsonNode id = req["id"];
        string method = req["method"] is JsonValue m && m.TryGetValue(out string ms) ? ms : "";
        bool isNotification = id == null;
        try
        {
            JsonNode result;
            switch (method)
            {
                case "initialize":
                    ClientName = req["params"]?["clientInfo"]?["name"] is JsonValue cn && cn.TryGetValue(out string cname) ? cname : "AI";
                    string requested = req["params"]?["protocolVersion"] is JsonValue pv && pv.TryGetValue(out string pvs) ? pvs : null;
                    result = new JsonObject
                    {
                        ["protocolVersion"] = string.IsNullOrEmpty(requested) ? ProtocolVersion : requested,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "supernewroles", ["version"] = serverVersion },
                        ["instructions"] = AiAssistTools.Instructions,
                    };
                    break;
                case "ping":
                    result = new JsonObject();
                    break;
                case "tools/list":
                    result = new JsonObject { ["tools"] = AiAssistTools.ToolList };
                    break;
                case "tools/call":
                {
                    string name = req["params"]?["name"] is JsonValue nv && nv.TryGetValue(out string ns) ? ns : "";
                    var args = req["params"]?["arguments"] as JsonObject ?? new JsonObject();
                    try
                    {
                        JsonNode content = InvokeMain(() => AiAssistTools.Call(name, args));
                        result = ToolResult(content.ToJsonString(), false);
                    }
                    catch (Exception e)
                    {
                        var inner = e is AggregateException ae && ae.InnerException != null ? ae.InnerException : e;
                        string msg = inner is AiAssistException ? inner.Message : $"{inner.GetType().Name}: {inner.Message}";
                        result = ToolResult(msg, true);
                    }
                    break;
                }
                default:
                    if (isNotification || method.StartsWith("notifications/")) return null;
                    return RpcError(id, -32601, $"{method} はありません");
            }
            if (isNotification) return null;
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        }
        catch (Exception e)
        {
            return isNotification ? null : RpcError(id, -32603, e.Message);
        }
    }

    private static JsonObject ToolResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    private static JsonObject RpcError(JsonNode id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };
}

/// <summary>AI にそのまま見せてよいエラー</summary>
public class AiAssistException : Exception
{
    public AiAssistException(string message) : base(message) { }
}
