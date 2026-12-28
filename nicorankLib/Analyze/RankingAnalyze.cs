using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using nicorankLib.Analyze.Input;
using nicorankLib.Analyze.model;
using nicorankLib.Analyze.Official;
using nicorankLib.Analyze.Option;
using nicorankLib.Common;
using nicorankLib.output;
using nicorankLib.Util;

namespace nicorankLib.Analyze
{
    /// <summary>
    /// 集計パイプラインの制御。所有する BasicOption の破棄責任を持つ。
    /// なぜここで破棄するか: BasicOption の生成は Factory が行うが、集計中の保持と実行順の管理は
    /// このクラスが担うため、使い終わった後の一括破棄もここに寄せるのが自然だから。
    /// ExtOption は今回対象外とする（IExtOptionBase は破棄契約を持たず、現状持ち越しもないため。Issue #44）。
    /// Input も破棄対象外とする（InputBase は破棄契約を持たないため）。
    /// </summary>
    public class RankingAnalyze : IDisposable
    {
        /// <summary>
        /// 基本となるランキングデータを取得するクラス
        /// </summary>
        InputBase Input = null;

        /// <summary>
        /// ランキングに付加情報を付与するクラス
        /// </summary>
        List<BasicOptionBase> BaseOptionList = null;

        List<IExtOptionBase> ExtOptionList = null;

        /// <summary>
        /// 入力取得失敗時の ErrLog 記録を呼び出し側が扱う場合に true にする（Issue #59）。
        /// 中間集計の日次入力や先取り入力は失敗を自分で判定・案内するため、通常の失敗と区別して
        /// 二重にエラーログを残さないようにする。
        /// </summary>
        private readonly bool _suppressInputFailureLog;

        /// <summary>
        /// 直近の失敗理由（Issue #59）。ErrLog だけでなく画面のエラーダイアログにも
        /// 原因を表示できるよう、入力・前処理・後処理・例外の各失敗経路で保持する。
        /// </summary>
        public string LastFailureDetail { get; private set; }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="input"></param>
        /// <param name="optionList"></param>
        /// <param name="extOptionList"></param>
        /// <param name="suppressInputFailureLog">入力取得失敗の ErrLog 記録を呼び出し側に任せる場合 true</param>
        public RankingAnalyze(
            InputBase input,
            List<BasicOptionBase> optionList = null,
            List<IExtOptionBase> extOptionList = null,
            bool suppressInputFailureLog = false)
        {
            Input = input;
            _suppressInputFailureLog = suppressInputFailureLog;
            if (optionList == null)
            {
                BaseOptionList = new List<BasicOptionBase>();
            }
            else
            {
                BaseOptionList = optionList;
            }
            if (extOptionList == null)
            {
                ExtOptionList = new List<IExtOptionBase>();
            }
            else
            {
                ExtOptionList = extOptionList;
            }
        }

        public bool AnalyzeRank(out List<Ranking> rankingList)
        {
            rankingList = new List<Ranking>();
            LastFailureDetail = null;
            try
            {
                //基本となるランキングデータを取得する
                if (!this.Input.AnalyzeRank(out rankingList))
                {
                    // 失敗経路で ErrLog を書かない入力があると「エラーログを確認してください」と
                    // 案内してもファイルが作られない（Issue #59）。入力が保持する詳細があれば添える。
                    // ただし中間集計の日次入力・先取り入力は失敗を呼び出し側が判定して案内するため、
                    // 期待されるフォールバック（当日404・先取り失敗）でエラーログやエラー表示を出さないよう抑止する。
                    string inputName = this.Input?.GetType().Name ?? "(null)";
                    string detail = this.Input?.LastFailureDetail;
                    string reason = string.IsNullOrEmpty(detail) ? "詳細不明" : detail;
                    LastFailureDetail = reason;
                    if (!_suppressInputFailureLog)
                    {
                        ErrLog.GetInstance().Write($"入力データの取得に失敗しました（{inputName}）: {reason}");
                        StatusLog.WriteLine($"\n集計中にエラーが発生しました。エラーログを確認してください。");
                    }
                    return false;
                }

                foreach (var Option in BaseOptionList)
                {
                    if (!Option.AnalyzeRank(ref rankingList))
                    {
                        LastFailureDetail = $"集計の前処理に失敗しました（{Option?.GetType().Name ?? "(null)"}）";
                        ErrLog.GetInstance().Write(LastFailureDetail);
                        StatusLog.WriteLine($"\n集計中にエラーが発生しました。エラーログを確認してください。");
                        return false;
                    }
                }

                if (!this.calcRanking(rankingList))
                {
                    // calcRanking 内の catch でも記録するが、失敗段階が分かるよう要約も残す
                    LastFailureDetail = "順位計算に失敗しました（RankingAnalyze::calcRanking）";
                    ErrLog.GetInstance().Write(LastFailureDetail);
                    StatusLog.WriteLine($"\n順位の計算に失敗しました。エラーログを確認してください。");
                    return false;
                }

                //総合順位順に並び替える
                rankingList = rankingList.OrderBy(rank => rank.RankTotal).ToList();


                foreach (var Option in ExtOptionList)
                {
                    if (!Option.AnalyzeRank(rankingList))
                    {
                        LastFailureDetail = $"集計後の付加処理に失敗しました（{Option?.GetType().Name ?? "(null)"}）";
                        ErrLog.GetInstance().Write(LastFailureDetail);
                        StatusLog.WriteLine($"\n集計中にエラーが発生しました。エラーログを確認してください。");
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                rankingList = new List<Ranking>();
                LastFailureDetail = $"集計処理で例外が発生しました（{ex.Message}）";
                var errLog = ErrLog.GetInstance();
                errLog.Write("集計処理で例外が発生しました（RankingAnalyze::AnalyzeRank）");
                errLog.Write(ex);
                // 例外時に true を返すと、空の結果のまま成功扱いになって出力処理へ進むため false にする
                return false;
            }

            return true;
        }

        private bool _disposed = false;

        /// <summary>
        /// 所有する BasicOption を一括破棄する。二重呼び出しでも例外を出さない。
        /// 1件の破棄失敗で残りを諦めない（1件ずつ try/catch で継続する。
        /// なぜ握りつぶすか: 破棄時の例外で集計成功の記録まで壊さないため。破棄失敗は ErrLog に残す）。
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
                if (BaseOptionList != null)
                {
                    foreach (var option in BaseOptionList)
                    {
                        try
                        {
                            option?.Dispose();
                        }
                        catch (Exception ex)
                        {
                            ErrLog.GetInstance().Write(ex);
                        }
                    }
                }
            }
            _disposed = true;
        }


        /// <summary>
        /// ランキングを計算する
        /// </summary>
        /// <param name="rakingList"></param>
        /// <returns></returns>
        protected bool calcRanking(List<Ranking> rakingList)
        {
            try
            {
                var config = Config.GetInstance();
                StatusLog.WriteLine("カテゴリ順位を再計算しています．．．");

                // 削除されていない動画に対して、カテゴリ毎にグループ分けする
                var categoryRankList = rakingList
                    .Where(rank => !rank.isDelete)
                    .GroupBy(rank => rank.Category);

                StatusLog.WriteLine("ランキングを計算しています．．");

                // ポイントを単一スレッドで確定させる。Ranking.CalcPointのキャッシュ(workPointTotal)は
                // スレッドセーフでなく、計算途中の部分値を書き込みながら進めるため、並列タスク内で
                // 初回計算が重なると別タスクが部分値を読んで順序が不定になる。同点タイブレークの
                // 決定的保証のために、並列ソートの前に全件確定させる（読むだけなら競合しない）。
                foreach (var rank in rakingList)
                {
                    _ = rank.PointTotal;
                }

                var taskList = new List<Task>();
                // 同点時はIDの数値認識順で決定的にする。入力は並列取得のため順序が不定であり、
                // 単一キー降順だけでは同点の並びが実行ごとに変わり前回順位が±1ずれる（Issue #34）。
                // ThenByの二次比較子は一次キーが等しい同点ペアにだけ呼ばれるため処理コストは最小になる。
                // 順位値は連番のまま変えない（同順位スキップはしない）。
                taskList.Add(Task.Run(() =>
                {// 総合順位
                    long rank = 1;
                    var workList = rakingList.OrderByDescending(ranking => ranking.PointTotal).ThenBy(ranking => ranking.ID, RankingIdComparer.Instance).ToList();
                    foreach (var wRank in workList)
                    {
                        wRank.RankTotal = rank;
                        rank++;
                    }
                }));
                taskList.Add(Task.Run(() =>
                {// 再生順位
                    long rank = 1;
                    var workList = rakingList.OrderByDescending(ranking => ranking.CountPlay).ThenBy(ranking => ranking.ID, RankingIdComparer.Instance).ToList();
                    foreach (var wRank in workList)
                    {
                        wRank.RankPlay = rank;
                        rank++;
                    }
                }));
                taskList.Add(Task.Run(() =>
                {// コメント順位
                    long rank = 1;
                    var workList = rakingList.OrderByDescending(ranking => ranking.CountComment).ThenBy(ranking => ranking.ID, RankingIdComparer.Instance).ToList();
                    foreach (var wRank in workList)
                    {
                        wRank.RankComment = rank;
                        rank++;
                    }
                }));
                taskList.Add(Task.Run(() =>
                {// マイリスト順位
                    long rank = 1;
                    var workList = rakingList.OrderByDescending(ranking => ranking.CountMyList).ThenBy(ranking => ranking.ID, RankingIdComparer.Instance).ToList();
                    foreach (var wRank in workList)
                    {
                        wRank.RankMyList = rank;
                        rank++;
                    }
                }));
                taskList.Add(Task.Run(() =>
                {// いいね順位
                    long rank = 1;
                    var workList = rakingList.OrderByDescending(ranking => ranking.CountLike).ThenBy(ranking => ranking.ID, RankingIdComparer.Instance).ToList();
                    foreach (var wRank in workList)
                    {
                        wRank.RankLike = rank;
                        rank++;
                    }
                }));

                taskList.Add(Task.Run(() =>
                {// カテゴリ順位
                    foreach (var cateRankList in categoryRankList)
                    {
                        long rank = 1;
                        var workList = cateRankList.OrderByDescending(ranking => ranking.PointTotal).ThenBy(ranking => ranking.ID, RankingIdComparer.Instance).ToList();
                        foreach (var wRank in workList)
                        {
                            wRank.RankCategory = rank;
                            rank++;
                        }
                    }
                }));

                //全部終わるまで待つ
                foreach (Task wTask in taskList)
                {
                    wTask.Wait();
                }

            }
            catch (Exception ex)
            {
                var pLog = ErrLog.GetInstance();
                pLog.Write("ランキング計算でエラー発生(InputBase::calcRanking)");
                pLog.Write(ex);
                return false;
            }
            return true;
        }
    }
}
