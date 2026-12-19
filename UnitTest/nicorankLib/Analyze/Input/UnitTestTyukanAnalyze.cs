using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.Analyze.Input;
using nicorankLib.Analyze.model;
using nicorankLib.Util;
using UnitTest.Helpers;

namespace UnitTest.nicorankLib.Analyze.Input
{
    /// <summary>
    /// Issue #58: 中間集計の次日行先取り。
    /// 実 DB（一時ファイル）とスタブ入力を使い、先取り行の合算・削除、失敗時に
    /// 実日分のみで続行すること、過去日の使い回しと当日の再取得を検証する。
    /// </summary>
    [TestClass]
    public class UnitTestTyukanAnalyze
    {
        private const string ConfigXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
            + "<nicorank><RANK Num=\"20\" Tyouki=\"true\" /><RANKED Num=\"200\" />"
            + "<UserInfo Num=\"1000\" /><ICONDL_PATH>c:\\tmp</ICONDL_PATH>"
            + "<POINT><CALC_MYLIST>40</CALC_MYLIST><CALC_PLAY>1</CALC_PLAY>"
            + "<CALC_COMMENT>1</CALC_COMMENT><CALC_LIKE>10</CALC_LIKE></POINT>"
            + "<COMMENT_OFFSET Mode=\"2\" UnderLimit=\"0.01\" /><MYLIST_OFFSET Mode=\"1\" />"
            + "<PLAY_OFFSET Mode=\"2\" /><POINTALL_OFFSET Mode=\"0\" />"
            + "<SYSTEM><ResultCsv Code=\"0\" /><Thread Max=\"1\" />"
            + "<Download><NicoAPI Retry=\"20\" /><UserIcon Retry=\"1\" /></Download>"
            + "<URL_JSON_TARGET Url=\"https://example.invalid/{0}/{1}/\" />"
            + "</SYSTEM></nicorank>";

        private string _workDir;
        private string _savedDir;
        private CapturingStatusLogWriter _log;

        private class CapturingStatusLogWriter : IStatusLogWriter
        {
            public readonly List<string> Lines = new List<string>();

            public void Write(string log)
            {
                lock (Lines)
                {
                    Lines.Add(log);
                }
            }
        }

        /// <summary>AnalyzeRank に固定の Ranking を返すスタブ入力。Result=false で取得失敗を再現する</summary>
        private class FactoryInput : InputBase
        {
            private readonly Func<List<Ranking>> _factory;
            public bool Result;
            public int CallCount;

            public FactoryInput(Func<List<Ranking>> factory, bool result = true)
            {
                _factory = factory;
                Result = result;
            }

            public override bool AnalyzeRank(out List<Ranking> rankingList)
            {
                CallCount++;
                rankingList = Result ? _factory() : new List<Ranking>();
                return Result;
            }

            public override DateTime getAnalyzeDay()
            {
                return DateTime.Today;
            }

            public override void setAnalyzeDay(DateTime analyzeDay)
            {
            }
        }

        /// <summary>対象日を直接設定し、先取り・実日の入力をテスト用に差し替える</summary>
        private class TestTyukanAnalyze : TyukanAnalyze
        {
            public InputBase PseudoInput;
            public InputBase DailyInput;

            public TestTyukanAnalyze(DateTime startDay, ISQLiteCtrl dbCtrl = null) : base(startDay, dbCtrl)
            {
            }

            public void SetTargetDates(params DateTime[] dates)
            {
                targetDateList = dates.OrderBy(d => d.Date).ToList();
            }

            protected override InputBase CreatePseudoInput(DateTime pseudoDate)
            {
                return PseudoInput ?? base.CreatePseudoInput(pseudoDate);
            }

            protected override InputBase CreateDailyInput(DateTime targetDate)
            {
                return DailyInput ?? base.CreateDailyInput(targetDate);
            }

            public void DeletePseudoRows(DateTime date)
            {
                DeleteDailylogRows(date);
            }
        }

        /// <summary>DB を開けない状況を再現する（削除失敗時の案内を検証するため）</summary>
        private class OpenFailingDbCtrl : ISQLiteCtrl
        {
            public SqliteConnection Connection { get { return null; } }
            public bool IsOpen { get { return false; } }
            public bool Open(string sDataSource) { return false; }
            public bool OpenInMemory() { return false; }
            public bool Close() { return false; }
            public void Dispose() { }
        }

        [TestInitialize]
        public void Init()
        {
            TestConfigBuilder.LoadFromXmlString(ConfigXml);
            _workDir = Path.Combine(Path.GetTempPath(), "nicorank_tyukan_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_workDir, "DB"));
            _savedDir = Environment.CurrentDirectory;
            Environment.CurrentDirectory = _workDir;
            _log = new CapturingStatusLogWriter();
            StatusLog.SetLogWriter(_log);
        }

        [TestCleanup]
        public void Cleanup()
        {
            StatusLog.SetLogWriter(null);
            Environment.CurrentDirectory = _savedDir;
            try
            {
                if (Directory.Exists(_workDir))
                {
                    Directory.Delete(_workDir, true);
                }
            }
            catch
            {
            }
            TestConfigBuilder.ResetInstance();
        }

        private static ISQLiteCtrl CreateDb(string fileName)
        {
            string path = Path.Combine("DB", fileName);
            File.Create(path).Dispose();
            var db = new SQLiteCtrl();
            Assert.IsTrue(db.Open(path), "テスト用DBを開けること: " + path);
            return db;
        }

        private static void CreateDailylogDb()
        {
            using (var db = CreateDb("Dailylog.db"))
            using (var cmd = db.Connection.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE Dailylog (
    集計日 INTEGER,
    ID TEXT,
    タイトル TEXT,
    投稿日 INTEGER,
    再生時間 TEXT,
    総合順位 INTEGER,
    ポイント数 INTEGER,
    カテゴリランク INTEGER,
    カテゴリ TEXT,
    人気のタグ TEXT,
    再生ランク INTEGER,
    再生数 INTEGER,
    再生補正 NUMERIC,
    再生ポイント INTEGER,
    コメントランク INTEGER,
    コメント数 INTEGER,
    コメント補正 NUMERIC,
    コメントポイント INTEGER,
    マイリストランク INTEGER,
    マイリスト数 INTEGER,
    マイリスト補正 NUMERIC,
    マイリストポイント INTEGER,
    イメージパス TEXT,
    いいねランク INTEGER DEFAULT 0,
    いいね数 INTEGER DEFAULT 0,
    いいね補正 INTEGER DEFAULT 1,
    いいねポイント INTEGER DEFAULT 0,
    PRIMARY KEY(集計日, ID)
)";
                cmd.ExecuteNonQuery();
            }
        }

        private static void CreateLogOfficialDb()
        {
            using (var db = CreateDb("LogOfficial.db"))
            using (var cmd = db.Connection.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE Ranking (
    ID TEXT,
    集計日 INTEGER,
    再生数 INTEGER,
    コメント数 INTEGER,
    マイリスト数 INTEGER,
    人気のタグ TEXT,
    いいね数 INTEGER DEFAULT 0,
    PRIMARY KEY(ID, 集計日)
);
CREATE TABLE RankingDate (
    集計日 INTEGER,
    メンテナンス INTEGER DEFAULT 0,
    PRIMARY KEY(集計日)
);
CREATE TABLE DBVersion (Ver INTEGER);
CREATE TABLE SoHistory (ID TEXT PRIMARY KEY, 集計日 INTEGER, 再生数 INTEGER, コメント数 INTEGER, マイリスト数 INTEGER, いいね数 INTEGER);";
                cmd.ExecuteNonQuery();
            }
        }

        private static void InsertDailylogRow(string date, string id, long play, long comment = 0, long mylist = 0, long like = 0)
        {
            using (var db = new SQLiteCtrl())
            {
                Assert.IsTrue(db.Open(Path.Combine("DB", "Dailylog.db")));
                using (var cmd = db.Connection.CreateCommand())
                {
                    cmd.CommandText = @"
INSERT INTO Dailylog (集計日, ID, タイトル, 投稿日, 再生数, コメント数, マイリスト数, いいね数, カテゴリ, 人気のタグ, イメージパス)
VALUES (@集計日, @ID, @タイトル, @投稿日, @再生数, @コメント数, @マイリスト数, @いいね数, '', '[]', '')";
                    cmd.Parameters.AddWithValue("@集計日", date);
                    cmd.Parameters.AddWithValue("@ID", id);
                    cmd.Parameters.AddWithValue("@タイトル", "t-" + id);
                    cmd.Parameters.AddWithValue("@投稿日", "20260101000000");
                    cmd.Parameters.AddWithValue("@再生数", play);
                    cmd.Parameters.AddWithValue("@コメント数", comment);
                    cmd.Parameters.AddWithValue("@マイリスト数", mylist);
                    cmd.Parameters.AddWithValue("@いいね数", like);
                    cmd.ExecuteNonQuery();
                }
                db.Close();
            }
        }

        private static void InsertLogOfficialRow(string date, string id, long play, long comment = 0, long mylist = 0, long like = 0)
        {
            using (var db = new SQLiteCtrl())
            {
                Assert.IsTrue(db.Open(Path.Combine("DB", "LogOfficial.db")));
                using (var cmd = db.Connection.CreateCommand())
                {
                    cmd.CommandText = @"
INSERT INTO Ranking (ID, 集計日, 再生数, コメント数, マイリスト数, いいね数)
VALUES (@ID, @集計日, @再生数, @コメント数, @マイリスト数, @いいね数)";
                    cmd.Parameters.AddWithValue("@ID", id);
                    cmd.Parameters.AddWithValue("@集計日", date);
                    cmd.Parameters.AddWithValue("@再生数", play);
                    cmd.Parameters.AddWithValue("@コメント数", comment);
                    cmd.Parameters.AddWithValue("@マイリスト数", mylist);
                    cmd.Parameters.AddWithValue("@いいね数", like);
                    cmd.ExecuteNonQuery();
                }
                db.Close();
            }
        }

        private static long CountDailylogRows(string date)
        {
            using (var db = new SQLiteCtrl())
            {
                Assert.IsTrue(db.Open(Path.Combine("DB", "Dailylog.db")));
                using (var cmd = db.Connection.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM Dailylog WHERE 集計日 = @集計日";
                    cmd.Parameters.AddWithValue("@集計日", date);
                    long count = Convert.ToInt64(cmd.ExecuteScalar());
                    db.Close();
                    return count;
                }
            }
        }

        private static Ranking MakeRanking(string id, DateTime registeredAt, long play, long comment, long mylist, long like)
        {
            return new Ranking
            {
                ID = id,
                Title = "t-" + id,
                Date = registeredAt,
                CountPlay = play,
                CountComment = comment,
                CountMyList = mylist,
                CountLike = like,
                Category = "テスト",
            };
        }

        [TestMethod]
        public void AnalyzeRank_PseudoSuccess_AddsDeltaToSumAndDeletesPseudoRow()
        {
            CreateDailylogDb();
            CreateLogOfficialDb();
            // 実日 2026-12-01 は既存行を使い回す
            InsertDailylogRow("20261201", "sm1", 10, 1, 2, 3);
            // 先取りの差分元（基底日 2026-12-01 の LogOfficial）
            InsertLogOfficialRow("20261201", "sm1", 40, 0, 0, 0);

            var pseudoInput = new FactoryInput(() => new List<Ranking>
            {
                MakeRanking("sm1", new DateTime(2026, 11, 1), 100, 10, 20, 30)
            });
            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 11, 25)) { PseudoInput = pseudoInput };
            analyzer.SetTargetDates(new DateTime(2026, 12, 1));

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            var sm1 = rankings.Single(r => r.ID == "sm1");
            // 実日 10 + 先取り (100 - 40) = 70。差分が合算されることを確認する
            Assert.AreEqual(70L, sm1.CountPlay);
            Assert.AreEqual(11L, sm1.CountComment);
            Assert.AreEqual(22L, sm1.CountMyList);
            Assert.AreEqual(33L, sm1.CountLike);
            // 先取り行は集計後に削除されている
            Assert.AreEqual(0L, CountDailylogRows("20261202"));
            Assert.IsFalse(_log.Lines.Any(l => l.Contains("先取り分の取得または登録に失敗")));
        }

        [TestMethod]
        public void AnalyzeRank_PseudoFailure_KeepsRealDaysOnlyAndLeavesNoPseudoRow()
        {
            CreateDailylogDb();
            CreateLogOfficialDb();
            InsertDailylogRow("20261201", "sm1", 10, 1, 2, 3);

            var pseudoInput = new FactoryInput(() => new List<Ranking>(), result: false);
            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 11, 25)) { PseudoInput = pseudoInput };
            analyzer.SetTargetDates(new DateTime(2026, 12, 1));

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            var sm1 = rankings.Single(r => r.ID == "sm1");
            Assert.AreEqual(10L, sm1.CountPlay);
            Assert.AreEqual(0L, CountDailylogRows("20261202"));
            Assert.IsTrue(_log.Lines.Any(l => l.Contains("先取り分の取得または登録に失敗したため、実日分のみで中間集計します")));
        }

        [TestMethod]
        public void AnalyzeRank_PastRealDay_ReusesExistingRowWithoutRefetch()
        {
            CreateDailylogDb();
            CreateLogOfficialDb();
            InsertDailylogRow("20261201", "sm9", 999);

            var dailyInput = new FactoryInput(() => new List<Ranking>
            {
                MakeRanking("sm1", new DateTime(2026, 11, 1), 500, 0, 0, 0)
            });
            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 11, 25))
            {
                PseudoInput = new FactoryInput(() => new List<Ranking>(), result: false),
                DailyInput = dailyInput
            };
            analyzer.SetTargetDates(new DateTime(2026, 12, 1));

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.AreEqual(0, dailyInput.CallCount, "過去日は既存行を使い回すため再取得しない");
            var sm9 = rankings.Single(r => r.ID == "sm9");
            Assert.AreEqual(999L, sm9.CountPlay);
        }

        [TestMethod]
        public void AnalyzeRank_TodayRealDay_RefetchesAndReplacesExistingRow()
        {
            CreateDailylogDb();
            CreateLogOfficialDb();
            string todayKey = DateConvert.Time2String(DateTime.Today, false);
            InsertDailylogRow(todayKey, "sm9", 999);

            var dailyInput = new FactoryInput(() => new List<Ranking>
            {
                MakeRanking("sm1", DateTime.Today, 500, 4, 5, 6)
            });
            var analyzer = new TestTyukanAnalyze(DateTime.Today)
            {
                DailyInput = dailyInput,
                PseudoInput = new FactoryInput(() => new List<Ranking>(), result: false)
            };
            analyzer.SetTargetDates(DateTime.Today);

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.AreEqual(1, dailyInput.CallCount, "当日は既存行があっても取り直す");
            Assert.AreEqual(1L, CountDailylogRows(todayKey), "当日行は取り直した内容で置き換わる");
            var sm1 = rankings.Single(r => r.ID == "sm1");
            Assert.AreEqual(500L, sm1.CountPlay);
            Assert.IsFalse(rankings.Any(r => r.ID == "sm9"), "古い当日行の動画は残らない");
        }

        [TestMethod]
        public void DeleteDailylogRows_WhenDbCannotOpen_LogsMessageAndDoesNotThrow()
        {
            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 11, 25), new OpenFailingDbCtrl());

            analyzer.DeletePseudoRows(new DateTime(2026, 12, 2));

            Assert.IsTrue(_log.Lines.Any(l => l.Contains("先取り行の削除に失敗しました")));
            Assert.IsTrue(_log.Lines.Any(l => l.Contains("手動で削除")));
        }
    }
}
