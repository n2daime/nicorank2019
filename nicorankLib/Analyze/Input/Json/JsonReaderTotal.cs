using nicorankLib.Analyze.model;
using System;
using nicorankLib.Analyze.Input;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using nicorankLib.Common;

namespace nicorankLib.Analyze.Json
{
    public class JsonReaderTotal : JsonReaderBase
    {
        public JsonReaderTotal(DateTime analyzeDay) : base(analyzeDay)
        {
        }

        /// <summary>
        /// 過去ログJSONの基準URLを作成する
        /// </summary>
        /// <returns></returns>
        protected override string calcJsonTarget()
        {
            // 書式は OldlogAvailabilityChecker と共通（Issue #59）
            return JsonReaderBase.BuildJsonTargetURL("total", this.AnalyzeDay);
        }


        public override void setAnalyzeDay(DateTime analyzeDay)
        {
            this.calcAnalyzeDay = analyzeDay;
        }
    }
}
