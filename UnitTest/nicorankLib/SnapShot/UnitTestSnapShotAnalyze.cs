using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.SnapShot;
using nicorankLib.Util;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace UnitTest.nicorankLib.SnapShot
{
    /// <summary>
    /// SnapShotAnalyze の直列ページング・重複offset解消・429再試行・失敗伝播のテスト（Issue #57）。
    /// 実HTTPは使わず、DownloadText と SleepBeforeRetry を差し替えて検証する。
    /// </summary>
    [TestClass]
    public class UnitTestSnapShotAnalyze
    {
        private class StubSnapShotAnalyze : SnapShotAnalyze
        {
            public string CountJson;
            public readonly Dictionary<long, string> Pages = new Dictionary<long, string>();
            public readonly List<long> RequestedOffsets = new List<long>();
            public readonly List<TimeSpan> RetryDelays = new List<TimeSpan>();
            public long FailOffset = -1;
            public long TooManyRequestsOffset = -1;
            public int TooManyRequestsCount;

            private const string TooManyRequestsJson =
                "{\"meta\":{\"status\":429,\"totalCount\":0,\"errorCode\":\"TOO_MANY_REQUESTS\",\"errorMessage\":\"too many concurrent requests. please retry later\"},\"data\":[]}";

            protected override bool DownloadText(string url, out string text, out TxtDownloadStatus status)
            {
                if (url.Contains("_limit=0"))
                {
                    text = CountJson;
                    status = CountJson != null ? TxtDownloadStatus.Success : TxtDownloadStatus.Failed;
                    return CountJson != null;
                }

                var match = Regex.Match(url, "_offset=(\\d+)");
                long offset = match.Success ? long.Parse(match.Groups[1].Value) : 0;
                RequestedOffsets.Add(offset);

                if (offset == FailOffset)
                {
                    text = null;
                    status = TxtDownloadStatus.Failed;
                    return false;
                }
                if (offset == TooManyRequestsOffset && TooManyRequestsCount > 0)
                {
                    TooManyRequestsCount--;
                    text = TooManyRequestsJson;
                    status = TxtDownloadStatus.Success;
                    return true;
                }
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

        private static string PageJson(long total, string id)
        {
            return "{\"meta\":{\"status\":200,\"totalCount\":" + total + "}," +
                "\"data\":[{\"contentId\":\"" + id + "\",\"commentCounter\":1,\"viewCounter\":2,\"mylistCounter\":3,\"likeCounter\":4}]}";
        }

        private static StubSnapShotAnalyze CreateAnalyzer(long total, params long[] offsets)
        {
            var analyzer = new StubSnapShotAnalyze { CountJson = CountJson(total) };
            foreach (long offset in offsets)
            {
                analyzer.Pages[offset] = PageJson(total, "sm" + offset);
            }
            return analyzer;
        }

        private static bool Analyze(StubSnapShotAnalyze analyzer, out List<SnapShotJson> dataList)
        {
            dataList = new List<SnapShotJson>();
            TimeSpan addDate = TimeSpan.FromDays(15);
            return analyzer.AnalyzeRank(new DateTime(2024, 1, 1), ref addDate, ref dataList, false);
        }

        [TestMethod]
        public void AnalyzeRank_RequestsEachPageOnceInOffsetOrder()
        {
            var analyzer = CreateAnalyzer(250, 0, 100, 200);

            bool ok = Analyze(analyzer, out List<SnapShotJson> dataList);

            Assert.IsTrue(ok);
            // 旧実装は境界ページを二重取得していた。直列ループで 0,100,200 の1回ずつになること
            CollectionAssert.AreEqual(new long[] { 0, 100, 200 }, analyzer.RequestedOffsets);
            Assert.AreEqual(3, dataList.Count);
        }

        [TestMethod]
        public void AnalyzeRank_TotalZero_ReturnsTrueWithoutPageRequests()
        {
            var analyzer = CreateAnalyzer(0);

            bool ok = Analyze(analyzer, out List<SnapShotJson> dataList);

            Assert.IsTrue(ok);
            Assert.AreEqual(0, analyzer.RequestedOffsets.Count);
            Assert.AreEqual(0, dataList.Count);
        }

        [TestMethod]
        public void AnalyzeRank_Total1000_DoesNotRequestOffsetAtOrBeyondTotal()
        {
            long[] expected = Enumerable.Range(0, 10).Select(i => i * 100L).ToArray();
            var analyzer = CreateAnalyzer(1000, expected);

            bool ok = Analyze(analyzer, out List<SnapShotJson> dataList);

            Assert.IsTrue(ok);
            CollectionAssert.AreEqual(expected, analyzer.RequestedOffsets);
            Assert.AreEqual(10, dataList.Count);
            Assert.IsFalse(analyzer.RequestedOffsets.Any(offset => offset >= 1000));
        }

        [TestMethod]
        public void AnalyzeRank_PageTransportFailure_ReturnsFalseWithoutRetry()
        {
            var analyzer = CreateAnalyzer(250, 0, 100, 200);
            analyzer.FailOffset = 100;

            bool ok = Analyze(analyzer, out _);

            Assert.IsFalse(ok);
            // 通信エラーは InternetUtil が再試行済みのため、ここでは重ねない
            CollectionAssert.AreEqual(new long[] { 0, 100 }, analyzer.RequestedOffsets);
        }

        [TestMethod]
        public void AnalyzeRank_MetaTooManyRequests_RetriesAndSucceeds()
        {
            var analyzer = CreateAnalyzer(250, 0, 100, 200);
            analyzer.TooManyRequestsOffset = 100;
            analyzer.TooManyRequestsCount = 1;

            bool ok = Analyze(analyzer, out List<SnapShotJson> dataList);

            Assert.IsTrue(ok);
            Assert.AreEqual(1, analyzer.RetryDelays.Count);
            Assert.AreEqual(TimeSpan.FromSeconds(5), analyzer.RetryDelays[0]);
            Assert.AreEqual(3, dataList.Count);
        }

        [TestMethod]
        public void AnalyzeRank_MetaTooManyRequestsPersistent_ReturnsFalseAfterBoundedRetries()
        {
            var analyzer = CreateAnalyzer(250, 0, 100, 200);
            analyzer.TooManyRequestsOffset = 100;
            analyzer.TooManyRequestsCount = 99;

            bool ok = Analyze(analyzer, out _);

            Assert.IsFalse(ok);
            // 3回試行して2回待機する（無限ループしない）。待機値は共有ポリシーの5秒→10秒
            Assert.AreEqual(2, analyzer.RetryDelays.Count);
            Assert.AreEqual(TimeSpan.FromSeconds(5), analyzer.RetryDelays[0]);
            Assert.AreEqual(TimeSpan.FromSeconds(10), analyzer.RetryDelays[1]);
            CollectionAssert.AreEqual(new long[] { 0, 100, 100, 100 }, analyzer.RequestedOffsets);
        }
    }
}
