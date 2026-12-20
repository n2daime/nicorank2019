using nicorankLib.Analyze.model;
using nicorankLib.Util;
using System;

namespace nicorankLib.Analyze.Json
{
    /// <summary>
    /// oldlog が配布する過去ランキング JSON の更新状況。
    /// なぜ時刻ではなく取得結果で判定するか: 週間・日次の公開時刻は後ろへ遅れることがあり、
    /// 固定時刻（旧 CheckAnalyzeTime の 1:00 判定）では実際の更新前に取りに行って失敗するためである。
    /// </summary>
    public enum OldlogAvailability
    {
        /// <summary>200 かつ正しい JSON 配列（空配列 [] のデータなしマーカーを含む）</summary>
        Available,
        /// <summary>404。まだ更新されていない（またはフォルダ未作成）</summary>
        NotPublished,
        /// <summary>通信エラー・429・壊れた JSON など。更新有無を確認できない</summary>
        Failed,
    }

    /// <summary>
    /// file_name_list.json の確認結果と、失敗時の理由（ログ・ダイアログ用）。
    /// </summary>
    public class OldlogAvailabilityResult
    {
        public OldlogAvailability Availability { get; }
        public string Detail { get; }

        public OldlogAvailabilityResult(OldlogAvailability availability, string detail = null)
        {
            Availability = availability;
            Detail = detail;
        }

        public bool IsAvailable => Availability == OldlogAvailability.Available;
    }

    /// <summary>
    /// oldlog の file_name_list.json を取得して、更新済み・未公開・確認不能を判定する。
    /// 404 は「まだ更新されていない」正常系、それ以外の失敗は確認不能として区別する
    /// （ニコ動の長期メンテナンスは oldlog が 200 と [] を置く仕様のため、404 とは意味が異なる）。
    /// 注意: 前半の file_name_list.json 取得・JSON パース・空配列の扱いは JsonReaderBase.AnalyzeRank と
    /// 同じ判定基準（200 かつ正しい配列、[] は Available）に揃えること。片方だけ変えると
    /// UI の公開確認と実際の取得可否が食い違う。
    /// </summary>
    public class OldlogAvailabilityChecker
    {
        public OldlogAvailabilityResult CheckDaily(DateTime targetDate)
        {
            return Check("daily", targetDate);
        }

        public OldlogAvailabilityResult CheckWeekly(DateTime targetDate)
        {
            return Check("weekly", targetDate);
        }

        /// <summary>
        /// 指定 term・日付の file_name_list.json を確認する。
        /// 取得は過去ランキング JSON と同じく 404 即断念・5秒タイムアウトを使う。
        /// </summary>
        public virtual OldlogAvailabilityResult Check(string term, DateTime targetDate)
        {
            string fileUrl = null;
            try
            {
                fileUrl = JsonReaderBase.BuildJsonTargetURL(term, targetDate) + JsonReaderBase.URL_FILENAME;
                if (!TryDownloadText(fileUrl, out string text, out TxtDownloadStatus status))
                {
                    if (status == TxtDownloadStatus.NotFound)
                    {
                        return new OldlogAvailabilityResult(
                            OldlogAvailability.NotPublished,
                            $"{fileUrl} は404（まだ更新されていません）");
                    }
                    return new OldlogAvailabilityResult(
                        OldlogAvailability.Failed,
                        $"{fileUrl} の取得に失敗しました（{status}）");
                }

                RankGenreJson[] rankGenres;
                try
                {
                    rankGenres = RankGenreJson.FromJson(text);
                }
                catch (Exception ex)
                {
                    return new OldlogAvailabilityResult(
                        OldlogAvailability.Failed,
                        $"{fileUrl} の JSON を解析できませんでした（{ex.Message}）");
                }
                if (rankGenres == null)
                {
                    return new OldlogAvailabilityResult(
                        OldlogAvailability.Failed,
                        $"{fileUrl} が空または不正な JSON です");
                }

                return new OldlogAvailabilityResult(OldlogAvailability.Available);
            }
            catch (Exception ex)
            {
                return new OldlogAvailabilityResult(
                    OldlogAvailability.Failed,
                    $"{(fileUrl ?? term + "/" + targetDate.ToString("yyyy-MM-dd"))} の確認中に例外が発生しました（{ex.Message}）");
            }
        }

        /// <summary>テストでは HTTP なしで 200/404/通信エラーを差し替える</summary>
        protected virtual bool TryDownloadText(string url, out string text, out TxtDownloadStatus status)
        {
            return InternetUtil.TxtDownLoad(
                url, out text, out status,
                retryOnNotFound: false, timeoutMs: JsonReaderBase.DownloadTimeoutMs);
        }
    }
}
