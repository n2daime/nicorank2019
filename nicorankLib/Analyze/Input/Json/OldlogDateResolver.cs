using System;

namespace nicorankLib.Analyze.Json
{
    /// <summary>
    /// 週間ランキングの対象日解決結果。成功時は TargetDay、失敗時は ErrorDetail が入る。
    /// </summary>
    public class WeeklyTargetResolution
    {
        public bool Success { get; set; }
        public DateTime TargetDay { get; set; }
        /// <summary>最新候補が 404 で前週へ1段フォールバックしたか</summary>
        public bool FellBack { get; set; }
        /// <summary>フォールバック時の利用者向け案内</summary>
        public string Message { get; set; }
        /// <summary>失敗時の理由（ログ・ダイアログ用）</summary>
        public string ErrorDetail { get; set; }
    }

    /// <summary>
    /// oldlog の更新有無に応じた日付決定の純粋関数。
    /// 時刻では判定せず、候補日が 404 なら1段だけ前日・前週へフォールバックする。
    /// フォールバック先も 404 の場合は oldlog 側の異常としてエラーにする（さらに遡って欠けを隠さない）。
    /// </summary>
    public static class OldlogDateResolver
    {
        /// <summary>指定日以前の直近月曜日（指定日が月曜ならその日）</summary>
        public static DateTime GetLatestMondayOnOrBefore(DateTime date)
        {
            int diff = ((int)date.Date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            return date.Date.AddDays(-diff);
        }

        /// <summary>指定日より厳密に前の直近月曜日</summary>
        public static DateTime GetMondayBefore(DateTime date)
        {
            return GetLatestMondayOnOrBefore(date.Date.AddDays(-1));
        }

        /// <summary>
        /// 基準日候補を月曜日に正規化し、対象日（exclusiveUpperBound）より前になるまで1週ずつ戻す。
        /// 先週基準日は月曜のみ有効で、対象日と同日・未来は無効値のため。
        /// </summary>
        public static DateTime NormalizeMondayBefore(DateTime selectedDate, DateTime exclusiveUpperBound)
        {
            DateTime monday = GetLatestMondayOnOrBefore(selectedDate);
            while (monday >= exclusiveUpperBound.Date)
            {
                monday = monday.AddDays(-7);
            }
            return monday;
        }

        /// <summary>
        /// 週間ランキングの対象月曜を解決する。
        /// 候補（candidateDate 以前の直近月曜）が Available なら採用し、NotPublished なら1週前を確認する。
        /// 通信エラー等の Failed はフォールバックせずエラーにする（欠けを黙って作らないため）。
        /// </summary>
        public static WeeklyTargetResolution ResolveWeeklyTarget(
            DateTime candidateDate,
            Func<DateTime, OldlogAvailabilityResult> check)
        {
            if (check == null)
            {
                throw new ArgumentNullException(nameof(check));
            }

            DateTime candidate = GetLatestMondayOnOrBefore(candidateDate);
            OldlogAvailabilityResult candidateResult = check(candidate);
            if (candidateResult.Availability == OldlogAvailability.Available)
            {
                return new WeeklyTargetResolution
                {
                    Success = true,
                    TargetDay = candidate,
                };
            }
            if (candidateResult.Availability == OldlogAvailability.Failed)
            {
                return new WeeklyTargetResolution
                {
                    Success = false,
                    ErrorDetail = $"週間ランキング（{candidate:yyyy/MM/dd}）の更新状況を確認できませんでした: {candidateResult.Detail}",
                };
            }

            // 404: まだ更新されていないので1週前だけ確認する。前週も 404 なら oldlog 側の異常として止める
            DateTime fallback = candidate.AddDays(-7);
            OldlogAvailabilityResult fallbackResult = check(fallback);
            if (fallbackResult.Availability == OldlogAvailability.Available)
            {
                return new WeeklyTargetResolution
                {
                    Success = true,
                    TargetDay = fallback,
                    FellBack = true,
                    Message = $"週間ランキング（{candidate:yyyy/MM/dd}）はまだ更新されていないため、前週（{fallback:yyyy/MM/dd}）を対象にします",
                };
            }
            if (fallbackResult.Availability == OldlogAvailability.Failed)
            {
                return new WeeklyTargetResolution
                {
                    Success = false,
                    ErrorDetail = $"前週の週間ランキング（{fallback:yyyy/MM/dd}）の更新状況を確認できませんでした: {fallbackResult.Detail}",
                };
            }

            return new WeeklyTargetResolution
            {
                Success = false,
                ErrorDetail = $"週間ランキングは最新（{candidate:yyyy/MM/dd}）も前週（{fallback:yyyy/MM/dd}）も更新されていません（404）。oldlogサーバーの状態を確認してください",
            };
        }
    }
}
