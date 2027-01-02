using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.Analyze.Input;
using nicorankLib.Analyze.model;
using nicorankLib.SnapShot;
using nicorankLib.Util;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace UnitTest.nicorankLib.Analyze.Input
{
    [TestClass]
    public class UnitTestTagRankAnalyze
    {
        private class StubTagRankAnalyze : TagRankAnalyze
        {
            public string CountJson;
            public readonly Dictionary<long, string> Pages = new Dictionary<long, string>();
            /// <summary>件数取得の応答を429にする残り回数。本文429の再試行を検証する。</summary>
            public int CountTooManyRequestsCount;
            public readonly List<long> RequestedOffsets = new List<long>();
            public readonly List<TimeSpan> RetryDelays = new List<TimeSpan>();

            private const string TooManyRequestsJson =
                "{\"meta\":{\"status\":429,\"totalCount\":0,\"errorCode\":\"TOO_MANY_REQUESTS\",\"errorMessage\":\"too many concurrent requests. please retry later\"},\"data\":[]}";

            public StubTagRankAnalyze(TagSearchQuery query)
                : base(new DateTime(2024, 1, 1), query)
            {
            }

            protected override bool DownloadText(string url, out string text, out TxtDownloadStatus status)
            {
                if (url.Contains("_limit=0"))
                {
                    if (CountTooManyRequestsCount > 0)
                    {
                        CountTooManyRequestsCount--;
                        text = TooManyRequestsJson;
                        status = TxtDownloadStatus.Success;
                        return true;
                    }
                    text = CountJson;
                    status = CountJson != null ? TxtDownloadStatus.Success : TxtDownloadStatus.Failed;
                    return CountJson != null;
                }
                var match = Regex.Match(url, "_offset=(\\d+)");
                long offset = match.Success ? long.Parse(match.Groups[1].Value) : 0;
                RequestedOffsets.Add(offset);
                if (Pages.TryGetValue(offset, out text))
                {
                    status = TxtDownloadStatus.Success;
                    return true;
                }
                text = null;
                status = TxtDownloadStatus.Failed;
                return false;
            }

            protected override void SleepBeforeRetry(TimeSpan delay)
            {
                RetryDelays.Add(delay);
            }
        }

        private static string CountJson(long total)
        {
            return "{\"meta\":{\"status\":200,\"totalCount\":" + total + "},\"data\":[]}";
        }

        private static string PageJson(long total, params string[] ids)
        {
            var data = new List<string>();
            foreach (var id in ids)
            {
                data.Add("{\"contentId\":\"" + id + "\",\"commentCounter\":1,\"viewCounter\":2,\"mylistCounter\":3,\"likeCounter\":4}");
            }
            return "{\"meta\":{\"status\":200,\"totalCount\":" + total + "},\"data\":[" + string.Join(",", data) + "]}";
        }

        private static TagSearchQuery Query(string condition)
        {
            return new TagSearchQuery() { TagCondition = condition };
        }

        [TestMethod]
        public void GetTotalCount_ReturnsCount()
        {
            var analyzer = new StubTagRankAnalyze(Query("A")) { CountJson = CountJson(250) };

            bool ok = analyzer.GetTotalCount(out long total);

            Assert.IsTrue(ok);
            Assert.AreEqual(250, total);
        }

        [TestMethod]
        public void AnalyzeRank_DedupesIdsAcrossPages()
        {
            var analyzer = new StubTagRankAnalyze(Query("A&B|C*")) { CountJson = CountJson(250) };
            analyzer.Pages[0] = PageJson(250, "sm2", "sm1");
            analyzer.Pages[100] = PageJson(250, "sm2", "sm3");
            analyzer.Pages[200] = PageJson(250, "sm3");

            bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

            Assert.IsTrue(ok);
            Assert.AreEqual(3, list.Count);
            Assert.AreEqual("sm1", list[0].ID);
            Assert.AreEqual("sm2", list[1].ID);
            Assert.AreEqual("sm3", list[2].ID);
        }

        [TestMethod]
        public void AnalyzeRank_RequestsPagesInOffsetOrder()
        {
            var analyzer = new StubTagRankAnalyze(Query("A")) { CountJson = CountJson(250) };
            analyzer.Pages[0] = PageJson(250, "sm1");
            analyzer.Pages[100] = PageJson(250, "sm2");
            analyzer.Pages[200] = PageJson(250, "sm3");

            bool ok = analyzer.AnalyzeRank(out _);

            Assert.IsTrue(ok);
            // 直列化により offset 昇順で1回ずつ取得されること（Issue #57）
            CollectionAssert.AreEqual(new long[] { 0, 100, 200 }, analyzer.RequestedOffsets);
        }

        [TestMethod]
        public void GetTotalCount_MetaTooManyRequests_RetriesAndSucceeds()
        {
            var analyzer = new StubTagRankAnalyze(Query("A"))
            {
                CountJson = CountJson(10),
                CountTooManyRequestsCount = 1
            };

            bool ok = analyzer.GetTotalCount(out long total);

            Assert.IsTrue(ok);
            Assert.AreEqual(10, total);
            Assert.AreEqual(1, analyzer.RetryDelays.Count);
            Assert.IsTrue(analyzer.RetryDelays[0] > TimeSpan.Zero);
        }

        [TestMethod]
        public void GetTotalCount_MetaTooManyRequestsPersistent_ReturnsFalse()
        {
            var analyzer = new StubTagRankAnalyze(Query("A"))
            {
                CountJson = CountJson(10),
                CountTooManyRequestsCount = 10
            };

            bool ok = analyzer.GetTotalCount(out long total);

            Assert.IsFalse(ok);
            Assert.AreEqual(0, total);
            // 3回試行して2回待機する（無限ループしない）
            Assert.AreEqual(2, analyzer.RetryDelays.Count);
        }

        [TestMethod]
        public void AnalyzeRank_OverLimit_ReturnsFalse()
        {
            var analyzer = new StubTagRankAnalyze(Query("A")) { CountJson = CountJson(50001) };

            bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

            Assert.IsFalse(ok);
            Assert.AreEqual(0, list.Count);
        }

        [TestMethod]
        public void AnalyzeRank_CountFails_ReturnsFalse()
        {
            var analyzer = new StubTagRankAnalyze(Query("A")) { CountJson = null };

            bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

            Assert.IsFalse(ok);
        }

        [TestMethod]
        public void AnalyzeRank_InvalidCondition_ReturnsFalse()
        {
            var analyzer = new StubTagRankAnalyze(Query("")) { CountJson = CountJson(10) };

            bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

            Assert.IsFalse(ok);
        }

        [TestMethod]
        public void AnalyzeRank_PageFails_ReturnsFalse()
        {
            var analyzer = new StubTagRankAnalyze(Query("A")) { CountJson = CountJson(100) };
            // ページ応答なし → リトライ上限で失敗

            bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

            Assert.IsFalse(ok);
        }

        [TestMethod]
        public void AnalyzeRank_NullQuery_ReturnsFalse()
        {
            var analyzer = new StubTagRankAnalyze(null);

            Assert.IsFalse(analyzer.AnalyzeRank(out List<Ranking> list));
            Assert.AreEqual(0, list.Count);
            Assert.IsFalse(analyzer.GetTotalCount(out long total));
            Assert.AreEqual(0, total);
        }

        [TestMethod]
        public void AnalyzeRank_FillsLiveCounters()
        {
            var analyzer = new StubTagRankAnalyze(Query("A")) { CountJson = CountJson(200) };
            analyzer.Pages[0] = PageJson(200, "sm2", "sm1");
            analyzer.Pages[100] = PageJson(200, "sm2", "sm3");

            bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

            Assert.IsTrue(ok);
            Assert.AreEqual(3, analyzer.LiveCounters.Count);
            Assert.AreEqual(2, analyzer.LiveCounters["sm1"].CountPlay);
            Assert.AreEqual(1, analyzer.LiveCounters["sm1"].CountComment);
            Assert.AreEqual(3, analyzer.LiveCounters["sm1"].CountMylist);
            Assert.AreEqual(4, analyzer.LiveCounters["sm1"].CountLike);
        }

        private static string WriteTempNgList(params string[] ids)
        {
            string path = Path.Combine(Path.GetTempPath(), "nicorank_t061_" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(path, string.Join("\r\n", ids) + "\r\n");
            return path;
        }

        [TestMethod]
        public void AnalyzeRank_NgList_ExcludesMatchingIdsFromListAndLiveCounters()
        {
            string ngPath = WriteTempNgList("sm2");
            try
            {
                var query = Query("A");
                query.NgListPath = ngPath;
                var analyzer = new StubTagRankAnalyze(query) { CountJson = CountJson(200) };
                analyzer.Pages[0] = PageJson(200, "sm1", "sm2");
                analyzer.Pages[100] = PageJson(200, "sm3");

                bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

                Assert.IsTrue(ok);
                Assert.AreEqual(2, list.Count);
                Assert.AreEqual("sm1", list[0].ID);
                Assert.AreEqual("sm3", list[1].ID);
                // Live系Readerが集計値に使うLiveCountersにもNG動画を入れない
                Assert.AreEqual(2, analyzer.LiveCounters.Count);
                Assert.IsFalse(analyzer.LiveCounters.ContainsKey("sm2"));
            }
            finally
            {
                File.Delete(ngPath);
            }
        }

        [TestMethod]
        public void AnalyzeRank_NgListMissingFile_ReturnsFalseBeforeRequests()
        {
            string ngPath = Path.Combine(Path.GetTempPath(), "nicorank_t061_missing_" + Guid.NewGuid().ToString("N") + ".txt");
            var query = Query("A");
            query.NgListPath = ngPath;
            var analyzer = new StubTagRankAnalyze(query) { CountJson = CountJson(200) };

            bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

            Assert.IsFalse(ok);
            Assert.AreEqual(0, list.Count);
            // NGリストが読めない場合は検索APIへ進まない（除外できないまま集計しない）
            Assert.AreEqual(0, analyzer.RequestedOffsets.Count);
        }

        [TestMethod]
        public void AnalyzeRank_NgListIsCaseSensitive_DoesNotExcludeDifferentCase()
        {
            string ngPath = WriteTempNgList("SM2");
            try
            {
                var query = Query("A");
                query.NgListPath = ngPath;
                var analyzer = new StubTagRankAnalyze(query) { CountJson = CountJson(200) };
                analyzer.Pages[0] = PageJson(200, "sm1", "sm2");
                analyzer.Pages[100] = PageJson(200, "sm3");

                bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

                Assert.IsTrue(ok);
                // APIのcontentIdは小文字表記。大文字混在のNG IDは一致せず除外されない（大文字小文字区別の仕様）
                Assert.AreEqual(3, list.Count);
                Assert.IsTrue(analyzer.LiveCounters.ContainsKey("sm2"));
            }
            finally
            {
                File.Delete(ngPath);
            }
        }

        [TestMethod]
        public void AnalyzeRank_EmptyNgListPath_DoesNotExclude()
        {
            var analyzer = new StubTagRankAnalyze(Query("A")) { CountJson = CountJson(200) };
            analyzer.Pages[0] = PageJson(200, "sm1", "sm2");
            analyzer.Pages[100] = PageJson(200, "sm3");

            bool ok = analyzer.AnalyzeRank(out List<Ranking> list);

            Assert.IsTrue(ok);
            Assert.AreEqual(3, list.Count);
            Assert.AreEqual(3, analyzer.LiveCounters.Count);
        }
    }
}
