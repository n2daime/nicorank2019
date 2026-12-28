using nicorankLib.Analyze;
using nicorankLib.Analyze.model;
using nicorankLib.Analyze.Option;
using nicorankLib.api;
using nicorankLib.Common;
using nicorankLib.output;
using nicorankLib.Util;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace nicorankLib.Factory
{
    /// <summary>
    /// モード別の集計組み立て。保持する RankingAnalyze の破棄責任を持つ。
    /// なぜ Factory で委譲するか: Reader の生成は各派生の CreateAnalyzer が行うが、生成物の保持先は
    /// 基底の RankingAnalyze プロパティであり、UI からは Factory 経由でしか後片付けできないから。
    /// RankingList は破棄しない（マネージの結果列表であり、出力処理が集計後に使うため）。
    /// </summary>
    public abstract class ModeFactoryBase : IDisposable
    {
        protected const string OUTPUTDIR = "Output";

        public TyokiHantei TyokiHantei { get; protected set; } = null;

        public List<Ranking> RankingList { get; protected set; }

        /// <summary>
        /// 直近の集計失敗理由（Issue #59）。画面のエラーダイアログでも原因を表示できるよう、
        /// 保持する RankingAnalyze の LastFailureDetail をそのまま公開する。
        /// </summary>
        public string LastFailureDetail => this.RankingAnalyze?.LastFailureDetail;

        public DateTime TargetDay { get; protected set; }
        public DateTime BaseDay { get; protected set; }

        protected RankingAnalyze RankingAnalyze { get; set; }


        public abstract bool CreateAnalyzer();

        public abstract OutputBase CreateHistory();
        public abstract OutputBase CreateOutputHTML();
        public abstract OutputBase CreateOutputWORK();
        public abstract OutputBase CreateOutputCSV();
        public abstract OutputBase CreateOutputMovieIconGet();
        public abstract OutputBase CreateOutputUserIconGet();

        public abstract OutputBase CreateNRMRank();
        public abstract OutputBase CreateNRMRankED();
        public abstract OutputBase CreateNRMRank1000();

        public abstract OutputBase CreateOutputJson_rankDB();

        /// <summary>
        /// ランキングを解析する
        /// </summary>
        /// <returns></returns>
        public virtual bool AnalyzeRank()
        {
            if(!this.RankingAnalyze.AnalyzeRank(out var rakingList))
            {
                StatusLog.WriteLine("");
                StatusLog.WriteLine("解析失敗。データが取得できませんでした。リターンキーで終了。");
                return false;
            }
            this.RankingList = rakingList;

            //checkHistoryData();
            return true;
        }

        /// <summary>
        /// 長期も考慮した紹介動画数を算出する
        /// </summary>
        /// <returns></returns>
        protected int GetRank()
        {
            Config config = Config.GetInstance();
            // tyokiRankList は長期判定（ExtOption）完了後に埋まる。今回 GetMovieThumbnailEndRank を
            // 公開したことで集計途中の呼び出しもあり得るため、null でも落ちないようにする
            // （通常の集計後は従来どおり件数が加算される）。
            if (TyokiHantei != null && TyokiHantei.tyokiRankList != null)
            {
                return config.Rank + TyokiHantei.tyokiRankList.Count;
            }
            else
            {
                return config.Rank;
            }
        }

        /// <summary>
        /// EDサムネイル直接ダウンロード（Issue #56）の対象末尾順位。
        /// queue.irv と同じ「紹介枠（長期動画を含む）＋ED枠」を返す。
        /// なぜ Factory に置くか: GetRank が protected で UI から呼べず、
        /// UI 側で同じ計算を書くと長期動画の加算を忘れて queue.irv と件数がずれるため。
        /// </summary>
        public int GetMovieThumbnailEndRank()
        {
            return GetRank() + Config.GetInstance().RankED;
        }

        private bool _disposed = false;

        /// <summary>
        /// 保持する RankingAnalyze（ひいては BasicOption 群）を破棄する。二重呼び出しでも例外を出さない。
        /// CreateAnalyzer 失敗時など RankingAnalyze が未生成の場合は何もしない。
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
            {
                return;
            }
            if (disposing)
            {
                try
                {
                    RankingAnalyze?.Dispose();
                }
                catch (Exception ex)
                {
                    ErrLog.GetInstance().Write(ex);
                }
                finally
                {
                    RankingAnalyze = null;
                }
            }
            _disposed = true;
        }
    }
}
