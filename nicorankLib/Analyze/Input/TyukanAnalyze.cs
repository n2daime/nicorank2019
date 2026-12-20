using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using nicorankLib.Analyze.Json;
using nicorankLib.Analyze.model;
using nicorankLib.Analyze.Official;
using nicorankLib.Analyze.Option;
using nicorankLib.Util;

namespace nicorankLib.Analyze.Input
{
    /// <summary>
    /// 中間集計を行う
    /// </summary>
    public class TyukanAnalyze : InputBase
    {
        const string DATASOURCE = "DB/Dailylog.db";

        /// <summary>先取り失敗時の案内。実日分だけで中間集計を続行することを明示する</summary>
        private const string PseudoFetchFailedMessage = "先取り分の取得に失敗したため、実日分のみで中間集計します";

        protected DateTime TargetStartDay;

        protected ISQLiteCtrl _dbCtrlOverride;

        /// <summary>
        /// 中間リアルタイム集計（末尾実日の次日を先取りして合算）を行うか。
        /// 画面のチェックボックスから渡される。既定は false（従来どおり実日分のみ）。
        /// </summary>
        public bool UseRealtime { get; }

        public TyukanAnalyze(DateTime targetStartDay, ISQLiteCtrl dbCtrl = null, bool useRealtime = false)
        {
            this.TargetStartDay = targetStartDay;
            _dbCtrlOverride = dbCtrl;
            this.UseRealtime = useRealtime;
        }

        /// <summary>
        /// 集計するデイリーのリスト。テストでは対象日を固定して
        /// 実行日のDateTime.Todayに依存しない検証ができるよう protected にしている
        /// </summary>
        protected List<DateTime> targetDateList;

        public override void setAnalyzeDay(DateTime analyzeDay)
        {
            calcTargetDateList(analyzeDay);
        }


        public override DateTime getAnalyzeDay()
        {
            if (this.targetDateList.Count < 1)
            {
                return DateTime.Today;
            }
            else
            {
                return this.targetDateList.Last();
            }
        }

        public DateTime GetBaseDay()
        {
            if (this.targetDateList.Count < 1)
            {
                return DateTime.Today.AddDays(-7);
            }
            else
            {
                return this.targetDateList.First().AddDays(-1).Date;
            }            
        }

        /// <summary>
        /// 中間集計を行う
        /// </summary>
        /// <param name="rakingList"></param>
        /// <returns></returns>
        public override bool AnalyzeRank(out List<Ranking> rakingList)
        {
            rakingList = null;
            if (targetDateList.Count < 1)
            {
                StatusLog.WriteLine("\n集計期間に問題があります。メンテナンス以外の有効な日数が０日間です。集計できません");

                return false;
            }

            // 実日は今日以前しか存在しないため、今日より未来の日付行は異常値（旧試作版の
            // 先取り疑似行の残骸など）として集計前に取り除く。当日・過去日に残った疑似行は
            // 値だけでは実データと区別できないため、試作版利用者には pitfalls の案内で
            // Dailylog.db の削除を求める（Issue #58）。
            DeleteFutureDailylogRows();

            foreach (var targetDate in targetDateList)
            {
                StatusLog.WriteLine($"{targetDate.ToShortDateString()}のデイリーランキングを集計します...");
                if (!calcDailyRank(targetDate))
                {
                    StatusLog.WriteLine("\nデイリーランキング集計に失敗しました");
                    return false;
                }
                StatusLog.WriteLine("");
            }

            // 先取り（リアルタイム集計がONのときだけ）: 末尾の実日（例: 12/19）の 2:00 時点以降
            // （実行時点まで）の窓を、翌日（例: 12/20）の差分として nvapi から直接取得する。
            // 差分は Dailylog へは書かず、この後の calcTyukanRank の結果へメモリ上で合算する。
            // Dailylog に実日以外を入れないことで、翌日以降の実データと衝突せず、当日行の
            // 使い回しも保てる（Issue #58）。直接取得が失敗したら先取りを諦めて、
            // 実日までの（2:00 時点の）中間集計で続行する。
            List<Ranking> pseudoDeltaList = null;
            if (this.UseRealtime)
            {
                DateTime pseudoDate = this.targetDateList.Last().AddDays(1).Date;
                if (!TryAnalyzePseudoDelta(pseudoDate, out pseudoDeltaList))
                {
                    pseudoDeltaList = null;
                    StatusLog.WriteLine(PseudoFetchFailedMessage);
                }
            }

            StatusLog.WriteLine("\n中間ランキングを集計しています...");
            if (!calcTyukanRank(out rakingList))
            {
                StatusLog.WriteLine("\n中間ランキング集計に失敗しました");
                return false;
            }

            if (pseudoDeltaList != null)
            {
                MergePseudoDelta(rakingList, pseudoDeltaList);
            }

            return true;
        }

        /// <summary>
        /// 末尾実日の次日（疑似日）の差分を取得する。Dailylog へは登録せず、SabunReader 適用後の
        /// Ranking リストを返す。DB を開けない場合や入力取得に失敗した場合は false。
        /// </summary>
        protected bool TryAnalyzePseudoDelta(DateTime pseudoDate, out List<Ranking> deltaList)
        {
            deltaList = null;
            try
            {
                using (var rankOfficial = new RankingHistory())
                {
                    if (!rankOfficial.Open())
                    {
                        return false;
                    }
                    DateTime baseDay = CalcSabunBaseDay(pseudoDate, rankOfficial);
                    using (var dailyInput = new RankingAnalyze(
                        CreatePseudoInput(pseudoDate),
                        new List<BasicOptionBase> { new SabunReader(baseDay) }))
                    {
                        if (!dailyInput.AnalyzeRank(out deltaList))
                        {
                            deltaList = null;
                            return false;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                ErrLog.GetInstance().Write(ex);
                deltaList = null;
                return false;
            }
        }

        /// <summary>
        /// 先取り差分を実日集計結果へ ID 単位で合算する。既存 ID は4数値を加算し、
        /// 実日に存在しない ID は先取り側の情報のまま追加する。実日側のメタ情報
        /// （タイトル・投稿日・カテゴリ等）は従来の Dailylog 集計と同じくそのまま残す。
        /// </summary>
        private static void MergePseudoDelta(List<Ranking> realList, List<Ranking> deltaList)
        {
            var byId = new Dictionary<string, Ranking>();
            foreach (var rank in realList)
            {
                byId[rank.ID] = rank;
            }
            foreach (var delta in deltaList)
            {
                if (byId.TryGetValue(delta.ID, out var existing))
                {
                    existing.CountPlay += delta.CountPlay;
                    existing.CountComment += delta.CountComment;
                    existing.CountMyList += delta.CountMyList;
                    existing.CountLike += delta.CountLike;
                }
                else
                {
                    // 差分側 Ranking は内側の RankingAnalyze でポイント計算キャッシュが
                    // 確定済み。追加後にカウントを変えない前提に依存しないよう破棄しておく。
                    delta.PointCalcReset();
                    realList.Add(delta);
                    byId[delta.ID] = delta;
                }
            }
        }

        /// <summary>
        /// 今日より未来の日付の Dailylog 行を削除する。実日は今日以前しか登録されないため、
        /// 未来日付は旧試作版の疑似行残骸などの異常値になる。DB を開けない場合は後続の
        /// calcDailyRank が失敗を返すため、ここでは何もしない。
        /// </summary>
        protected void DeleteFutureDailylogRows()
        {
            bool ownsDbCtrl = _dbCtrlOverride == null;
            ISQLiteCtrl dbCtrl = _dbCtrlOverride ?? new SQLiteCtrl();
            try
            {
                if (!dbCtrl.Open(DATASOURCE))
                {
                    return;
                }
                using (var cmd = dbCtrl.Connection.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM Dailylog WHERE 集計日 > @今日";
                    cmd.Parameters.AddWithValue("@今日", DateConvert.Time2String(DateTime.Today, false));
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                ErrLog.GetInstance().Write(ex);
            }
            finally
            {
                if (ownsDbCtrl)
                {
                    dbCtrl.Dispose();
                }
            }
        }

        /// <summary>差分の基準日。メンテナンス日ならさらに前日へさかのぼる</summary>
        private static DateTime CalcSabunBaseDay(DateTime targetDate, RankingHistory rankOfficial)
        {
            DateTime baseDay = targetDate;
            do
            {
                baseDay = baseDay.AddDays(-1);
            }
            while (rankOfficial.CheckMaintananceDay(baseDay));
            return baseDay;
        }

        /// <summary>
        /// 先取り日の入力を作る。テストでは当日分の取得を HTTP なしのスタブに差し替える。
        /// </summary>
        protected virtual InputBase CreatePseudoInput(DateTime pseudoDate)
        {
            return new NvApiDailyReader(pseudoDate);
        }

        /// <summary>
        /// 実日の入力を作る。テストでは外部 JSON の取得をスタブに差し替える。
        /// </summary>
        protected virtual InputBase CreateDailyInput(DateTime targetDate)
        {
            return new JsonReaderDaily(targetDate);
        }

        /// <summary>
        /// デイリーランキングを算出する
        /// </summary>
        /// <param name="targetDate"></param>
        /// <param name="rakingDailyList"></param>
        /// <returns></returns>
        protected bool calcTyukanRank(out List<Ranking> rakingList)
        {
            rakingList = new List<Ranking>();
            try
            {
                // 注入された接続は呼び出し側の所有物のため破棄しない。自前生成分のみ破棄する
                bool ownsDbCtrl = _dbCtrlOverride == null;
                ISQLiteCtrl dbCtrl = _dbCtrlOverride ?? new SQLiteCtrl();
                try
                {
                    if (!dbCtrl.Open(DATASOURCE))
                    {
                        //失敗
                        return false;
                    }
                    using (var aCmd = dbCtrl.Connection.CreateCommand())
                    {


                        aCmd.CommandText =
                            @"SELECT ID,タイトル,投稿日,
                            SUM(再生数) as 再生数 , SUM(コメント数) as コメント数 , SUM(マイリスト数) as マイリスト数, SUM(いいね数) as いいね数,
                            人気のタグ,イメージパス,カテゴリ
                            FROM Dailylog
                            WHERE 集計日 BETWEEN @集計開始日 AND @集計終了日
                            GROUP BY ID";
                        aCmd.Parameters.Clear();

                        DateTime startDate = this.targetDateList.First();
                        DateTime endDate = this.targetDateList.Last();

                        aCmd.Parameters.AddWithValue("@集計開始日", DateConvert.Time2String(startDate, false));
                        aCmd.Parameters.AddWithValue("@集計終了日", DateConvert.Time2String(endDate, false));

                        //実行結果の取得
                        using (var reader = aCmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var wRank = new Ranking();

                                wRank.ID = reader["ID"].ToString();
                                wRank.Title = reader["タイトル"].ToString();
                                wRank.Date = DateConvert.String2Time(reader["投稿日"].ToString(), true);
                                wRank.CountPlay = Convert.ToInt64(reader["再生数"].ToString());
                                wRank.CountComment = Convert.ToInt64(reader["コメント数"].ToString());
                                wRank.CountMyList = Convert.ToInt64(reader["マイリスト数"].ToString());
                                wRank.CountLike = Convert.ToInt64(reader["いいね数"].ToString());
                                wRank.Category = reader["カテゴリ"].ToString();
                                //wRank.ID = reader["人気のタグ"].ToString();
                                wRank.ThumbnailURL = reader["イメージパス"].ToString();
                                rakingList.Add(wRank);
                            }
                        }
                    }
                }
                finally
                {
                    if (ownsDbCtrl)
                    {
                        dbCtrl.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                ErrLog.GetInstance().Write(ex);
                return false;
            }
            return true;
        }


        /// <summary>
        /// デイリーランキングを算出する
        /// </summary>
        /// <param name="targetDate"></param>
        /// <param name="rakingDailyList"></param>
        /// <returns></returns>
        protected bool calcDailyRank(DateTime targetDate)
        {
            // 注入された接続は呼び出し側の所有物のため破棄しない。自前生成分のみ破棄する
            // （二重usingの外側をtry/finally化。内側のrankOfficialは自前生成のためusingのまま）
            bool ownsDbCtrl = _dbCtrlOverride == null;
            ISQLiteCtrl dbCtrl = _dbCtrlOverride ?? new SQLiteCtrl();
            try
            {
                using (var rankOfficial = new RankingHistory())
                {
                    if (!rankOfficial.Open())
                    {
                        //失敗
                        return false; ;
                    }

                    if (!dbCtrl.Open(DATASOURCE))
                    {
                        //失敗
                        return false; ;
                    }
                    using (var aCmd = dbCtrl.Connection.CreateCommand())
                    {
                        //すでに集計済みか確認する
                        aCmd.CommandText =
                            @"SELECT * FROM Dailylog
                          Where 集計日 = @集計日
                          LIMIT 1";
                        aCmd.Parameters.Clear();
                        aCmd.Parameters.AddWithValue("@集計日", DateConvert.Time2String(targetDate, false));

                        //実行結果の取得。既に登録済みなら過去日・当日を問わず使い回す。
                        //先取り（UseRealtime）は Dailylog に書かずメモリ合算するため、
                        //ここに疑似行が混ざることはなく、当日行を再取得する必要もない（Issue #58）。
                        using (var reader = aCmd.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                //すでに集計済
                                return true;
                            }
                        }

                        //集計していないので、集計する必要がある
                        //集計に必要なオプションを作成する
                        DateTime BaseDay = CalcSabunBaseDay(targetDate, rankOfficial);

                        // 日次集計の使い捨てパイプライン。using で破棄する。
                        // なぜここでも閉じるか: 中身は現状資源を持たない SabunReader だけだが、
                        // 日別ループで繰り返し生成されるため、将来資源持ちが混ざっても積み上がらないようにするため。
                        // 実日は従来の JsonReaderDaily を使う。
                        // SabunReader の基準日は targetDate の前日（メンテ日はさかのぼる）。
                        List<Ranking> rakingDailyList;
                        using (var dailyInput = new RankingAnalyze(
                            CreateDailyInput(targetDate),
                            new List<BasicOptionBase> { new SabunReader(BaseDay) }))
                        {
                            if (!dailyInput.AnalyzeRank(out rakingDailyList))
                            {
                                return false;
                            }
                        }
                        try
                        {
                            //集計結果をDBに登録する
                            aCmd.Transaction = (SqliteTransaction)dbCtrl.Connection.BeginTransaction();

                            {//DBの更新確認
                                bool isLikeFieldExist = false;
                                aCmd.CommandText = "PRAGMA table_info('Dailylog');";
                                using (var reader = aCmd.ExecuteReader())
                                {
                                    while (reader.Read())
                                    {

                                        if (reader["name"].ToString().Equals("いいね数"))
                                        {
                                            isLikeFieldExist = true;
                                            break;
                                        }

                                    }
                                    reader.Close();
                                }
                                if (isLikeFieldExist == false)
                                {
                                    //いいねフィールドがない→アップデートする
                                    aCmd.CommandText =
                                        "ALTER TABLE Dailylog ADD いいねランク INTEGER DEFAULT 0; " +
                                        "ALTER TABLE Dailylog ADD いいね数 INTEGER DEFAULT 0;" +
                                        "ALTER TABLE Dailylog ADD いいね補正 INTEGER DEFAULT 1;" +
                                        "ALTER TABLE Dailylog ADD いいねポイント INTEGER DEFAULT 0;";

                                    aCmd.ExecuteNonQuery();
                                }
                                aCmd.Parameters.Clear();
                            }

                            aCmd.CommandText =
                                @"INSERT INTO Dailylog( 
                                 '集計日' , 'ID', 'タイトル',
                                 '投稿日' , '再生時間', '総合順位' , 
                                 'ポイント数' , 'カテゴリランク' ,'カテゴリ' , '人気のタグ', 
                                 '再生ランク' , '再生数' , '再生補正' ,'再生ポイント' ,
                                 'コメントランク' ,'コメント数' , 'コメント補正' , 'コメントポイント' , 
                                 'マイリストランク' , 'マイリスト数' , 'マイリスト補正' , 'マイリストポイント' , 
                                 'いいねランク' , 'いいね数' , 'いいね補正' , 'いいねポイント' , 
                                 'イメージパス')
                                  VALUES( 
                                 @集計日 , @ID, @タイトル,
                                 @投稿日 , @再生時間, @総合順位 , 
                                 @ポイント数 , @カテゴリランク , @カテゴリ , @人気のタグ, 
                                 @再生ランク , @再生数 , @再生補正 ,@再生ポイント ,
                                 @コメントランク ,@コメント数 , @コメント補正 , @コメントポイント , 
                                 @マイリストランク , @マイリスト数 , @マイリスト補正 , @マイリストポイント , 
                                 @いいねランク , @いいね数 , @いいね補正 , @いいねポイント , 
                                 @イメージパス)";

                            foreach (var rank in rakingDailyList)
                            {
                                // Microsoft.Data.Sqlite は同名パラメータの重複追加を許さないため、ループ内でクリアして再設定する
                                aCmd.Parameters.Clear();
                                aCmd.Parameters.AddWithValue("@集計日", DateConvert.Time2String(targetDate, false));
                                aCmd.Parameters.AddWithValue("@ID", rank.ID);
                                aCmd.Parameters.AddWithValue("@タイトル", rank.Title);
                                aCmd.Parameters.AddWithValue("@投稿日", DateConvert.Time2String(rank.Date, true));
                                aCmd.Parameters.AddWithValue("@再生時間", rank.PlayTime);
                                aCmd.Parameters.AddWithValue("@総合順位", rank.RankTotal);
                                aCmd.Parameters.AddWithValue("@ポイント数", rank.PointTotal);
                                aCmd.Parameters.AddWithValue("@カテゴリランク", rank.RankCategory);
                                aCmd.Parameters.AddWithValue("@カテゴリ", rank.Category);
                                aCmd.Parameters.AddWithValue("@人気のタグ", JsonConvert.SerializeObject(rank.FavoriteTags));
                                aCmd.Parameters.AddWithValue("@再生ランク", rank.RankPlay);
                                aCmd.Parameters.AddWithValue("@再生数", rank.CountPlay);
                                aCmd.Parameters.AddWithValue("@再生補正", rank.HoseiPlay);
                                aCmd.Parameters.AddWithValue("@再生ポイント", rank.PointPlay);
                                aCmd.Parameters.AddWithValue("@コメントランク", rank.RankComment);
                                aCmd.Parameters.AddWithValue("@コメント数", rank.CountComment);
                                aCmd.Parameters.AddWithValue("@コメント補正", rank.HoseiComment);
                                aCmd.Parameters.AddWithValue("@コメントポイント", rank.PointComment);
                                aCmd.Parameters.AddWithValue("@マイリストランク", rank.RankMyList);
                                aCmd.Parameters.AddWithValue("@マイリスト数", rank.CountMyList);
                                aCmd.Parameters.AddWithValue("@マイリスト補正", rank.HoseiMylist);
                                aCmd.Parameters.AddWithValue("@マイリストポイント", rank.PointMyList);
                                aCmd.Parameters.AddWithValue("@いいねランク", rank.RankLike);
                                aCmd.Parameters.AddWithValue("@いいね数", rank.CountLike);
                                aCmd.Parameters.AddWithValue("@いいね補正", 1);
                                aCmd.Parameters.AddWithValue("@いいねポイント", rank.PointLike);
                                aCmd.Parameters.AddWithValue("@イメージパス", rank.ThumbnailURL);

                                aCmd.ExecuteNonQuery();
                            }

                            aCmd.Transaction.Commit();
                        }
                        catch (Exception ex)
                        {
                            ErrLog.GetInstance().Write(ex);
                            aCmd.Transaction.Rollback();
                            // 書き込み失敗を成功として返すと、呼び出し側は実データが登録された前提で
                            // 中間集計に進んでしまう。失敗として扱えるよう false にする。
                            return false;
                        }

                    }
                }
            }
            catch (Exception ex)
            {
                ErrLog.GetInstance().Write(ex);
                return false;
            }
            finally
            {
                if (ownsDbCtrl)
                {
                    dbCtrl.Dispose();
                }
            }
            return true;
        }

        /// <summary>
        /// 集計するデイリーのリストを作成する
        /// </summary>
        protected void calcTargetDateList(DateTime analyzeDay)
        {
            targetDateList = new List<DateTime>();

            using (RankingHistory rankOfficial = new RankingHistory())
            {
                rankOfficial.Open();

                //月曜日の0:00は実質日曜日のデータなので集計しない（ので+１日）
                DateTime startDate = this.TargetStartDay.AddDays(1).Date;

                // 火曜日を見つけるまでループ
                while (true)
                {
                    if (analyzeDay.Date <= startDate)
                    {
                        if (!JsonReaderBase.CheckAnalyzeTime(analyzeDay))
                        {
                            //当日の0:30 前＝まだ集計されていない可能性がある
                        }
                        else
                        {
                            //集計日確定
                            if (!rankOfficial.CheckMaintananceDay(analyzeDay))
                            {
                                //メンテナンス中以外であれば集計する
                                targetDateList.Add(analyzeDay.Date);
                            }
                            break;
                        }
                    }
                    //集計日確定
                    if (!rankOfficial.CheckMaintananceDay(analyzeDay))
                    {
                        //メンテナンス中以外であれば集計する
                        targetDateList.Add(analyzeDay.Date);
                    }
                    analyzeDay = analyzeDay.AddDays(-1);
                }
            }
            targetDateList = targetDateList.OrderBy(date => date.Date).ToList(); ;
        }
    }
}
