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
    /// 実 DB（一時ファイル）とスタブ入力を使い、先取り差分のメモリ合算、失敗時に
    /// 実日分のみで続行すること、ON/OFF、実日行（過去日・当日）の使い回しを検証する。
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

            public TestTyukanAnalyze(DateTime startDay, ISQLiteCtrl dbCtrl = null, bool useRealtime = false)
                : base(startDay, dbCtrl, useRealtime)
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
            // 本番の Dailylog は BaselineDownloader.EnsureDailylogTable が作る列構成に合わせる
            // （本番コードに CREATE 経路があるのはベースライン復元時のみのため、テストは既存の
            // TestDbHelper.CreateDailylogTable を共有する）。主キーは本番コードの CREATE にない。
            using (var db = CreateDb("Dailylog.db"))
            {
                TestDbHelper.CreateDailylogTable(db);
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
        public void AnalyzeRank_RealtimeOn_PseudoSuccess_AddsDeltaInMemoryWithoutPseudoRow()
        {
            CreateDailylogDb();
            CreateLogOfficialDb();
            // 実日 2026-12-01 は既存行を使い回す
            InsertDailylogRow("20261201", "sm1", 10, 1, 2, 3);
            // 先取りの差分元（基底日 2026-12-01 の LogOfficial）
            InsertLogOfficialRow("20261201", "sm1", 40, 0, 0, 0);

            var pseudoInput = new FactoryInput(() => new List<Ranking>
            {
                MakeRanking("sm1", new DateTime(2026, 11, 1), 100, 10, 20, 30),
                // 実日に無い ID は先取り側の情報でそのまま追加される（投稿日が基準日以降なので差分対象外）
                MakeRanking("sm2", new DateTime(2026, 12, 1), 50, 5, 6, 7)
            });
            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 11, 25), null, useRealtime: true)
            {
                PseudoInput = pseudoInput
            };
            analyzer.SetTargetDates(new DateTime(2026, 12, 1));

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            var sm1 = rankings.Single(r => r.ID == "sm1");
            // 実日 10 + 先取り (100 - 40) = 70。差分がメモリ上で合算されることを確認する
            Assert.AreEqual(70L, sm1.CountPlay);
            Assert.AreEqual(11L, sm1.CountComment);
            Assert.AreEqual(22L, sm1.CountMyList);
            Assert.AreEqual(33L, sm1.CountLike);
            // 実日に無い ID も先取り分として結果に含まれる
            var sm2 = rankings.Single(r => r.ID == "sm2");
            Assert.AreEqual(50L, sm2.CountPlay);
            Assert.AreEqual(5L, sm2.CountComment);
            Assert.AreEqual(6L, sm2.CountMyList);
            Assert.AreEqual(7L, sm2.CountLike);
            // 先取り分は Dailylog に書かない（疑似日の行が作られない）
            Assert.AreEqual(0L, CountDailylogRows("20261202"));
            Assert.AreEqual(1L, CountDailylogRows("20261201"));
            Assert.IsFalse(_log.Lines.Any(l => l.Contains("先取り分の取得に失敗")));
        }

        [TestMethod]
        public void AnalyzeRank_RealtimeOn_PseudoFailure_KeepsRealDaysOnly()
        {
            CreateDailylogDb();
            CreateLogOfficialDb();
            InsertDailylogRow("20261201", "sm1", 10, 1, 2, 3);

            var pseudoInput = new FactoryInput(() => new List<Ranking>(), result: false);
            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 11, 25), null, useRealtime: true)
            {
                PseudoInput = pseudoInput
            };
            analyzer.SetTargetDates(new DateTime(2026, 12, 1));

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            var sm1 = rankings.Single(r => r.ID == "sm1");
            Assert.AreEqual(10L, sm1.CountPlay);
            Assert.AreEqual(1L, sm1.CountComment);
            Assert.AreEqual(2L, sm1.CountMyList);
            Assert.AreEqual(3L, sm1.CountLike);
            Assert.AreEqual(0L, CountDailylogRows("20261202"));
            Assert.IsTrue(_log.Lines.Any(l => l.Contains("先取り分の取得に失敗したため、実日分のみで中間集計します")));
        }

        [TestMethod]
        public void AnalyzeRank_RealtimeOff_DoesNotUsePseudoInput()
        {
            CreateDailylogDb();
            CreateLogOfficialDb();
            InsertDailylogRow("20261201", "sm1", 10, 1, 2, 3);

            var pseudoInput = new FactoryInput(() => new List<Ranking>
            {
                MakeRanking("sm2", new DateTime(2026, 12, 1), 50, 5, 6, 7)
            });
            // 既定（useRealtime 未指定）は OFF
            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 11, 25))
            {
                PseudoInput = pseudoInput
            };
            analyzer.SetTargetDates(new DateTime(2026, 12, 1));

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.AreEqual(0, pseudoInput.CallCount, "OFF のときは先取り入力を呼ばない");
            var sm1 = rankings.Single(r => r.ID == "sm1");
            Assert.AreEqual(10L, sm1.CountPlay);
            Assert.IsFalse(rankings.Any(r => r.ID == "sm2"));
            Assert.IsFalse(_log.Lines.Any(l => l.Contains("先取り分の取得に失敗")));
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
        public void AnalyzeRank_TodayRealDay_ReusesExistingRowWithoutRefetch()
        {
            // Issue #58 の再計算防止: 先取りを Dailylog に書かないため、当日行も既存行を使い回せる。
            CreateDailylogDb();
            CreateLogOfficialDb();
            string todayKey = DateConvert.Time2String(DateTime.Today, false);
            InsertDailylogRow(todayKey, "sm9", 999);

            var dailyInput = new FactoryInput(() => new List<Ranking>
            {
                MakeRanking("sm1", DateTime.Today, 500, 4, 5, 6)
            });
            var analyzer = new TestTyukanAnalyze(DateTime.Today, null, useRealtime: true)
            {
                DailyInput = dailyInput,
                PseudoInput = new FactoryInput(() => new List<Ranking>(), result: false)
            };
            analyzer.SetTargetDates(DateTime.Today);

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.AreEqual(0, dailyInput.CallCount, "当日行は既存行を使い回す（毎回取り直さない）");
            Assert.AreEqual(1L, CountDailylogRows(todayKey));
            var sm9 = rankings.Single(r => r.ID == "sm9");
            Assert.AreEqual(999L, sm9.CountPlay);
            Assert.IsFalse(rankings.Any(r => r.ID == "sm1"));
        }

        [TestMethod]
        public void AnalyzeRank_RemovesFutureDatedDailylogRows()
        {
            // 旧試作版の疑似行は末尾実日の翌日付で Dailylog に残ることがあった。
            // 実日は今日以前しか存在しないため、未来日付行は集計前に削除する。
            CreateDailylogDb();
            CreateLogOfficialDb();
            InsertDailylogRow("20261201", "sm1", 10, 1, 2, 3);
            string futureKey = DateConvert.Time2String(DateTime.Today.AddDays(1), false);
            InsertDailylogRow(futureKey, "smGhost", 999);
            Assert.AreEqual(1L, CountDailylogRows(futureKey));

            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 11, 25));
            analyzer.SetTargetDates(new DateTime(2026, 12, 1));

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.AreEqual(0L, CountDailylogRows(futureKey), "未来日付の残骸行は削除される");
            Assert.AreEqual(1L, CountDailylogRows("20261201"), "実日行は残る");
            var sm1 = rankings.Single(r => r.ID == "sm1");
            Assert.AreEqual(10L, sm1.CountPlay);
            Assert.IsFalse(rankings.Any(r => r.ID == "smGhost"));
        }

        [TestMethod]
        public void AnalyzeRank_TodayRealDay_WhenMissing_FetchesAndInserts()
        {
            CreateDailylogDb();
            CreateLogOfficialDb();
            string todayKey = DateConvert.Time2String(DateTime.Today, false);

            var dailyInput = new FactoryInput(() => new List<Ranking>
            {
                MakeRanking("sm1", DateTime.Today, 500, 4, 5, 6)
            });
            var analyzer = new TestTyukanAnalyze(DateTime.Today)
            {
                DailyInput = dailyInput
            };
            analyzer.SetTargetDates(DateTime.Today);

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.AreEqual(1, dailyInput.CallCount, "当日行が無ければ取得する");
            Assert.AreEqual(1L, CountDailylogRows(todayKey));
            var sm1 = rankings.Single(r => r.ID == "sm1");
            Assert.AreEqual(500L, sm1.CountPlay);
        }
    }
}
