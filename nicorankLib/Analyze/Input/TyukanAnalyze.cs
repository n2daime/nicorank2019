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

        /// <summary>先取り行の削除に失敗したときの案内。翌日の中間集計で修復されるのは実行した場合だけで、日が空くと残るため手動削除の条件も添える</summary>
        private const string PseudoDeleteFailedMessage =
            "先取り行の削除に失敗しました（翌日に中間集計を実行すると当日の実データで置き換わりますが、実行しない日が挟まる場合は手動で削除してください）";

        protected DateTime TargetStartDay;

        protected ISQLiteCtrl _dbCtrlOverride;

        public TyukanAnalyze(DateTime targetStartDay, ISQLiteCtrl dbCtrl = null)
        {
            this.TargetStartDay = targetStartDay;
            _dbCtrlOverride = dbCtrl;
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

            // 先取り: 末尾の実日（例: 12/19）の 2:00 時点以降（実行時点まで）の窓を、
            // 翌日（例: 12/20）として nvapi から直接取得して Dailylog に登録し、calcTyukanRank
            // で合算する。12/20 行は「次の日のデータを先取りしたもの」なので、集計が終わったら
            // すぐ削除する（翌日の実データで上書きされるべきもの）。直接取得が失敗したら
            // 12/20 行は諦めて、実日までの（2:00 時点の）中間集計で続行する（Issue #58）。
            DateTime pseudoDate = this.targetDateList.Last().AddDays(1).Date;
            bool pseudoInserted = false;
            try
            {
                if (calcDailyRank(pseudoDate, CreatePseudoInput(pseudoDate), isPseudo: true))
                {
                    pseudoInserted = true;
                }
                else
                {
                    StatusLog.WriteLine("先取り分の取得または登録に失敗したため、実日分のみで中間集計します");
                }

                StatusLog.WriteLine("\n中間ランキングを集計しています...");
                if (!calcTyukanRank(out rakingList, pseudoInserted ? (DateTime?)pseudoDate : null))
                {
                    StatusLog.WriteLine("\n中間ランキング集計に失敗しました");
                    return false;
                }
            }
            finally
            {
                // 先取り行は calcTyukanRank で使った時点で用が終わるため、成功・失敗どちらでも残さない
                if (pseudoInserted)
                {
                    DeleteDailylogRows(pseudoDate);
                }
            }

            return true;
        }

        /// <summary>
        /// 先取り日の入力を作る。テストでは当日分の取得を HTTP なしのスタブに差し替える。
        /// </summary>
        protected virtual InputBase CreatePseudoInput(DateTime pseudoDate)
        {
            return new NvApiDailyReader(pseudoDate);
        }

        /// <summary>
        /// 実日の入力を作る。テストでは外部 JSON の取得をスタブに差し替える（当日再取得の検証用）。
        /// </summary>
        protected virtual InputBase CreateDailyInput(DateTime targetDate)
        {
            return new JsonReaderDaily(targetDate);
        }

        /// <summary>
        /// 先取り行（翌日として登録した行）を Dailylog から削除する。
        /// </summary>
        protected void DeleteDailylogRows(DateTime targetDate)
        {
            bool ownsDbCtrl = _dbCtrlOverride == null;
            ISQLiteCtrl dbCtrl = _dbCtrlOverride ?? new SQLiteCtrl();
            try
            {
                if (!dbCtrl.Open(DATASOURCE))
                {
                    StatusLog.WriteLine(PseudoDeleteFailedMessage);
                    return;
                }
                using (var aCmd = dbCtrl.Connection.CreateCommand())
                {
                    aCmd.CommandText = "DELETE FROM Dailylog WHERE 集計日 = @集計日";
                    aCmd.Parameters.Clear();
                    aCmd.Parameters.AddWithValue("@集計日", DateConvert.Time2String(targetDate, false));
                    aCmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                ErrLog.GetInstance().Write(ex);
                StatusLog.WriteLine(PseudoDeleteFailedMessage);
            }
            finally
            {
                if (ownsDbCtrl)
                {
                    dbCtrl.Dispose();
                }
            }
        }

        /// <summary>
        /// デイリーランキングを算出する
        /// </summary>
        /// <param name="targetDate"></param>
        /// <param name="rakingDailyList"></param>
        /// <returns></returns>
        protected bool calcTyukanRank(out List<Ranking> rakingList, DateTime? endDateOverride = null)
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
                        // 先取り行を合算するときは末尾を先取り日（翌日）に広げる
                        DateTime endDate = endDateOverride ?? this.targetDateList.Last();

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
        protected bool calcDailyRank(DateTime targetDate, InputBase input = null, bool isPseudo = false)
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

                        //実行結果の取得。過去日は既に登録済みなら使い回し、当日は常に再取得する。
                        //先取り行が残存した翌日の実日（当日）は、使い回すと実データが欠けたまま
                        //固定されるため、必ず JsonReaderDaily で取り直して置き換える（Issue #58）。
                        //先取り行（isPseudo）も既存チェックをせず常に登録する（集計後に削除するため残存は想定外）。
                        if (!isPseudo && targetDate.Date < DateTime.Today.Date)
                        {
                            using (var reader = aCmd.ExecuteReader())
                            {
                                if (reader.Read())
                                {
                                    //すでに集計済
                                    return true;
                                }
                            }
                        }

                        //集計していないので、集計する必要がある
                        //集計に必要なオプションを作成する
                        DateTime BaseDay = targetDate;
                        do {
                            BaseDay = BaseDay.AddDays(-1);

                        }//差分対象がメンテナンス日であればさらに一日さかのぼる 
                        while (rankOfficial.CheckMaintananceDay(BaseDay));

                        // 日次集計の使い捨てパイプライン。using で破棄する。
                        // なぜここでも閉じるか: 中身は現状資源を持たない SabunReader だけだが、
                        // 日別ループで繰り返し生成されるため、将来資源持ちが混ざっても積み上がらないようにするため。
                        // 実日は従来の JsonReaderDaily、先取り行は NvApiDailyReader を使う。
                        // SabunReader の基準日は targetDate の前日（メンテ日はさかのぼる）で、
                        // 先取り行では「当日（2:00 時点の LogOfficial）」から差分を取るため
                        // 実行時点までの窓になる（Issue #58）。
                        List<Ranking> rakingDailyList;
                        using (var dailyInput = new RankingAnalyze(
                            input ?? CreateDailyInput(targetDate),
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

                            // 先取り行の再登録時に前回分が残ると期間合計が二重計上になるため、
                            // 同一トランザクションで対象日行を置き換える（先取り行に加え、
                            // 当日再取得した実日行も既存行を消してから入れ直す。Issue #58）
                            aCmd.CommandText = "DELETE FROM Dailylog WHERE 集計日 = @集計日";
                            aCmd.Parameters.Clear();
                            aCmd.Parameters.AddWithValue("@集計日", DateConvert.Time2String(targetDate, false));
                            aCmd.ExecuteNonQuery();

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

                            aCmd.Parameters.AddWithValue("@集計日", DateConvert.Time2String(targetDate, false));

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
                            // 書き込み失敗を成功として返すと、先取りでは「登録できた」前提で
                            // 集計に進み案内も出ない。呼び出し側が失敗として扱えるよう false にする。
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
