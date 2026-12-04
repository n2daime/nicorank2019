using System;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.Util;

namespace UnitTest.nicorankLib.Util
{
    /// <summary>
    /// Issue #57: HTTP 429（同時リクエスト数超過）を検知し、Retry-After を尊重して
    /// 有界リトライしたうえで、最終的に TooManyRequests を返せること。
    /// 実HTTPサーバの代わりにローカルのTCPリスナーを使い、接続回数で再試行を判定する。
    /// </summary>
    [TestClass]
    public class UnitTestInternetUtilTooManyRequests
    {
        private const string TooManyRequestsResponse =
            "HTTP/1.1 429 Too Many Requests\r\nContent-Type: application/json\r\nRetry-After: 0\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        private const string OkResponse =
            "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok";

        private static void ServeResponses(TcpListener listener, Func<int, string> responseFactory, Action onConnection)
        {
            int connectionIndex = 0;
            while (true)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch
                {
                    // listener.Stop() で Accept が例外になる。サーバ終了の合図
                    break;
                }

                int index = Interlocked.Increment(ref connectionIndex) - 1;
                onConnection();
                using (client)
                using (var stream = client.GetStream())
                {
                    try
                    {
                        var buffer = new byte[1024];
                        stream.Read(buffer, 0, buffer.Length);
                    }
                    catch
                    {
                        // リクエスト読み取りの失敗は無視して応答を返す
                    }

                    var bytes = Encoding.ASCII.GetBytes(responseFactory(index));
                    try
                    {
                        stream.Write(bytes, 0, bytes.Length);
                    }
                    catch
                    {
                        // 切断済みなら無視
                    }
                }
            }
        }

        private static TcpListener StartServer(Func<int, string> responseFactory, out int port, out Func<int> connectionCount)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;

            int count = 0;
            Task.Run(() => ServeResponses(listener, responseFactory, () => Interlocked.Increment(ref count)));
            connectionCount = () => Volatile.Read(ref count);
            return listener;
        }

        [TestMethod]
        public void TxtDownLoad_429ThenSuccess_RetriesAndReturnsSuccess()
        {
            var listener = StartServer(
                index => index == 0 ? TooManyRequestsResponse : OkResponse,
                out int port,
                out Func<int> connectionCount);
            try
            {
                bool ok = InternetUtil.TxtDownLoad(
                    $"http://127.0.0.1:{port}/search",
                    out string text,
                    out TxtDownloadStatus status,
                    maxAttempts: 2);

                Assert.IsTrue(ok);
                Assert.AreEqual("ok", text);
                Assert.AreEqual(TxtDownloadStatus.Success, status);
                // 1回目429 → 2回目200 の2接続で成功すること
                Assert.AreEqual(2, connectionCount());
            }
            finally
            {
                listener.Stop();
            }
        }

        [TestMethod]
        public void TxtDownLoad_429WithHttpDateRetryAfter_RetriesAndReturnsSuccess()
        {
            string retryAfter = DateTimeOffset.UtcNow.AddSeconds(1).ToString("R", CultureInfo.InvariantCulture);
            string tooManyRequestsWithDate =
                "HTTP/1.1 429 Too Many Requests\r\nContent-Type: application/json\r\n" +
                "Retry-After: " + retryAfter + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            var listener = StartServer(
                index => index == 0 ? tooManyRequestsWithDate : OkResponse,
                out int port,
                out Func<int> connectionCount);
            try
            {
                var stopwatch = Stopwatch.StartNew();
                bool ok = InternetUtil.TxtDownLoad(
                    $"http://127.0.0.1:{port}/search",
                    out string text,
                    out TxtDownloadStatus status,
                    maxAttempts: 2);
                stopwatch.Stop();

                Assert.IsTrue(ok);
                Assert.AreEqual("ok", text);
                Assert.AreEqual(TxtDownloadStatus.Success, status);
                Assert.AreEqual(2, connectionCount());
                // HTTP-dateがパースできていれば約1秒で再試行する。パース失敗で指数バックオフ
                // （初回5秒）に落ちた場合は4秒を超えるため、HTTP-date分岐が動いたことを判別できる。
                Assert.IsTrue(stopwatch.Elapsed < TimeSpan.FromSeconds(4), $"HTTP-dateのRetry-Afterが使われず指数バックオフに落ちた可能性: {stopwatch.Elapsed}");
            }
            finally
            {
                listener.Stop();
            }
        }

        [TestMethod]
        public void TxtDownLoad_429Persistent_StopsAtMaxAttemptsAndReturnsTooManyRequests()
        {
            var listener = StartServer(
                _ => TooManyRequestsResponse,
                out int port,
                out Func<int> connectionCount);
            try
            {
                bool ok = InternetUtil.TxtDownLoad(
                    $"http://127.0.0.1:{port}/search",
                    out _,
                    out TxtDownloadStatus status,
                    maxAttempts: 2);

                Assert.IsFalse(ok);
                Assert.AreEqual(TxtDownloadStatus.TooManyRequests, status);
                // 無限ループせず maxAttempts で打ち切ること
                Assert.AreEqual(2, connectionCount());
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
