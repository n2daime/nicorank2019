using nicorankLib.Analyze.model;
using nicorankLib.Common;
using nicorankLib.Util;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace nicorankLib.Analyze.Input
{
    public abstract class InputBase
    {
        /// <summary>
        /// 直近の失敗理由（Issue #59）。入力固有の詳細が分かる場合に設定し、
        /// RankingAnalyze が nicorankerr.log へ段階と一緒に記録する。
        /// なぜ基底に置くか: 集計パイプラインは InputBase の具象型を知らずに失敗を受けるため。
        /// </summary>
        public string LastFailureDetail { get; protected set; }

        /// <summary>
        /// 集計日
        /// </summary>
        public DateTime AnalyzeDay { get {return getAnalyzeDay(); } set { setAnalyzeDay(value); } }

        public abstract bool AnalyzeRank(out List<Ranking> rakingList);

        public abstract DateTime getAnalyzeDay();
        public abstract void setAnalyzeDay(DateTime analyzeDay);

        ///// <summary>
        ///// 前回のランキングの集計日を計算する
        ///// </summary>
        ///// <returns></returns>
        //public abstract EAnalyzeMode getLastRankDay(out DateTime? lastRankDay);

    }
}
