using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.Analyze.Json;
using nicorankLib.Util;
using System;
using UnitTest.Helpers;

namespace UnitTest.nicorankLib.Analyze.Input
{
    /// <summary>
    /// Issue #59: oldlog の file_name_list.json による更新状況判定。
    /// 実際の HTTP は使わず、TryDownloadText を差し替えて 200/404/通信エラー/壊れた JSON を再現する。
    /// 時刻ではなくこの取得結果で「更新済み・未公開・確認不能」を区別することを確認する。
    /// </summary>
    [TestClass]
    public class UnitTestOldlogAvailability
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

        private class StubAvailabilityChecker : OldlogAvailabilityChecker
        {
            public bool Ok;
            public TxtDownloadStatus Status;
            public string Text;
            public string LastUrl;

            protected override bool TryDownloadText(string url, out string text, out TxtDownloadStatus status)
            {
                LastUrl = url;
                text = Text;
                status = Status;
                return Ok;
            }
        }

        [TestInitialize]
        public void Setup()
        {
            TestConfigBuilder.LoadFromXmlString(ConfigXml);
        }

        [TestCleanup]
        public void Cleanup()
        {
            TestConfigBuilder.ResetInstance();
        }

        [TestMethod]
        public void CheckDaily_200ValidArray_ReturnsAvailable()
        {
            var checker = new StubAvailabilityChecker
            {
                Ok = true,
                Status = TxtDownloadStatus.Success,
                Text = "[{\"genre\":\"全ジャンル\",\"tag\":\"\",\"file\":\"all.json\",\"isGenre\":false}]",
            };

            var result = checker.CheckDaily(new DateTime(2026, 12, 21));

            Assert.AreEqual(OldlogAvailability.Available, result.Availability);
            Assert.IsTrue(result.IsAvailable);
            Assert.AreEqual("https://example.invalid/daily/2026-12-21/file_name_list.json", checker.LastUrl);
        }

        [TestMethod]
        public void CheckDaily_200EmptyArray_IsAvailableMarker()
        {
            // [] はデータなし（メンテナンス）の明示マーカーであり、未公開(404)とは区別する
            var checker = new StubAvailabilityChecker
            {
                Ok = true,
                Status = TxtDownloadStatus.Success,
                Text = "[]",
            };

            var result = checker.CheckDaily(new DateTime(2026, 12, 21));

            Assert.AreEqual(OldlogAvailability.Available, result.Availability);
        }

        [TestMethod]
        public void CheckDaily_404_ReturnsNotPublished()
        {
            var checker = new StubAvailabilityChecker
            {
                Ok = false,
                Status = TxtDownloadStatus.NotFound,
            };

            var result = checker.CheckDaily(new DateTime(2026, 12, 21));

            Assert.AreEqual(OldlogAvailability.NotPublished, result.Availability);
            StringAssert.Contains(result.Detail, "404");
            StringAssert.Contains(result.Detail, "daily/2026-12-21");
        }

        [TestMethod]
        public void CheckWeekly_NetworkFailure_ReturnsFailedNotNotPublished()
        {
            var checker = new StubAvailabilityChecker
            {
                Ok = false,
                Status = TxtDownloadStatus.Failed,
            };

            var result = checker.CheckWeekly(new DateTime(2026, 12, 21));

            Assert.AreEqual(OldlogAvailability.Failed, result.Availability);
            StringAssert.Contains(result.Detail, "Failed");
            StringAssert.Contains(result.Detail, "weekly/2026-12-21");
        }

        [TestMethod]
        public void CheckWeekly_TooManyRequests_ReturnsFailed()
        {
            var checker = new StubAvailabilityChecker
            {
                Ok = false,
                Status = TxtDownloadStatus.TooManyRequests,
            };

            var result = checker.CheckWeekly(new DateTime(2026, 12, 28));

            Assert.AreEqual(OldlogAvailability.Failed, result.Availability);
            StringAssert.Contains(result.Detail, "TooManyRequests");
        }

        [TestMethod]
        public void CheckDaily_BrokenJson_ReturnsFailed()
        {
            var checker = new StubAvailabilityChecker
            {
                Ok = true,
                Status = TxtDownloadStatus.Success,
                Text = "{broken",
            };

            var result = checker.CheckDaily(new DateTime(2026, 12, 21));

            Assert.AreEqual(OldlogAvailability.Failed, result.Availability);
            StringAssert.Contains(result.Detail, "JSON");
        }

        [TestMethod]
        public void CheckDaily_EmptyText_ReturnsFailed()
        {
            var checker = new StubAvailabilityChecker
            {
                Ok = true,
                Status = TxtDownloadStatus.Success,
                Text = "",
            };

            var result = checker.CheckDaily(new DateTime(2026, 12, 21));

            Assert.AreEqual(OldlogAvailability.Failed, result.Availability);
        }
    }
}
