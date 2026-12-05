using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Test.Harness;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    /// <summary>
    /// HTTP の送信を差し替えない (既定の送信の) 接続で、このマシンの中 (127.0.0.1) だけを相手にする。
    /// 設定の検証は http を loopback に限って許すので、待ち受けていない宛先・自前の小さな HTTP サーバーを使える。
    /// </summary>
    public class NetSuiteConnectionSocketTest
    {
        /// <summary>要求を記録し、決めた応答を返して接続を閉じる (Connection: close) だけの HTTP サーバー。</summary>
        sealed class LocalHttpServer : IDisposable
        {
            readonly TcpListener _listener = new(IPAddress.Loopback, 0);
            readonly Func<string, string, (int Status, string? Location, string Body)> _respond;

            public int Port { get; }
            public ConcurrentQueue<string> Requests { get; } = new();

            public LocalHttpServer(Func<string, string, (int Status, string? Location, string Body)> respond)
            {
                _respond = respond;
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptLoopAsync);
            }

            async Task AcceptLoopAsync()
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(); }
                    catch { return; }
                    _ = Task.Run(() => HandleAsync(client));
                }
            }

            async Task HandleAsync(TcpClient client)
            {
                using (client)
                {
                    var stream = client.GetStream();
                    var header = new List<byte>();
                    var one = new byte[1];
                    while (!(4 <= header.Count && header[^4] == '\r' && header[^3] == '\n' && header[^2] == '\r' && header[^1] == '\n'))
                    {
                        if (await stream.ReadAsync(one) == 0) return;
                        header.Add(one[0]);
                    }
                    var lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n");
                    var requestLine = lines[0].Split(' ');
                    var length = lines.Select(e => e.Split(':', 2)).Where(e => e.Length == 2 && e[0].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        .Select(e => int.Parse(e[1].Trim())).FirstOrDefault();
                    var body = new byte[length];
                    for (var read = 0; read < length;)
                    {
                        var n = await stream.ReadAsync(body.AsMemory(read));
                        if (n == 0) return;
                        read += n;
                    }
                    Requests.Enqueue(requestLine[0] + " " + requestLine[1]);

                    var (status, location, text) = _respond(requestLine[0], requestLine[1]);
                    var content = Encoding.UTF8.GetBytes(text);
                    var response = new StringBuilder($"HTTP/1.1 {status} X\r\nContent-Type: application/json\r\nContent-Length: {content.Length}\r\nConnection: close\r\n");
                    if (location != null) response.Append($"Location: {location}\r\n");
                    response.Append("\r\n");
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(response.ToString()));
                    await stream.WriteAsync(content);
                    await stream.FlushAsync();
                }
            }

            public void Stop() => _listener.Stop();

            public void Dispose() => _listener.Stop();
        }

        /// <summary>
        /// 接続を使い回させる (keep-alive) HTTP サーバー。最初の <c>answerCount</c> 件の要求には普通に応答し、その次の要求は本文まで全部読んでから、
        /// 待ち受けを止め、応答を返さずに接続を切る (送った後に切られた状態を作る)。それ以降の接続は拒まれる。
        /// </summary>
        sealed class DropAfterReceiveServer : IDisposable
        {
            readonly TcpListener _listener = new(IPAddress.Loopback, 0);
            readonly int _answerCount;
            int _received;

            public int Port { get; }
            public ConcurrentQueue<string> Requests { get; } = new();
            /// <summary>受け取った要求の行・ヘッダー (名前は小文字)・本文のバイト数。</summary>
            public ConcurrentQueue<(string Request, Dictionary<string, string> Headers, int BodyLength)> Received { get; } = new();
            public int Connections;

            public DropAfterReceiveServer(int answerCount)
            {
                _answerCount = answerCount;
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptLoopAsync);
            }

            async Task AcceptLoopAsync()
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(); }
                    catch { return; }
                    Interlocked.Increment(ref Connections);
                    _ = Task.Run(() => HandleAsync(client));
                }
            }

            async Task HandleAsync(TcpClient client)
            {
                using (client)
                {
                    var stream = client.GetStream();
                    while (true)
                    {
                        var received = await ReadRequestAsync(stream);
                        if (received == null) return;
                        var request = received.Value.Request;
                        Requests.Enqueue(request);
                        Received.Enqueue(received.Value);
                        if (_answerCount < Interlocked.Increment(ref _received))
                        {
                            //受け取り終えてから切る。送り直しの接続は拒まれるように、先に待ち受けを止める
                            _listener.Stop();
                            return;
                        }
                        var (status, _, text) = Answer(request.Split(' ')[0], request.Split(' ')[1]);
                        var content = Encoding.UTF8.GetBytes(text);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Type: application/json\r\nContent-Length: {content.Length}\r\n\r\n"));
                        await stream.WriteAsync(content);
                        await stream.FlushAsync();
                    }
                }
            }

            static async Task<(string Request, Dictionary<string, string> Headers, int BodyLength)?> ReadRequestAsync(NetworkStream stream)
            {
                var header = new List<byte>();
                var one = new byte[1];
                while (!(4 <= header.Count && header[^4] == '\r' && header[^3] == '\n' && header[^2] == '\r' && header[^1] == '\n'))
                {
                    if (await stream.ReadAsync(one) == 0) return null;
                    header.Add(one[0]);
                }
                var lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n");
                var headers = lines.Skip(1).Select(e => e.Split(':', 2)).Where(e => e.Length == 2)
                    .GroupBy(e => e[0].Trim().ToLowerInvariant()).ToDictionary(e => e.Key, e => e.First()[1].Trim());
                //chunked は受けない (このテストで送られる要求は Content-Length か本文なし)
                if (headers.ContainsKey("transfer-encoding")) throw new InvalidOperationException("chunked request");
                var length = headers.TryGetValue("content-length", out var value) ? int.Parse(value) : 0;
                var body = new byte[length];
                for (var read = 0; read < length;)
                {
                    var n = await stream.ReadAsync(body.AsMemory(read));
                    if (n == 0) return null;
                    read += n;
                }
                var parts = lines[0].Split(' ');
                return (parts[0] + " " + parts[1], headers, length);
            }

            public void Dispose() => _listener.Stop();
        }

        static (int, string?, string) Answer(string method, string path)
        {
            if (path.EndsWith("/auth/oauth2/v1/token")) return (200, null, """{"access_token":"token-1","expires_in":3600}""");
            if (path.Contains("/query/v1/suiteql")) return (200, null, """{"items":[],"hasMore":false}""");
            return (204, null, string.Empty);
        }

        static int GetUnusedPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        //既定の送信 (handler なし) で作る。待ち時間は入れない
        static NetSuiteConnection Create(int port)
        {
            var connection = new NetSuiteConnection(TestConnections.CreateSettings(e => { e.ServiceUrl = $"http://127.0.0.1:{port}"; e.TimeoutSeconds = 30; }));
            connection.Delay = _ => Task.CompletedTask;
            return connection;
        }

        static Task<NetSuiteConnection.SuiteQlPage> QueryAsync(NetSuiteConnection connection)
            => connection.QuerySuiteQlAsync("select id from customer", new List<string>(), 10, 0);

        static Task WriteAsync(NetSuiteConnection connection, string method) => method switch
        {
            "POST" => connection.CreateRecordAsync("customer", Encoding.UTF8.GetBytes("""{"companyName":"A"}""")),
            "PATCH" => connection.UpdateRecordAsync("customer", "5", Encoding.UTF8.GetBytes("""{"companyName":"B"}""")),
            "ATTACH" => connection.AttachFileAsync("salesorder", "5", "77"),
            "DETACH" => connection.DetachFileAsync("salesorder", "5", "77"),
            _ => connection.DeleteRecordAsync("customer", "5"),
        };

        [Test]
        public void 待ち受けていない宛先への書き込みはトークンの段階で止まり何も送っていないのでServiceUnavailable([Values("POST", "DELETE")] string method)
        {
            //トークンを取る段階でつながらない (本文の無い書き込みでも、書き込みの要求はまだ送っていない)
            var ex = Assert.ThrowsAsync<NetSuiteException>(() => WriteAsync(Create(GetUnusedPort()), method));
            Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.ServiceUnavailable));
            Assert.That(ex.Message, Does.Contain("nothing was sent"));
            Assert.That(ex.InnerException, Is.InstanceOf<HttpRequestException>());
        }

        [Test]
        public async Task トークンを取った後につながらなくなった本文のある書き込みは何も送っていないのでServiceUnavailable([Values("POST", "PATCH", "ATTACH", "DETACH")] string method)
        {
            using var server = new LocalHttpServer(Answer);
            var connection = Create(server.Port);
            //トークンを取っておく
            await QueryAsync(connection);
            server.Stop();

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => WriteAsync(connection, method));
            Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.ServiceUnavailable));
            Assert.That(ex.Message, Is.EqualTo("Could not connect to NetSuite, so nothing was sent."));
            Assert.That(((HttpRequestException)ex.InnerException!).HttpRequestError, Is.EqualTo(HttpRequestError.ConnectionError));
            Assert.That(server.Requests.Count(e => e.Contains("/record/v1/")), Is.Zero);
        }

        [Test]
        public async Task トークンを取った後につながらなくなった本文の無い書き込みは結果不明()
        {
            using var server = new LocalHttpServer(Answer);
            var connection = Create(server.Port);
            await QueryAsync(connection);
            server.Stop();

            //接続の失敗でも、本文の無い要求は .NET の自動の送り直しの失敗と見分けられないので「送られていない」とは言わない
            var ex = Assert.ThrowsAsync<NetSuiteException>(() => WriteAsync(connection, "DELETE"));
            Assert.That(ex!.Kind, Is.EqualTo(NetSuiteErrorKind.WriteResultUnknown));
            Assert.That(ex.Message, Does.Not.Contain("nothing was sent"));
            Assert.That(((HttpRequestException)ex.InnerException!).HttpRequestError, Is.EqualTo(HttpRequestError.ConnectionError));
            Assert.That(server.Requests.Count(e => e.Contains("/record/v1/")), Is.Zero);
        }

        // ---------------------------------------------------------------- 前提: 送った後に切られたときの .NET の送り直し
        //「nothing was sent」と言い切るのは、本文のある要求なら .NET (SocketsHttpHandler) が送った後の切断を自動で送り直さず、
        //つながる前の失敗の分類 (ConnectionError など) が送り直しの接続から来ることが無いから。本文の無い要求は送り直されるので結果不明にしている

        [Test]
        public async Task 前提_本文のある書き込みは送った後に切られても送り直されず結果不明([Values("POST", "PATCH", "ATTACH", "DETACH")] string method)
        {
            //トークンと最初の読み出しには応答し、同じ接続で来た書き込みは受け取ってから切る
            using var server = new DropAfterReceiveServer(answerCount: 2);
            var connection = Create(server.Port);
            await QueryAsync(connection);

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => WriteAsync(connection, method));
            var inner = ex!.InnerException as HttpRequestException;
            TestContext.Out.WriteLine($"{method}: Kind={ex.Kind} Inner={ex.InnerException?.GetType().Name} HttpRequestError={inner?.HttpRequestError} Requests=[{string.Join(", ", server.Requests)}] Connections={server.Connections}");
            Assert.That(ex.Kind, Is.EqualTo(NetSuiteErrorKind.WriteResultUnknown));
            Assert.That(ex.Message, Does.Not.Contain("nothing was sent"));
            //切断は「つながる前の失敗」の分類では上がってこない (観測では ResponseEnded)
            Assert.That(inner, Is.Not.Null);
            Assert.That(inner!.HttpRequestError, Is.Not.AnyOf(HttpRequestError.NameResolutionError, HttpRequestError.ConnectionError, HttpRequestError.SecureConnectionError, HttpRequestError.ProxyTunnelError));
            //書き込みは 1 回だけ届いた (送り直されていない)。接続も最初の 1 本だけ
            Assert.That(server.Requests.Count(e => e.Contains("/record/v1/")), Is.EqualTo(1));
            Assert.That(server.Connections, Is.EqualTo(1));
        }

        [Test]
        public async Task 前提_本文の無い書き込みは送った後に切られると送り直されることがあるので結果不明()
        {
            using var server = new DropAfterReceiveServer(answerCount: 2);
            var connection = Create(server.Port);
            await QueryAsync(connection);

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => WriteAsync(connection, "DELETE"));
            var inner = ex!.InnerException as HttpRequestException;
            TestContext.Out.WriteLine($"DELETE: Kind={ex.Kind} Inner={ex.InnerException?.GetType().Name} HttpRequestError={inner?.HttpRequestError} Requests=[{string.Join(", ", server.Requests)}] Connections={server.Connections}");
            //DELETE は届いて切られた後、.NET が自動で送り直そうとして新しい接続を拒まれる。上がってくるのは「つながる前の失敗」の分類
            Assert.That(server.Requests.Count(e => e.StartsWith("DELETE ")), Is.EqualTo(1));
            Assert.That(inner, Is.Not.Null);
            Assert.That(inner!.HttpRequestError, Is.EqualTo(HttpRequestError.ConnectionError));
            //それでも「送られていない」とは言わない
            Assert.That(ex.Kind, Is.EqualTo(NetSuiteErrorKind.WriteResultUnknown));
            Assert.That(ex.Message, Does.Not.Contain("nothing was sent"));
        }

        [Test]
        public async Task 添付の付け外しのPOSTは長さ0の本文を付けて送る([Values("ATTACH", "DETACH")] string method)
        {
            //全部に応答する
            using var server = new DropAfterReceiveServer(answerCount: int.MaxValue);
            var connection = Create(server.Port);
            await WriteAsync(connection, method);

            var write = server.Received.Single(e => e.Request.Contains("/record/v1/"));
            TestContext.Out.WriteLine($"{write.Request} {string.Join(" ", write.Headers.Select(e => e.Key + "=" + e.Value))} body={write.BodyLength}");
            Assert.That(write.Request, Does.StartWith("POST ").And.EndWith(method == "ATTACH" ? "/salesorder/5/!attach/file/77" : "/salesorder/5/!detach/file/77"));
            Assert.That(write.Headers.GetValueOrDefault("content-length"), Is.EqualTo("0"));
            Assert.That(write.Headers.ContainsKey("content-type"), Is.False);
            Assert.That(write.Headers.ContainsKey("transfer-encoding"), Is.False);
            Assert.That(write.BodyLength, Is.Zero);
        }

        [Test]
        public void リダイレクトには既定の送信でも従わない(
            [Values(301, 302, 307)] int status,
            [Values("READ", "POST", "PATCH", "DELETE")] string method)
        {
            using var server = new LocalHttpServer((m, path) =>
            {
                if (path.StartsWith("/elsewhere")) return (200, null, """{"items":[],"hasMore":false}""");
                if (path.EndsWith("/auth/oauth2/v1/token")) return Answer(m, path);
                return (status, "/elsewhere" + path, string.Empty);
            });
            var connection = Create(server.Port);

            var ex = Assert.ThrowsAsync<NetSuiteException>(() => method == "READ" ? QueryAsync(connection) : WriteAsync(connection, method));
            //読み出しは InvalidRequest、書き込みは処理されたか分からないので結果不明
            Assert.That(ex!.Kind, Is.EqualTo(method == "READ" ? NetSuiteErrorKind.InvalidRequest : NetSuiteErrorKind.WriteResultUnknown));
            Assert.That(ex.Message, Does.Contain($"redirect (HTTP {status})"));
            Assert.That(server.Requests.Count(e => e.Contains("/elsewhere")), Is.Zero);
            Assert.That(server.Requests.Count(e => !e.Contains("/auth/oauth2/v1/token")), Is.EqualTo(1));
        }
    }
}
