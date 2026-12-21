using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.Analyze.Input;
using nicorankLib.Analyze.Json;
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
            public Func<DateTime, InputBase> DailyInputFactory;
            public DateTime? CalendarToday;
            public DateTime? LastPseudoDate;

            public TestTyukanAnalyze(DateTime startDay, ISQLiteCtrl dbCtrl = null, bool useRealtime = false)
                : base(startDay, dbCtrl, useRealtime)
            {
            }

            public void SetTargetDates(params DateTime[] dates)
            {
                targetDateList = dates.OrderBy(d => d.Date).ToList();
            }

            public void RebuildTargetDates(DateTime analyzeDay)
            {
                setAnalyzeDay(analyzeDay);
            }

            public List<DateTime> TargetDates => targetDateList.ToList();

            protected override DateTime GetCalendarToday()
            {
                return CalendarToday ?? base.GetCalendarToday();
            }

            protected override InputBase CreatePseudoInput(DateTime pseudoDate)
            {
                LastPseudoDate = pseudoDate;
                return PseudoInput ?? base.CreatePseudoInput(pseudoDate);
            }

            protected override InputBase CreateDailyInput(DateTime targetDate)
            {
                if (DailyInputFactory != null)
                {
                    return DailyInputFactory(targetDate);
                }
                return DailyInput ?? base.CreateDailyInput(targetDate);
            }
        }

        /// <summary>
        /// file_name_list.json の取得結果（404/通信エラー）を再現する日次入力。
        /// JsonReaderBase を継承して実際の失敗状態保持（LastFileListStatus/LastFailureDetail）も通す。
        /// </summary>
        private class StubFileListReader : JsonReaderBase
        {
            private readonly TxtDownloadStatus _status;
            private readonly bool _ok;

            public StubFileListReader(DateTime analyzeDay, TxtDownloadStatus status, bool ok = false)
                : base(analyzeDay)
            {
                _status = status;
                _ok = ok;
            }

            protected override string calcJsonTarget()
            {
                return JsonReaderBase.BuildJsonTargetURL("daily", this.AnalyzeDay);
            }

            protected override bool TryDownloadText(string url, out string text, out TxtDownloadStatus status)
            {
                text = null;
                status = _status;
                return _ok;
            }

            public override void setAnalyzeDay(DateTime analyzeDay)
            {
                this.calcAnalyzeDay = analyzeDay;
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

        private static void InsertRankingDate(string date, bool maintenance)
        {
            using (var db = new SQLiteCtrl())
            {
                Assert.IsTrue(db.Open(Path.Combine("DB", "LogOfficial.db")));
                using (var cmd = db.Connection.CreateCommand())
                {
                    cmd.CommandText = @"INSERT OR REPLACE INTO RankingDate (集計日, メンテナンス) VALUES (@集計日, @メンテナンス)";
                    cmd.Parameters.AddWithValue("@集計日", long.Parse(date));
                    cmd.Parameters.AddWithValue("@メンテナンス", maintenance ? 1 : 0);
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

        [TestMethod]
        public void AnalyzeRank_Today404_SkipsTodayAndAggregatesPreviousDay()
        {
            // Issue #59: 当日のデイリー JSON が 404（未更新）なら、当日を除いて前日までで成功する。
            CreateDailylogDb();
            CreateLogOfficialDb();
            InsertDailylogRow("20261220", "sm1", 10, 1, 2, 3);
            var today = new DateTime(2026, 12, 21);

            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 12, 14))
            {
                CalendarToday = today,
                DailyInput = new StubFileListReader(today, TxtDownloadStatus.NotFound),
            };
            analyzer.SetTargetDates(new DateTime(2026, 12, 20), today);

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.IsNull(analyzer.LastFailureDetail);
            var sm1 = rankings.Single(r => r.ID == "sm1");
            Assert.AreEqual(10L, sm1.CountPlay);
            Assert.AreEqual(0L, CountDailylogRows("20261221"), "未更新の当日は Dailylog に書かない");
            Assert.AreEqual(1L, CountDailylogRows("20261220"));
            Assert.IsTrue(_log.Lines.Any(l => l.Contains("まだ更新されていない") && l.Contains("この日を除いて集計します")));
            Assert.IsFalse(_log.Lines.Any(l => l.Contains("デイリーランキング集計に失敗しました")));
            Assert.IsFalse(File.Exists(Path.Combine(_workDir, "nicorankerr.log")),
                "当日未更新は正常なフォールバックなのでエラーログを作らない");
        }

        [TestMethod]
        public void AnalyzeRank_Today404_WithRealtime_PrefetchesTodayAsNextDay()
        {
            // 当日を除いた後の末尾実日は12/20。先取り日は12/21になり、12/20 2:00→実行時点の差分が合算される。
            CreateDailylogDb();
            CreateLogOfficialDb();
            InsertDailylogRow("20261220", "sm1", 10, 1, 2, 3);
            InsertLogOfficialRow("20261220", "sm1", 40, 0, 0, 0);
            var today = new DateTime(2026, 12, 21);

            var pseudoInput = new FactoryInput(() => new List<Ranking>
            {
                MakeRanking("sm1", new DateTime(2026, 11, 1), 100, 10, 20, 30)
            });
            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 12, 14), null, useRealtime: true)
            {
                CalendarToday = today,
                DailyInput = new StubFileListReader(today, TxtDownloadStatus.NotFound),
                PseudoInput = pseudoInput,
            };
            analyzer.SetTargetDates(new DateTime(2026, 12, 20), today);

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.AreEqual(today, analyzer.LastPseudoDate, "スキップ後の先取り日は末尾実日+1（当日）");
            var sm1 = rankings.Single(r => r.ID == "sm1");
            Assert.AreEqual(70L, sm1.CountPlay);
            Assert.AreEqual(11L, sm1.CountComment);
            Assert.AreEqual(22L, sm1.CountMyList);
            Assert.AreEqual(33L, sm1.CountLike);
            Assert.AreEqual(0L, CountDailylogRows("20261221"));
            Assert.IsTrue(_log.Lines.Any(l => l.Contains("まだ更新されていない")));
        }

        [TestMethod]
        public void AnalyzeRank_TodayCommunicationFailure_DoesNotFallBack()
        {
            // 404 以外（通信エラー等）は更新有無を確認できないため、当日をスキップせず失敗にする
            CreateDailylogDb();
            CreateLogOfficialDb();
            InsertDailylogRow("20261220", "sm1", 10, 1, 2, 3);
            var today = new DateTime(2026, 12, 21);

            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 12, 14))
            {
                CalendarToday = today,
                DailyInput = new StubFileListReader(today, TxtDownloadStatus.Failed),
            };
            analyzer.SetTargetDates(new DateTime(2026, 12, 20), today);

            bool ok = analyzer.AnalyzeRank(out _);

            Assert.IsFalse(ok);
            StringAssert.Contains(analyzer.LastFailureDetail, "2026/12/21");
            StringAssert.Contains(analyzer.LastFailureDetail, "Failed");
            Assert.IsTrue(_log.Lines.Any(l => l.Contains("デイリーランキング集計に失敗しました")));
            Assert.IsFalse(_log.Lines.Any(l => l.Contains("この日を除いて集計します")));
        }

        [TestMethod]
        public void AnalyzeRank_PastDay404_FailsWithReason()
        {
            // 過去日（フォールバック先を含む）の404は、欠けを隠さず失敗にして理由を保持する
            CreateDailylogDb();
            CreateLogOfficialDb();
            var today = new DateTime(2026, 12, 21);

            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 12, 14))
            {
                CalendarToday = today,
                DailyInput = new StubFileListReader(new DateTime(2026, 12, 20), TxtDownloadStatus.NotFound),
            };
            analyzer.SetTargetDates(new DateTime(2026, 12, 20));

            bool ok = analyzer.AnalyzeRank(out _);

            Assert.IsFalse(ok);
            StringAssert.Contains(analyzer.LastFailureDetail, "2026/12/20");
            StringAssert.Contains(analyzer.LastFailureDetail, "NotFound");
            Assert.IsFalse(_log.Lines.Any(l => l.Contains("この日を除いて集計します")));
        }

        [TestMethod]
        public void AnalyzeRank_Today404_OnlyDay_RealtimeOff_FailsWithDiagnosticDetail()
        {
            // 対象日が未公開の当日のみ（例: 火曜0時台に先週基準日が前日月曜の既定のまま）のときは、
            // 実効0日で失敗する。ダイアログとログで原因・対処が分かるよう、基準日・対象期間・
            // 404 の URL/状態・対処方法を LastFailureDetail に含める（Issue #59）。
            CreateDailylogDb();
            CreateLogOfficialDb();
            var today = new DateTime(2026, 12, 22);
            var baseDay = new DateTime(2026, 12, 21);

            var analyzer = new TestTyukanAnalyze(baseDay)
            {
                CalendarToday = today,
                DailyInput = new StubFileListReader(today, TxtDownloadStatus.NotFound),
            };
            analyzer.SetTargetDates(today);

            bool ok = analyzer.AnalyzeRank(out _);

            Assert.IsFalse(ok);
            StringAssert.Contains(analyzer.LastFailureDetail, "集計対象のデイリーランキングがありません");
            StringAssert.Contains(analyzer.LastFailureDetail, "2026/12/22");
            StringAssert.Contains(analyzer.LastFailureDetail, "先週基準日: 2026/12/21");
            StringAssert.Contains(analyzer.LastFailureDetail, "対象期間: 2026/12/22〜2026/12/22");
            StringAssert.Contains(analyzer.LastFailureDetail, "daily/2026-12-22/file_name_list.json");
            StringAssert.Contains(analyzer.LastFailureDetail, "NotFound");
            StringAssert.Contains(analyzer.LastFailureDetail, "先週基準日を前の月曜（2026/12/14）に変更");
            StringAssert.Contains(analyzer.LastFailureDetail, "リアルタイム集計はOFFのため");
            Assert.IsTrue(_log.Lines.Any(l => l.Contains("先週基準日: 2026/12/21")),
                "StatusLog にも同じ診断詳細を出す");
        }

        [TestMethod]
        public void AnalyzeRank_Today404_OnlyDay_RealtimeOn_PrefetchesTodayAndSucceeds()
        {
            // リアルタイム集計 ON なら実日0日でも、スキップした当日を先取り日として
            // nvapi から直接取得した差分だけで中間集計できる（Issue #59）。
            CreateDailylogDb();
            CreateLogOfficialDb();
            var today = new DateTime(2026, 12, 22);
            var baseDay = new DateTime(2026, 12, 21);
            InsertLogOfficialRow("20261221", "sm1", 40, 0, 0, 0);

            var pseudoInput = new FactoryInput(() => new List<Ranking>
            {
                MakeRanking("sm1", new DateTime(2026, 11, 1), 100, 10, 20, 30)
            });
            var analyzer = new TestTyukanAnalyze(baseDay, null, useRealtime: true)
            {
                CalendarToday = today,
                DailyInput = new StubFileListReader(today, TxtDownloadStatus.NotFound),
                PseudoInput = pseudoInput,
            };
            analyzer.SetTargetDates(today);

            bool ok = analyzer.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.IsNull(analyzer.LastFailureDetail);
            Assert.AreEqual(today, analyzer.LastPseudoDate, "実日0日ではスキップした当日を先取り日にする");
            Assert.AreEqual(1, pseudoInput.CallCount);
            var sm1 = rankings.Single(r => r.ID == "sm1");
            Assert.AreEqual(60L, sm1.CountPlay, "先取り差分（100 - LogOfficial 40）が結果になる");
            Assert.AreEqual(10L, sm1.CountComment);
            Assert.AreEqual(20L, sm1.CountMyList);
            Assert.AreEqual(30L, sm1.CountLike);
            Assert.AreEqual(0L, CountDailylogRows("20261222"), "先取り分は Dailylog に書かない");
            Assert.IsTrue(_log.Lines.Any(l => l.Contains("リアルタイム集計で先取りします")));
            Assert.IsFalse(File.Exists(Path.Combine(_workDir, "nicorankerr.log")),
                "先取り成功ならエラーログを作らない");
        }

        [TestMethod]
        public void AnalyzeRank_Today404_OnlyDay_RealtimeOn_PrefetchFailure_FailsWithDetail()
        {
            // 実日0日で先取りも失敗した場合は集計できるデータが無いため失敗にする。
            // 「実日分のみで中間集計します」は実日があるときの案内なので出さず、理由を保持する。
            CreateDailylogDb();
            CreateLogOfficialDb();
            var today = new DateTime(2026, 12, 22);
            var baseDay = new DateTime(2026, 12, 21);

            var pseudoInput = new FactoryInput(() => new List<Ranking>(), result: false);
            var analyzer = new TestTyukanAnalyze(baseDay, null, useRealtime: true)
            {
                CalendarToday = today,
                DailyInput = new StubFileListReader(today, TxtDownloadStatus.NotFound),
                PseudoInput = pseudoInput,
            };
            analyzer.SetTargetDates(today);

            bool ok = analyzer.AnalyzeRank(out _);

            Assert.IsFalse(ok);
            Assert.AreEqual(1, pseudoInput.CallCount);
            StringAssert.Contains(analyzer.LastFailureDetail, "集計対象のデイリーランキングがありません");
            StringAssert.Contains(analyzer.LastFailureDetail, "先週基準日: 2026/12/21");
            StringAssert.Contains(analyzer.LastFailureDetail, "daily/2026-12-22/file_name_list.json");
            StringAssert.Contains(analyzer.LastFailureDetail, "先取り分取得にも失敗");
            StringAssert.Contains(analyzer.LastFailureDetail, "先週基準日を前の月曜（2026/12/14）に変更");
            Assert.IsFalse(_log.Lines.Any(l => l.Contains("実日分のみで中間集計します")),
                "実日0日で実日分のみの案内は出さない");
        }

        [TestMethod]
        public void SetAnalyzeDay_TargetList_ExcludesMaintenanceWithoutTimeThreshold()
        {
            // 時刻に関係なく対象日を組み立て、メンテナンス日だけを除く（旧 CheckAnalyzeTime の誤用を撤去）
            CreateDailylogDb();
            CreateLogOfficialDb();
            InsertRankingDate("20261218", maintenance: true);

            var analyzer = new TestTyukanAnalyze(new DateTime(2026, 12, 14));
            analyzer.RebuildTargetDates(new DateTime(2026, 12, 21));

            CollectionAssert.AreEqual(
                new[]
                {
                    new DateTime(2026, 12, 15),
                    new DateTime(2026, 12, 16),
                    new DateTime(2026, 12, 17),
                    new DateTime(2026, 12, 19),
                    new DateTime(2026, 12, 20),
                    new DateTime(2026, 12, 21),
                },
                analyzer.TargetDates);
        }
    }
}
