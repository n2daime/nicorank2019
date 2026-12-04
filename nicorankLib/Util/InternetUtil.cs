using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace nicorankLib.Util
{
    /// <summary>
    /// テキスト取得の結果区分（Issue #53）。
    /// 「404（データが無い）」と「それ以外の失敗（通信断・5xx等）」を呼び出し側で区別するために使う。
    /// 過去ランキングJSONは 404 を「その日のデータが存在しない」の合図として扱うが、
    /// 通信エラーまで同じ扱いにすると誤ってメンテナンス日を登録してしまうため分ける。
    /// </summary>
    public enum TxtDownloadStatus
    {
        Success,
        NotFound,
        Failed,
        /// <summary>
        /// HTTP 429（同一IPからの同時リクエスト数超過）。待機して再試行したが解消しなかった場合に返す。
        /// 呼び出し側が「通信断」ではなく「APIの利用制限」と切り分けられるようにするため、
        /// Failed とは別の値にしている。
        /// </summary>
        TooManyRequests,
    }

    public class InternetUtil
    {
        private class NicoranWebClient : WebClient
        {
            private readonly int _timeoutMs;

            public NicoranWebClient(int timeoutMs)
            {
                _timeoutMs = timeoutMs;
            }

            protected override WebRequest GetWebRequest(Uri uri)
            {
                WebRequest w = base.GetWebRequest(uri);
                // 応答ヘッダーを受け取るまでの上限。本文の読み込み時間は含まない。
                // 既定は従来と同じ100秒。過去ランキングJSONだけ呼び出し側が5秒を指定する（Issue #53）。
                w.Timeout = _timeoutMs;
                return w;
            }
        }

        /// <summary>
        /// HTTP 429（同時リクエスト数超過）の最大試行回数。
        /// 通常の通信エラーは最大20回リトライするが、429は待機時間が長く、
        /// 永続的な429で取得全体を長時間止めないよう、より小さい上限にする（Issue #57）。
        /// 本番の既定 maxAttempts=20 ではこの5回が先に効く。maxAttempts が5未満の場合は
        /// そちらが先に効く（テストで待ち時間を短縮するため）。
        /// </summary>
        public const int TooManyRequestsMaxAttempts = 5;
        /// <summary>HTTP 429の初回待機秒数。Retry-Afterが無い場合の指数バックオフの起点。</summary>
        public const int TooManyRequestsBaseDelaySeconds = 5;
        /// <summary>
        /// HTTP 429の待機上限秒数。Retry-Afterが巨大でも運用を止めないため60秒で丸める。
        /// </summary>
        public const int TooManyRequestsMaxDelaySeconds = 60;
        /// <summary>
        /// 429時の運用向け説明。ログに status の列挙名（TooManyRequests）だけを出しても
        /// 「通信断」と区別しにくいため、呼び出し側が原因を明示する注記に使う（Issue #57）。
        /// </summary>
        public const string TooManyRequestsDescription = "HTTP 429: 同一IPからの同時リクエスト数超過。時間を空けて再実行してください";


        /// <summary>
        /// インターネット上のテキストを読み込む（従来互換の入口）。
        /// </summary>
        /// <param name="url"></param>
        /// <param name="readText"></param>
        /// <param name="encode"></param>
        /// <returns></returns>
        public static bool TxtDownLoad(string url, out string readText, string encode = "UTF-8")
        {
            TxtDownloadStatus ignored;
            return TxtDownLoad(url, out readText, out ignored, encode);
        }

        /// <summary>
        /// インターネット上のテキストを読み込み、結果区分も返す（Issue #53）。
        /// </summary>
        /// <param name="url"></param>
        /// <param name="readText"></param>
        /// <param name="status">成功・404・その他失敗の区分</param>
        /// <param name="encode"></param>
        /// <param name="retryOnNotFound">
        /// false のとき、HTTP 404 は再試行せず即座に諦める。
        /// 過去ランキングJSONのように「404 = その日のデータが無い」が確定している用途で、
        /// 無駄な20回リトライ（指数バックオフで約6分）を避けるため。
        /// 既定の true は従来動作（スナップショット等の「まだ公開されていない」を待つ用途）を維持する。
        /// </param>
        /// <param name="maxAttempts">最大試行回数。テストで短縮できるように引数化している。</param>
        /// <param name="timeoutMs">
        /// 応答ヘッダーを受け取るまでの上限（ミリ秒）。既定は従来と同じ100秒。
        /// 過去ランキングJSONは静的ファイルなので5秒を指定する（Issue #53）。
        /// スナップショット検索APIは応答に時間がかかることがあるため、既定を短くしない。
        /// </param>
        /// <returns>取得できたか</returns>
        public static bool TxtDownLoad(
            string url,
            out string readText,
            out TxtDownloadStatus status,
            string encode = "UTF-8",
            bool retryOnNotFound = true,
            int maxAttempts = 20,
            int timeoutMs = 100 * 1000)
        {
            readText = "";
            status = TxtDownloadStatus.Failed;
            bool success = false;

            // タイムアウト付きのクライアントを使う。以前はこのクラスが定義されているのに
            // 使われておらず、タイムアウトを指定できなかった（Issue #53）。
            using (var web = new NicoranWebClient(timeoutMs))
            {
                web.Headers.Add("User-Agent", "WeeklyNicoranProgram");



                Func<int, int> calculateDelayMax = (int retryCount) =>
                {
                    // TxtDownLoad メソッド内の該当箇所
                    const int baseMin = 1000; // random.Next の第1引数に合わせる
                    const int capMs = 30_000; // 過度なスリープを防ぐ上限

                    // 2^retryCount * 100 を計算（負やオーバーフローを避ける）
                    double raw = Math.Pow(2.0, Math.Max(0, retryCount)) * 100.0;
                    if (double.IsInfinity(raw) || raw > capMs) raw = capMs;

                    // 必ず baseMin より大きくする（random.Next(min, max) は min < max が必要）
                    int delayMax = (int)Math.Max(raw, baseMin + 1);

                    return delayMax;
                };
                Random random = new Random();

                int attempts = Math.Max(1, maxAttempts);
                int tooManyRequestsCount = 0;
                for (int count = 0; count < attempts; count++)
                {
                    // 前回試行の区分を引き継がない（404 の後に通信エラーで終わった場合に
                    // NotFound のままになると、メンテナンス日と誤認するため）
                    status = TxtDownloadStatus.Failed;
                    try
                    {
                        using (var stream = web.OpenRead(url))
                        {
                            var reader = new StreamReader(stream, Encoding.GetEncoding(encode));
                            readText = reader.ReadToEnd();
                        }
                        success = true;
                        status = TxtDownloadStatus.Success;
                    }
                    catch (WebException ex)
                    {
                        if (ex.Status == WebExceptionStatus.ProtocolError && ex.Response is HttpWebResponse httpResponse)
                        {
                            // ProtocolError の Response は参照するだけでも確実に閉じる。
                            // 閉じないと .NET Framework は接続をプールへ返さず、429が続いたときに
                            // 後続リクエストが空き接続待ちで止まる（Issue #57）。
                            using (httpResponse)
                            {
                                if ((int)httpResponse.StatusCode == 429)
                                {
                                    // 429は「同一IPからの同時リクエスト数超過」。通常の通信エラーとは
                                    // 原因が異なるため、Retry-After を優先し、無ければ5秒から
                                    // 60秒上限の指数バックオフで待つ。429だけは試行上限5回に抑え、
                                    // 永続的な429で取得全体が長時間止まらないようにする。
                                    status = TxtDownloadStatus.TooManyRequests;
                                    tooManyRequestsCount++;
                                    if (tooManyRequestsCount >= TooManyRequestsMaxAttempts)
                                    {
                                        break;
                                    }
                                    TimeSpan delay = GetTooManyRequestsDelay(httpResponse, tooManyRequestsCount - 1);
                                    if (delay > TimeSpan.Zero)
                                    {
                                        Thread.Sleep(delay);
                                    }
                                    continue;
                                }

                                if (httpResponse.StatusCode == HttpStatusCode.NotFound)
                                {
                                    status = TxtDownloadStatus.NotFound;
                                    if (!retryOnNotFound)
                                    {
                                        // 404 は「データが無い」の確定。再試行しても結果は変わらない
                                        break;
                                    }
                                }
                                else if (httpResponse.ContentType == "application/xml")
                                {
                                    //真面目にやるのであれば中身をちゃんと解析するべきだが、AccessDeniedと見直して、再試行を抜ける
                                    break;
                                }
                            }
                        }
                        // リトライ時は指数バックオフで待つ。進捗の直接Console出力は行わない（表示は呼び出し側のStatusLogに任せる。Issue #43）。
                        if (count + 1 >= attempts)
                        {
                            // 最後の試行の後に待っても無駄なので、待たずに抜ける
                            break;
                        }
                        Thread.Sleep(random.Next(1000, calculateDelayMax(count)));
                        continue;
                    }
                    catch (System.IO.IOException)
                    {
                        if (count + 1 >= attempts)
                        {
                            break;
                        }
                        Thread.Sleep(random.Next(1000, calculateDelayMax(count)));
                        continue;
                    }
                    catch (Exception)
                    {
                        if (count + 1 >= attempts)
                        {
                            break;
                        }
                        Thread.Sleep(random.Next(1000, calculateDelayMax(count)));
                        continue;
                    }
                    break;
                }
            }

            // success フラグで判定する。以前は stream の非nullで判定していたため、
            // 読み込み途中で例外が出た場合に成功扱いになる可能性があった（Issue #53）。
            if (!success)
            {
                if (status != TxtDownloadStatus.NotFound && status != TxtDownloadStatus.TooManyRequests)
                {
                    status = TxtDownloadStatus.Failed;
                }
                return false;
            }
            return true;
        }

        /// <summary>
        /// 429時の待機時間を返す。Retry-After が秒数・HTTP-date のどちらでも受け付け、
        /// 上限60秒に丸める。ヘッダーが無い・不正な場合は指数バックオフ（5秒起点）にする。
        /// </summary>
        private static TimeSpan GetTooManyRequestsDelay(HttpWebResponse response, int retryIndex)
        {
            string retryAfter = response.Headers["Retry-After"];
            if (!string.IsNullOrWhiteSpace(retryAfter))
            {
                if (int.TryParse(retryAfter, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds))
                {
                    return TimeSpan.FromSeconds(ClampTooManyRequestsSeconds(seconds));
                }
                if (DateTimeOffset.TryParse(retryAfter, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset retryAt))
                {
                    double waitSeconds = (retryAt - DateTimeOffset.UtcNow).TotalSeconds;
                    return TimeSpan.FromSeconds(ClampTooManyRequestsSeconds(waitSeconds));
                }
            }
            return GetTooManyRequestsDelay(retryIndex);
        }

        /// <summary>
        /// 429時の指数バックオフ（5秒、10秒、20秒、40秒、60秒…）。
        /// HTTP 429 と HTTP 200＋meta.status=429 の両方で同じ値を使い、
        /// HTTP層と本文層で待機方針がずれないようにする（Issue #57）。
        /// </summary>
        public static TimeSpan GetTooManyRequestsDelay(int retryIndex)
        {
            double seconds = TooManyRequestsBaseDelaySeconds * Math.Pow(2, Math.Max(0, retryIndex));
            return TimeSpan.FromSeconds(Math.Min(seconds, TooManyRequestsMaxDelaySeconds));
        }

        private static double ClampTooManyRequestsSeconds(double seconds)
        {
            if (seconds < 0)
            {
                return 0;
            }
            return Math.Min(seconds, TooManyRequestsMaxDelaySeconds);
        }
        /// <summary>
        /// インターネット上のファイルを保存する
        /// </summary>
        /// <param name="url"></param>
        /// <param name="readText"></param>
        /// <param name="encode"></param>
        /// <returns></returns>
        public static bool FileDownLoad(string url, string fileName)
        {
            Stream stream = null;
            using (var web = new WebClient())
            {
                web.Headers.Add("User-Agent", "WeeklyNicoranProgram");
                for (int count = 0; count < 20; count++)
                {
                    try
                    {
                        using (stream = web.OpenRead(url))
                        {
                            using (var file = new FileStream(fileName, FileMode.OpenOrCreate, FileAccess.Write))
                            {
                                int read;
                                byte[] buffer = new byte[1024];
                                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    file.Write(buffer, 0, read);
                                }
                            }
                        }
                    }
                    catch (WebException ex)
                    {
                        if (ex.Status == WebExceptionStatus.ProtocolError && ex.Response.ContentType == "application/xml")
                        {
                            //真面目にやるのであれば中身をちゃんと解析するべきだが、AccessDeniedと見直して、再試行を抜ける
                            break;
                        }

                        switch (ex.Status)
                        {
                            case WebExceptionStatus.ProtocolError:
                            case WebExceptionStatus.Timeout:

                                Thread.Sleep(1000);
                                continue;
                        }
                    }
                    catch (System.IO.IOException)
                    {
                        Thread.Sleep(1000);
                        continue;
                    }
                    break;
                }
            }
            if (stream == null)
            {
                return false;
            }
            return true;
        }

    }
}
