using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.Analyze.Json;
using System;
using System.Collections.Generic;

namespace UnitTest.nicorankLib.Analyze.Input
{
    /// <summary>
    /// Issue #59: oldlog の更新有無に応じた日付フォールバックの純粋関数。
    /// 時刻では判定せず、候補日が 404 なら1段だけ前の日・週へ戻し、フォールバック先も 404 なら止めることを確認する。
    /// </summary>
    [TestClass]
    public class UnitTestOldlogDateResolver
    {
        private static OldlogAvailabilityResult Result(OldlogAvailability availability, string detail = null)
        {
            return new OldlogAvailabilityResult(availability, detail);
        }

        [TestMethod]
        public void GetLatestMondayOnOrBefore_Monday_ReturnsSameDay()
        {
            Assert.AreEqual(new DateTime(2026, 12, 21), OldlogDateResolver.GetLatestMondayOnOrBefore(new DateTime(2026, 12, 21)));
        }

        [TestMethod]
        public void GetLatestMondayOnOrBefore_Sunday_ReturnsPreviousMonday()
        {
            Assert.AreEqual(new DateTime(2026, 12, 14), OldlogDateResolver.GetLatestMondayOnOrBefore(new DateTime(2026, 12, 20)));
        }

        [TestMethod]
        public void GetMondayBefore_Monday_ReturnsPreviousWeek()
        {
            Assert.AreEqual(new DateTime(2026, 12, 14), OldlogDateResolver.GetMondayBefore(new DateTime(2026, 12, 21)));
            Assert.AreEqual(new DateTime(2026, 12, 14), OldlogDateResolver.GetMondayBefore(new DateTime(2026, 12, 20)));
            Assert.AreEqual(new DateTime(2026, 12, 21), OldlogDateResolver.GetMondayBefore(new DateTime(2026, 12, 22)));
        }

        [TestMethod]
        public void NormalizeMondayBefore_SameDayOrFuture_GoesBackUntilStrictlyBefore()
        {
            // 月曜当日は無効値なので前週へ。未来の月曜も対象日より前まで戻す
            Assert.AreEqual(new DateTime(2026, 12, 14),
                OldlogDateResolver.NormalizeMondayBefore(new DateTime(2026, 12, 21), new DateTime(2026, 12, 21)));
            Assert.AreEqual(new DateTime(2026, 12, 14),
                OldlogDateResolver.NormalizeMondayBefore(new DateTime(2026, 12, 28), new DateTime(2026, 12, 21)));
            Assert.AreEqual(new DateTime(2026, 12, 14),
                OldlogDateResolver.NormalizeMondayBefore(new DateTime(2026, 12, 20), new DateTime(2026, 12, 20)));
        }

        [TestMethod]
        public void NormalizeMondayBefore_OlderMonday_IsPreserved()
        {
            Assert.AreEqual(new DateTime(2026, 12, 7),
                OldlogDateResolver.NormalizeMondayBefore(new DateTime(2026, 12, 7), new DateTime(2026, 12, 21)));
        }

        [TestMethod]
        public void ResolveWeeklyTarget_CandidateAvailable_UsesCandidate()
        {
            var checkedDays = new List<DateTime>();
            var result = OldlogDateResolver.ResolveWeeklyTarget(new DateTime(2026, 12, 21), d =>
            {
                checkedDays.Add(d);
                return Result(OldlogAvailability.Available);
            });

            Assert.IsTrue(result.Success);
            Assert.AreEqual(new DateTime(2026, 12, 21), result.TargetDay);
            Assert.IsFalse(result.FellBack);
            Assert.AreEqual(1, checkedDays.Count);
        }

        [TestMethod]
        public void ResolveWeeklyTarget_NonMonday_NormalizesToMonday()
        {
            var result = OldlogDateResolver.ResolveWeeklyTarget(new DateTime(2026, 12, 22), d =>
                Result(OldlogAvailability.Available));

            Assert.IsTrue(result.Success);
            Assert.AreEqual(new DateTime(2026, 12, 21), result.TargetDay);
        }

        [TestMethod]
        public void ResolveWeeklyTarget_CandidateNotPublished_FallsBackOneWeek()
        {
            var checkedDays = new List<DateTime>();
            var result = OldlogDateResolver.ResolveWeeklyTarget(new DateTime(2026, 12, 21), d =>
            {
                checkedDays.Add(d);
                return d == new DateTime(2026, 12, 21)
                    ? Result(OldlogAvailability.NotPublished, "404")
                    : Result(OldlogAvailability.Available);
            });

            Assert.IsTrue(result.Success);
            Assert.IsTrue(result.FellBack);
            Assert.AreEqual(new DateTime(2026, 12, 14), result.TargetDay);
            CollectionAssert.AreEqual(
                new[] { new DateTime(2026, 12, 21), new DateTime(2026, 12, 14) },
                checkedDays);
            StringAssert.Contains(result.Message, "2026/12/21");
            StringAssert.Contains(result.Message, "2026/12/14");
        }

        [TestMethod]
        public void ResolveWeeklyTarget_BothNotPublished_FailsWithoutGoingFurtherBack()
        {
            var checkedDays = new List<DateTime>();
            var result = OldlogDateResolver.ResolveWeeklyTarget(new DateTime(2026, 12, 21), d =>
            {
                checkedDays.Add(d);
                return Result(OldlogAvailability.NotPublished, "404");
            });

            Assert.IsFalse(result.Success);
            StringAssert.Contains(result.ErrorDetail, "2026/12/21");
            StringAssert.Contains(result.ErrorDetail, "2026/12/14");
            StringAssert.Contains(result.ErrorDetail, "404");
            Assert.AreEqual(2, checkedDays.Count, "フォールバックは1段だけ（さらに前週を確認しない）");
        }

        [TestMethod]
        public void ResolveWeeklyTarget_CandidateFailed_DoesNotFallBack()
        {
            var checkedDays = new List<DateTime>();
            var result = OldlogDateResolver.ResolveWeeklyTarget(new DateTime(2026, 12, 21), d =>
            {
                checkedDays.Add(d);
                return Result(OldlogAvailability.Failed, "通信エラー");
            });

            Assert.IsFalse(result.Success);
            Assert.AreEqual(1, checkedDays.Count, "確認不能は未公開ではないのでフォールバックしない");
            StringAssert.Contains(result.ErrorDetail, "通信エラー");
        }

        [TestMethod]
        public void ResolveWeeklyTarget_FallbackFailed_ReturnsError()
        {
            var result = OldlogDateResolver.ResolveWeeklyTarget(new DateTime(2026, 12, 21), d =>
                d == new DateTime(2026, 12, 21)
                    ? Result(OldlogAvailability.NotPublished, "404")
                    : Result(OldlogAvailability.Failed, "429"));

            Assert.IsFalse(result.Success);
            StringAssert.Contains(result.ErrorDetail, "2026/12/14");
            StringAssert.Contains(result.ErrorDetail, "429");
        }
    }
}
