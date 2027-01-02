using nicorankLib.Analyze.model;
using nicorankLib.SnapShot;
using nicorankLib.Util;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace nicorankLib.Analyze.Input
{
    /// <summary>
    /// タグ検索集計用の入力。スナップショット検索API v2 へのライブ検索で動画IDリストを生成し、
    /// SPモードの動画IDリスト相当の Ranking 列表にする（差分計算は SnapShotSabunReader が行う）。
    /// </summary>
    public class TagRankAnalyze : InputBase
    {
        /// <summary>検索結果の自主規制上限。これを超えたら集計しない</summary>
        public const long MaxTotalCount = 50000;
        /// <summary>1回の取得件数（API上限）</summary>
        protected const int PageSize = 100;
        /// <summary>
        /// 1リクエストあたりの最大試行回数。通信エラーは InternetUtil が最大20回再試行するため、
        /// ここでは HTTP 200 + meta.status 非200（429/503等）の本文エラーだけを対象にする。
        /// 旧実装は外側20回 × 内側20回で最大400リクエストになり、429を悪化させていた（Issue #57）。
        /// </summary>
        protected const int MaxRetryCount = 3;
        /// <summary>進捗ログの間隔（ページ数）。最大500ページなので100ページごとに出す。</summary>
        private const int ProgressLogPageInterval = 100;

        public DateTime AnalyzeTime { get; protected set; }
        public TagSearchQuery Query { get; protected set; }
        /// <summary>
        /// ライブ検索で得た動画ごとの最新カウンタ（ID→4数値）。
        /// AnalyzeRankの成功時に更新される。後段のLive系Readerが集計値の材料にする。
        /// なぜInput側で保持するか: RankingAnalyzeはInput→Optionの順に実行されるため、
        /// Option実行時点ではInputの取得結果が確定している。工場作成時点では未取得のため共有参照で渡す。
        /// </summary>
        public IDictionary<string, SnapShotJson.SnapShotJsonData> LiveCounters { get; } = new Dictionary<string, SnapShotJson.SnapShotJsonData>();

        public TagRankAnalyze(DateTime analyzeTime, TagSearchQuery query)
        {
            AnalyzeTime = analyzeTime;
            Query = query;
        }

        public override bool AnalyzeRank(out List<Ranking> rakingList)
        {
            rakingList = new List<Ranking>();

            if (Query == null)
            {
                StatusLog.WriteLine("検索条件が設定されていません");
                return false;
            }
            if (!TagConditionParser.TryParse(Query.TagCondition, out string jsonFilter, out string error))
            {
                StatusLog.WriteLine(error);
                return false;
            }
            // NG動画リストは検索前に読み込む。読み込めないまま検索を進めると、除外されない結果を
            // 正常な集計結果として出力してしまうため、ここで失敗として集計を中断する（Issue #61）。
            HashSet<string> ngIds = null;
            if (!string.IsNullOrWhiteSpace(Query.NgListPath))
            {
                if (!NgMovieList.TryLoad(Query.NgListPath, out ngIds, out string ngError))
                {
                    StatusLog.WriteLine(ngError);
                    return false;
                }
                StatusLog.WriteLine($"NG動画リスト: {ngIds.Count} 件を読み込みました");
            }
            if (!GetTotalCount(jsonFilter, out long totalCount))
            {
                return false;
            }
            StatusLog.WriteLine($"タグ検索のヒット件数: {totalCount} 件");
            if (totalCount > MaxTotalCount)
            {
                StatusLog.WriteLine($"検索結果が多すぎます。({totalCount}件) {MaxTotalCount}件以下になるように条件を追加して下さい");
                return false;
            }
            var liveData = CollectContentData(jsonFilter, totalCount);
            if (liveData == null)
            {
                return false;
            }
            // 後段のLive系Readerが累積値として使うため、IDと対になる4数値を保持する（従来はIDのみ利用で捨てていた）
            LiveCounters.Clear();
            int ngExcludedCount = 0;
            foreach (var data in liveData)
            {
                // NG動画は rankingList にも LiveCounters にも入れない（Live系Readerが集計値に使うため）。
                // 件数上限の判定はAPIヒット件数（除外前）で行っているので、ここでは件数を取り直さない。
                if (ngIds != null && ngIds.Contains(data.ID))
                {
                    ngExcludedCount++;
                    continue;
                }
                LiveCounters[data.ID] = data;
                var wRank = new Ranking();
                wRank.ID = data.ID;
                rakingList.Add(wRank);
            }
            if (ngIds != null)
            {
                StatusLog.WriteLine($"NG動画リストにより {ngExcludedCount} 件を除外しました（集計対象: {rakingList.Count} 件）");
            }
            return true;
        }

        /// <summary>
        /// 検索のヒット件数を取得する（UI の件数確認用）
        /// </summary>
        public bool GetTotalCount(out long totalCount)
        {
            totalCount = 0;
            if (Query == null)
            {
                StatusLog.WriteLine("検索条件が設定されていません");
                return false;
            }
            if (!TagConditionParser.TryParse(Query.TagCondition, out string jsonFilter, out string parseError))
            {
                StatusLog.WriteLine(parseError);
                return false;
            }
            return GetTotalCount(jsonFilter, out totalCount);
        }

        /// <summary>
        /// 検索のヒット件数を取得する。
        /// 通信エラーは InternetUtil が最大20回再試行済みのため、ここでは繰り返さない。
        /// HTTP 200 + meta.status 非200（429/503等）の本文エラーだけを有界リトライする（Issue #57）。
        /// </summary>
        protected bool GetTotalCount(string jsonFilter, out long totalCount)
        {
            totalCount = 0;
            string url = CreateRequestUrl(jsonFilter, 0, 0);
            TxtDownloadStatus lastStatus = TxtDownloadStatus.Failed;
            SnapShotJson info = null;
            for (int retry = 0; retry < MaxRetryCount; retry++)
            {
                if (!DownloadText(url, out string jsonText, out lastStatus))
                {
                    StatusLog.WriteLine($"タグ検索の件数取得に失敗しました（通信Status={lastStatus}）{GetTooManyRequestsNote(lastStatus, null)}");
                    return false;
                }

                info = ParseResponse(jsonText);
                if (info?.Meta == null)
                {
                    // 応答の欠落・破損は再試行で直る可能性があるため、有界リトライする
                }
                else if (info.Meta.Status == 200)
                {
                    totalCount = info.Meta.TotalCount;
                    return true;
                }
                else if (info.Meta.Status == 400)
                {
                    // パラメータ不正は再試行しても結果が変わらない
                    break;
                }

                if (retry + 1 < MaxRetryCount)
                {
                    SleepBeforeRetry(InternetUtil.GetTooManyRequestsDelay(retry));
                }
            }
            StatusLog.WriteLine($"タグ検索の件数取得に失敗しました（通信Status={lastStatus} metaStatus={info?.Meta?.Status} errorCode={info?.Meta?.ErrorCode}）{GetTooManyRequestsNote(lastStatus, info)}");
            return false;
        }

        /// <summary>
        /// 全ページを取得して動画データ列（ID重複除去・ID順）を生成する。
        /// 公式ガイドの「リクエストは並列にせず、前の応答を受け取ってから次を送る」に従い、
        /// offset 昇順の直列取得にする（Issue #57）。
        /// </summary>
        protected List<SnapShotJson.SnapShotJsonData> CollectContentData(string jsonFilter, long totalCount)
        {
            var dataMap = new Dictionary<string, SnapShotJson.SnapShotJsonData>();
            long totalPages = (totalCount + PageSize - 1) / PageSize;
            int pageCount = 0;
            for (long offset = 0; offset < totalCount; offset += PageSize)
            {
                string url = CreateRequestUrl(jsonFilter, PageSize, offset);
                if (!TryGetPage(url, offset, out SnapShotJson info))
                {
                    StatusLog.WriteLine("タグ検索の取得に失敗しました");
                    return null;
                }

                if (info.Data != null)
                {
                    foreach (var data in info.Data)
                    {
                        // 重複は先勝ち。直列取得のため offset 昇順で最初に現れた値を残す
                        if (!string.IsNullOrEmpty(data.ID) && !dataMap.ContainsKey(data.ID))
                        {
                            dataMap.Add(data.ID, data);
                        }
                    }
                }

                pageCount++;
                if (pageCount % ProgressLogPageInterval == 0 && pageCount < totalPages)
                {
                    StatusLog.WriteLine($"タグ検索の取得進捗: {pageCount}/{totalPages} ページ");
                }
            }
            return dataMap.Values.OrderBy(data => data.ID, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// 1ページ取得。通信エラーは InternetUtil が再試行済みのため繰り返さず、
        /// HTTP 200 + meta.status 非200（429/503等）の本文エラーだけを有界リトライする。
        /// </summary>
        private bool TryGetPage(string url, long offset, out SnapShotJson info)
        {
            info = null;
            TxtDownloadStatus lastStatus = TxtDownloadStatus.Failed;
            for (int retry = 0; retry < MaxRetryCount; retry++)
            {
                if (!DownloadText(url, out string jsonText, out lastStatus))
                {
                    ErrLog.GetInstance().Write(new Exception($"タグ検索のページ取得に失敗しました offset={offset} 通信Status={lastStatus}{GetTooManyRequestsNote(lastStatus, null)}"));
                    return false;
                }

                info = ParseResponse(jsonText);
                if (info?.Meta != null && info.Meta.Status == 200 && info.Data != null)
                {
                    return true;
                }

                if (info?.Meta != null && info.Meta.Status == 400)
                {
                    break;
                }

                if (retry + 1 < MaxRetryCount)
                {
                    SleepBeforeRetry(InternetUtil.GetTooManyRequestsDelay(retry));
                }
            }
            ErrLog.GetInstance().Write(new Exception($"タグ検索のページ取得で Status=200 が返りませんでした offset={offset} 通信Status={lastStatus} metaStatus={info?.Meta?.Status} errorCode={info?.Meta?.ErrorCode}{GetTooManyRequestsNote(lastStatus, info)}"));
            return false;
        }

        /// <summary>
        /// 429（HTTP/本文）のときだけ、運用者が原因を即断できる注記を返す。
        /// リトライ可否の判定は meta.status 非200で行い、errorCode はこの注記の補助に使う（Issue #57）。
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

        /// <summary>
        /// タグ検索のリクエストURLを生成する
        /// </summary>
        protected string CreateRequestUrl(string jsonFilter, int limit, long offset)
        {
            DateTime gte = Query.UseDateFilter ? Query.StartGte : SnapShotRequest.NeutralStartGte;
            DateTime lt = Query.UseDateFilter ? Query.StartLt : SnapShotRequest.NeutralStartLt;
            return SnapShotRequest.CreateTagSearch(jsonFilter, Query.ViewMin, Query.MylistMin, Query.LikeMin, Query.CommentMin,
                gte, lt, Query.ContentType, limit, offset).ToUrl();
        }

        /// <summary>
        /// HTTP取得（単体テストで差し替える想定）
        /// </summary>
        protected virtual bool DownloadText(string url, out string text, out TxtDownloadStatus status)
        {
            return InternetUtil.TxtDownLoad(url, out text, out status);
        }

        /// <summary>
        /// 再試行前の待機（単体テストで実時間待ちを避けるため差し替え可能にする）
        /// </summary>
        protected virtual void SleepBeforeRetry(TimeSpan delay)
        {
            if (delay > TimeSpan.Zero)
            {
                Thread.Sleep(delay);
            }
        }

        /// <summary>
        /// 検索レスポンスをパースする（カウンタの null は 0 扱い）
        /// </summary>
        protected static SnapShotJson ParseResponse(string jsonText)
        {
            try
            {
                return SnapShotJson.FromJson(jsonText.Replace(":null", ":0"));
            }
            catch (Exception ex)
            {
                ErrLog.GetInstance().Write(ex);
                return null;
            }
        }

        public override DateTime getAnalyzeDay()
        {
            return AnalyzeTime;
        }

        public override void setAnalyzeDay(DateTime analyzeDay)
        {
            AnalyzeTime = analyzeDay;
        }
    }
}
