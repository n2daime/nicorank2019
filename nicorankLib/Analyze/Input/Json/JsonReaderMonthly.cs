using nicorankLib.Analyze.model;
using nicorankLib.Analyze.Input;
using nicorankLib.Util;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using nicorankLib.Common;

namespace nicorankLib.Analyze.Json
{
    /// <summary>
    /// 月刊ランキング計算用 JSONリーダー
    /// </summary>
    public class JsonReaderMonthly: JsonReaderBase
    {

        public JsonReaderMonthly(DateTime analyzeDay) : base(analyzeDay)
        {
        }

        /// <summary>
        /// 過去ログJSONの基準URLを作成する
        /// </summary>
        /// <returns></returns>
        protected override string calcJsonTarget()
        {
            // 書式は OldlogAvailabilityChecker と共通（Issue #59）
            return JsonReaderBase.BuildJsonTargetURL("monthly", this.AnalyzeDay);
        }

        public override void setAnalyzeDay(DateTime analyzeDay)
        {
            // 公開状況は時刻ではなく OldlogDateResolver（file_name_list.json の 200/404）で決める（Issue #59）。
            // ここでは月間の基準日が1日であることだけを保つ。
            while (analyzeDay.Day != 1)
            {
                analyzeDay = analyzeDay.AddDays(-1);
            }
            this.calcAnalyzeDay = analyzeDay;
        }
    }
}
