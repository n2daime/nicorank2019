using nicorankLib.Util;
using System;
using System.Collections.Generic;
using System.Threading;

namespace nicorankLib.SnapShot
{
    public class SnapShotAnalyze
    {
        /// <summary>1回のAPI取得件数（公式上限）。</summary>
        private const int PageSize = 100;

        /// <summary>
        /// 1ページあたりの最大試行回数。通信エラーは InternetUtil が最大20回再試行するため、
        /// ここでは HTTP 200 + meta.status 非200（429/503等）の本文エラーだけを対象にする。
        /// 429の待機は InternetUtil.GetTooManyRequestsDelay と同じ値を使う（Issue #57）。
        /// </summary>
        private const int MaxPageAttempts = 3;

        /// <summary>件数取得の最大試行回数。ページ取得と同じく本文エラーだけを対象にする。</summary>
        private const int MaxCountAttempts = 3;

        /// <summary>
        /// 進捗ログの間隔（ページ数）。直列化で取得時間が長くなるため、
        /// 期間ごとの1行だけだと停止して見える。1回のAnalyzeRankは5万件（500ページ）上限なので、
        /// 100ページ（約1万件）ごとに出す。
        /// </summary>
        private const int ProgressLogPageInterval = 100;

        private DateTime startDate;
        private DateTime endDate;

        /// <summary>
        /// 期間指定のリクエストURLを生成する（Issue #19。string.Format 直書きの代替）
        /// </summary>
        private string CreateRequestUrl(int limit, long offset, bool flgLimit1000)
        {
            return SnapShotRequest.CreateRange(startDate, endDate, limit, offset, flgLimit1000).ToUrl();
        }

        /// <summary>
        /// HTTP取得。単体テストで差し替えるための入口（TagRankAnalyze と同型）。
        /// </summary>
        protected virtual bool DownloadText(string url, out string text, out TxtDownloadStatus status)
        {
            return InternetUtil.TxtDownLoad(url, out text, out status);
        }

        /// <summary>
        /// 再試行前の待機。単体テストで実時間待ちを避けるため差し替え可能にする。
        /// </summary>
        protected virtual void SleepBeforeRetry(TimeSpan delay)
        {
            if (delay > TimeSpan.Zero)
            {
                Thread.Sleep(delay);
            }
        }

        /// <summary>
        /// ランキング情報を取得する。
        /// 公式ガイドの「リクエストは並列にせず、前の応答を受け取ってから次を送る」に従い、
        /// ページ取得は offset 昇順の直列ループにする（Issue #57）。
        /// </summary>
        public bool AnalyzeRank(DateTime dateTime, ref TimeSpan addDate, ref List<SnapShotJson> dataList, bool flgLimit1000)
        {
            startDate = dateTime.Date;

            SnapShotJson countInfo = null;
            while (true)
            {
                endDate = dateTime.Date.Add(addDate);

                // 件数取得（5万件を超える期間は1日ずつ狭める）
                string countUrl = CreateRequestUrl(0, 0, flgLimit1000);
                if (!TryGetCount(countUrl, flgLimit1000, out countInfo))
                {
                    return false;
                }

                if (countInfo.Meta.TotalCount >= 50000 && addDate > TimeSpan.FromDays(1))
                {
                    // 10万件を超えたらアウト。自主規制で5万制限
                    addDate = addDate.Add(TimeSpan.FromDays(-1));
                    continue;
                }
                break;
            }

            long totalCount = countInfo.Meta.TotalCount;
            StatusLog.WriteLine($"{dateTime.ToShortDateString()} ～{dateTime.Add(addDate).ToShortDateString()} 投稿動画のデータ {totalCount} 件を取得しています...");

            if (totalCount <= 0)
            {
                return true;
            }

            long totalPages = (totalCount + PageSize - 1) / PageSize;
            int pageCount = 0;
            for (long offset = 0; offset < totalCount; offset += PageSize)
            {
                if (!TryGetPage(offset, flgLimit1000, out SnapShotJson page))
                {
                    ErrLog.GetInstance().Write($"スナップショットページ取得に失敗しました（期間={startDate:yyyy/MM/dd}～{endDate:yyyy/MM/dd} offset={offset} 1000再生制限あり={flgLimit1000}）。取得済みのDBは不完全です。再実行してください。");
                    return false;
                }

                dataList.Add(page);
                pageCount++;

                if (pageCount % ProgressLogPageInterval == 0 && pageCount < totalPages)
                {
                    long fetched = Math.Min(offset + PageSize, totalCount);
                    StatusLog.WriteLine($"{startDate:yyyy/MM/dd}～{endDate:yyyy/MM/dd} 進捗: {pageCount}/{totalPages} ページ（{fetched}/{totalCount} 件）");
                }
            }
            return true;
        }

        /// <summary>
        /// 件数取得。通信エラーは InternetUtil が再試行済みのため再試行せず、
        /// HTTP 200 + meta.status 非200（429/503等）の本文エラーだけを有界リトライする。
        /// </summary>
        private bool TryGetCount(string url, bool flgLimit1000, out SnapShotJson info)
        {
            info = null;
            TxtDownloadStatus lastStatus = TxtDownloadStatus.Failed;
            for (int attempt = 0; attempt < MaxCountAttempts; attempt++)
            {
                if (!DownloadText(url, out string text, out lastStatus))
                {
                    ErrLog.GetInstance().Write($"スナップショット件数取得のダウンロードに失敗しました（期間={startDate:yyyy/MM/dd}～{endDate:yyyy/MM/dd} 1000再生制限あり={flgLimit1000} status={lastStatus}）{GetTooManyRequestsNote(lastStatus, null)}。");
                    return false;
                }

                if (TryParse(text, out info) && info?.Meta != null && info.Meta.Status == 200)
                {
                    return true;
                }

                // パラメータ不正（400）は再試行しても結果が変わらないため即失敗する
                if (info?.Meta != null && info.Meta.Status == 400)
                {
                    break;
                }

                if (attempt + 1 < MaxCountAttempts)
                {
                    SleepBeforeRetry(InternetUtil.GetTooManyRequestsDelay(attempt));
                }
            }

            string lastMetaStatus = info?.Meta?.Status.ToString() ?? "不明";
            string lastErrorCode = info?.Meta?.ErrorCode ?? "不明";
            ErrLog.GetInstance().Write($"スナップショット件数取得で Status=200 が返りませんでした（期間={startDate:yyyy/MM/dd}～{endDate:yyyy/MM/dd} 1000再生制限あり={flgLimit1000} 最終Status={lastMetaStatus} errorCode={lastErrorCode} 通信Status={lastStatus}）{GetTooManyRequestsNote(lastStatus, info)}。");
            return false;
        }

        /// <summary>
        /// 1ページ取得。通信エラーは InternetUtil が再試行済みのため再試行せず、
        /// HTTP 200 + meta.status 非200（429/503等）の本文エラーだけを有界リトライする。
        /// </summary>
        private bool TryGetPage(long offset, bool flgLimit1000, out SnapShotJson page)
        {
            page = null;
            string url = CreateRequestUrl(PageSize, offset, flgLimit1000);
            TxtDownloadStatus lastStatus = TxtDownloadStatus.Failed;
            for (int attempt = 0; attempt < MaxPageAttempts; attempt++)
            {
                if (!DownloadText(url, out string text, out lastStatus))
                {
                    ErrLog.GetInstance().Write($"スナップショットページ取得のダウンロードに失敗しました（期間={startDate:yyyy/MM/dd}～{endDate:yyyy/MM/dd} offset={offset} 1000再生制限あり={flgLimit1000} status={lastStatus}）{GetTooManyRequestsNote(lastStatus, null)}。");
                    return false;
                }

                // カウンタが null の場合は long 直結のデシリアライズが失敗するため 0 に置換する（Issue #19）
                text = text.Replace(":null", ":0");
                if (TryParse(text, out page) && page?.Meta != null && page.Meta.Status == 200)
                {
                    return true;
                }

                // パラメータ不正（400）は再試行しても結果が変わらないため即失敗する
                if (page?.Meta != null && page.Meta.Status == 400)
                {
                    break;
                }

                if (attempt + 1 < MaxPageAttempts)
                {
                    SleepBeforeRetry(InternetUtil.GetTooManyRequestsDelay(attempt));
                }
            }

            string lastMetaStatus = page?.Meta?.Status.ToString() ?? "不明";
            string lastErrorCode = page?.Meta?.ErrorCode ?? "不明";
            ErrLog.GetInstance().Write($"スナップショットページ取得で Status=200 が返りませんでした（期間={startDate:yyyy/MM/dd}～{endDate:yyyy/MM/dd} offset={offset} 1000再生制限あり={flgLimit1000} 最終Status={lastMetaStatus} errorCode={lastErrorCode} 通信Status={lastStatus}）{GetTooManyRequestsNote(lastStatus, page)}。");
            return false;
        }

        /// <summary>
        /// 429（HTTP/本文）のときだけ、運用者が原因を即断できる注記を返す。
        /// status の列挙名だけでは「通信断」と区別しにくいため（Issue #57）。
        /// リトライ可否の判定は meta.status 非200で行い、errorCode はこの注記の補助に使う。
        /// </summary>
        private static string GetTooManyRequestsNote(TxtDownloadStatus status, SnapShotJson info)
        {
            if (status == TxtDownloadStatus.TooManyRequests
                || info?.Meta?.Status == 429
                || info?.Meta?.ErrorCode == "TOO_MANY_REQUESTS")
            {
                return $"（{InternetUtil.TooManyRequestsDescription}）";
            }
            return "";
        }

        private static bool TryParse(string text, out SnapShotJson info)
        {
            try
            {
                info = SnapShotJson.FromJson(text);
                return info != null;
            }
            catch (Exception ex)
            {
                ErrLog.GetInstance().Write(ex);
                info = null;
                return false;
            }
        }
    }
}
