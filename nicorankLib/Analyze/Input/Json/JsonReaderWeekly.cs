using nicorankLib.Analyze.model;
using nicorankLib.api;
using nicorankLib.Util;
using System;
using nicorankLib.Analyze.Input;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using nicorankLib.Common;

namespace nicorankLib.Analyze.Json
{
    /// <summary>
    /// 週間ランキング計算用 JSONリーダー
    /// </summary>
    public class JsonReaderWeekly : JsonReaderBase
    {


        public JsonReaderWeekly(DateTime analyzeDay) : base(analyzeDay)
        {
        }



        /// <summary>
        /// 過去ログJSONの基準URLを作成する
        /// </summary>
        /// <returns></returns>
        protected override string calcJsonTarget()
        {
            // 書式は OldlogAvailabilityChecker と共通（Issue #59）
            return JsonReaderBase.BuildJsonTargetURL("weekly", this.AnalyzeDay);
        }


        public override void setAnalyzeDay(DateTime analyzeDay)
        {
            // 公開状況は時刻ではなく OldlogDateResolver（file_name_list.json の 200/404）で決める（Issue #59）。
            // ここでは週刊の基準日が月曜であることだけを保つ。
            while (analyzeDay.DayOfWeek != DayOfWeek.Monday)
            {
                analyzeDay = analyzeDay.AddDays(-1);
            }
            this.calcAnalyzeDay = analyzeDay;
        }

        /// <summary>
        /// 週刊JSONの取得後に、oldlogが用意した動画情報キャッシュを取り込む。
        /// 取得時点をoldlog実行時に固定し、2019側の再実行で欠落が変わらないようにするため（Issue #40）。
        /// 取込に失敗しても本地キャッシュのまま続ける（戻り値は基底の成否のみ）。
        /// </summary>
        /// <param name="rankings"></param>
        /// <returns></returns>
        public override bool AnalyzeRank(out List<Ranking> rankings)
        {
            bool result = base.AnalyzeRank(out rankings);
            if (result)
            {
                try
                {
                    var importer = new ApiXmlCacheImporter();
                    importer.ImportWeeklyCache(getAnalyzeDay());
                }
                catch (Exception ex)
                {
                    ErrLog.GetInstance().Write(ex);
                }
            }
            return result;
        }
    }
}
