using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.Analyze;
using nicorankLib.Analyze.Input;
using nicorankLib.Analyze.model;
using nicorankLib.Common;
using nicorankLib.Util;
using System;
using System.Collections.Generic;
using System.Linq;

namespace UnitTest.nicorankLib.Analyze
{
    [TestClass]
    public class UnitTestRankingAnalyze
    {
        // なぜフェイクInputを使うか：calcRankingはprotectedのため直接呼べない。
        // 公開経路のAnalyzeRankに固定リストを流し、入力順を入れ替えても結果が同一になることで
        // タイブレークの決定的順序を検証する（tasks.md 1.2の方針と同一手法）。
        private class StubInput : InputBase
        {
            private readonly List<Ranking> data;
            private DateTime day = new DateTime(2026, 9, 8);
            public bool Result = true;
            public bool ThrowOnAnalyze = false;
            public string FailureDetailToSet;

            public StubInput(List<Ranking> data)
            {
                this.data = data;
            }

            public override bool AnalyzeRank(out List<Ranking> rakingList)
            {
                LastFailureDetail = FailureDetailToSet;
                if (ThrowOnAnalyze)
                {
                    throw new InvalidOperationException("テスト用の入力例外");
                }
                rakingList = Result ? data : new List<Ranking>();
                return Result;
            }

            public override DateTime getAnalyzeDay()
            {
                return day;
            }

            public override void setAnalyzeDay(DateTime analyzeDay)
            {
                day = analyzeDay;
            }
        }

        [TestInitialize]
        public void Init()
        {
            // ポイント計算を決定的にするためUnitTestRankingと同一の設定にする
            var config = Config.GetInstance();
            config.IsSP = false;
            config.CalcPointAllKind = 0;
            config.CalcCommentKind = 1;
            config.CalcCommentUnderLimit = 0.01;
            config.CalcMyListKind = 1;
            config.CalcPlayKind = 2;
            config.CalcMyList = 40;
            config.CalcPlay = 1;
            config.CalcComment = 1;
            config.CalcLike = 10;
        }

        private static Ranking NewRank(string id)
        {
            // 全件同一の数値にし、ポイント・4数値のすべてで同点にする
            return new Ranking()
            {
                ID = id,
                Category = "テスト",
                CountPlay = 10000,
                CountComment = 100,
                CountMyList = 200,
                CountLike = 300,
            };
        }

        private static Dictionary<string, Ranking> RunAnalyze(params string[] idsInInputOrder)
        {
            var list = idsInInputOrder.Select(id => NewRank(id)).ToList();
            var analyzer = new RankingAnalyze(new StubInput(list));
            bool ok = analyzer.AnalyzeRank(out List<Ranking> result);
            Assert.IsTrue(ok);
            return result.ToDictionary(r => r.ID);
        }

        [TestMethod]
        public void IdComparer_NumericOrder_Sm20BeforeSm199()
        {
            // 辞書式だと sm199 < sm20 になるが、数値認識では 20 < 199 でなければならない
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm20", "sm199") < 0);
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm199", "sm20") > 0);
        }

        [TestMethod]
        public void IdComparer_NumericOrder_DigitLengthBoundary()
        {
            // 桁数境界（999/1000）でも数値順になること
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm999", "sm1000") < 0);
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm1000", "sm999") > 0);
        }

        [TestMethod]
        public void IdComparer_PrefixOrder_SmBeforeSo()
        {
            // 種別が違えば種別の辞書式で決まる（sm < so）。数字の大小より種別が優先される
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm1", "so1") < 0);
            Assert.IsTrue(RankingIdComparer.Instance.Compare("so1", "sm1") > 0);
        }

        [TestMethod]
        public void IdComparer_Fallback_NonNumeric()
        {
            // 数字化できないIDは例外にせず決定的になること
            Assert.AreEqual(0, RankingIdComparer.Instance.Compare("smABC", "smABC"));
            Assert.IsTrue(RankingIdComparer.Instance.Compare("smABC", "smABD") < 0);
            // 片方だけ数字化できなくても決定的に比べられること（例外なし）。
            // 数値化できる正規IDを先にし、推移律を保つ（sm10・sm10a・sm9の循環を作らないため）
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm10", "smABC") < 0);
            Assert.IsTrue(RankingIdComparer.Instance.Compare("smABC", "sm10") > 0);
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm9", "sm10a") < 0);
        }

        [TestMethod]
        public void IdComparer_Edge_EmptyAndLeadingZero()
        {
            // 空文字でも例外なく決定的になること
            Assert.IsTrue(RankingIdComparer.Instance.Compare("", "sm1") < 0);
            Assert.AreEqual(0, RankingIdComparer.Instance.Compare("", ""));
            // 前ゼロ付きは数値が等しいため全体の辞書式で決定的になること（例外なし・同値にしない）
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm0010", "sm10") < 0);
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm10", "sm0010") > 0);
        }

        [TestMethod]
        public void IdComparer_NullAndIdentical()
        {
            Assert.AreEqual(0, RankingIdComparer.Instance.Compare(null, null));
            Assert.IsTrue(RankingIdComparer.Instance.Compare(null, "sm1") < 0);
            Assert.IsTrue(RankingIdComparer.Instance.Compare("sm1", null) > 0);
            Assert.AreEqual(0, RankingIdComparer.Instance.Compare("sm1", "sm1"));
        }

        [TestMethod]
        public void AnalyzeRank_TotalRankFollowsNumericIdOrder()
        {
            // 同点3件の総合順位が数値順（sm3 < sm20 < sm199）になること
            var byId = RunAnalyze("sm199", "sm20", "sm3");

            Assert.AreEqual(1, byId["sm3"].RankTotal);
            Assert.AreEqual(2, byId["sm20"].RankTotal);
            Assert.AreEqual(3, byId["sm199"].RankTotal);
        }

        [TestMethod]
        public void AnalyzeRank_TieIsDeterministicRegardlessOfInputOrder()
        {
            // 入力順を反転しても6種すべての順位が同一になること（実行ごとの不定順序の解消）
            var first = RunAnalyze("sm199", "sm20", "sm3");
            var second = RunAnalyze("sm3", "sm20", "sm199");

            foreach (var id in new[] { "sm3", "sm20", "sm199" })
            {
                Assert.AreEqual(first[id].RankTotal, second[id].RankTotal, $"RankTotal {id}");
                Assert.AreEqual(first[id].RankPlay, second[id].RankPlay, $"RankPlay {id}");
                Assert.AreEqual(first[id].RankComment, second[id].RankComment, $"RankComment {id}");
                Assert.AreEqual(first[id].RankMyList, second[id].RankMyList, $"RankMyList {id}");
                Assert.AreEqual(first[id].RankLike, second[id].RankLike, $"RankLike {id}");
                Assert.AreEqual(first[id].RankCategory, second[id].RankCategory, $"RankCategory {id}");
            }
        }

        [TestMethod]
        public void AnalyzeRank_SubRanksFollowNumericIdOrder()
        {
            // 4数値も同点のため、再生・コメント・マイリスト・いいね・カテゴリも数値順になること。
            // 総合と同様に3件全てをassertし、6箇所のThenBy適用漏れを検出できるようにする
            var byId = RunAnalyze("sm199", "sm20", "sm3");

            Assert.AreEqual(1, byId["sm3"].RankPlay);
            Assert.AreEqual(2, byId["sm20"].RankPlay);
            Assert.AreEqual(3, byId["sm199"].RankPlay);

            Assert.AreEqual(1, byId["sm3"].RankComment);
            Assert.AreEqual(2, byId["sm20"].RankComment);
            Assert.AreEqual(3, byId["sm199"].RankComment);

            Assert.AreEqual(1, byId["sm3"].RankMyList);
            Assert.AreEqual(2, byId["sm20"].RankMyList);
            Assert.AreEqual(3, byId["sm199"].RankMyList);

            Assert.AreEqual(1, byId["sm3"].RankLike);
            Assert.AreEqual(2, byId["sm20"].RankLike);
            Assert.AreEqual(3, byId["sm199"].RankLike);

            Assert.AreEqual(1, byId["sm3"].RankCategory);
            Assert.AreEqual(2, byId["sm20"].RankCategory);
            Assert.AreEqual(3, byId["sm199"].RankCategory);
        }

        [TestMethod]
        public void AnalyzeRank_InputFailure_ReturnsFalseAndKeepsReason()
        {
            // Issue #59: 入力失敗時は必ず false を返し、LastFailureDetail がログに使える状態で残る
            var input = new StubInput(new List<Ranking>())
            {
                Result = false,
                FailureDetailToSet = "file_name_list.json の取得に失敗しました（NotFound）",
            };
            var analyzer = new RankingAnalyze(input);

            bool ok = analyzer.AnalyzeRank(out var rankingList);

            Assert.IsFalse(ok);
            Assert.IsNotNull(rankingList);
            Assert.AreEqual("file_name_list.json の取得に失敗しました（NotFound）", input.LastFailureDetail);
            Assert.AreEqual(input.LastFailureDetail, analyzer.LastFailureDetail,
                "画面のダイアログで原因を表示できるよう RankingAnalyze も失敗理由を保持する");
            Assert.IsTrue(ErrLog.GetInstance().IsWrite,
                "入力失敗時に nicorankerr.log へ記録される（ログが作られない状態の回帰防止）");
        }

        [TestMethod]
        public void AnalyzeRank_InputThrows_ReturnsFalse()
        {
            // 旧実装は catch でログを書いた後に true を返しており、例外時も成功扱いになっていた
            var input = new StubInput(new List<Ranking>())
            {
                ThrowOnAnalyze = true,
            };
            var analyzer = new RankingAnalyze(input);

            bool ok = analyzer.AnalyzeRank(out var rankingList);

            Assert.IsFalse(ok);
            Assert.IsNotNull(rankingList);
            Assert.AreEqual(0, rankingList.Count);
            StringAssert.Contains(analyzer.LastFailureDetail, "集計処理で例外が発生しました",
                "例外時も画面表示用の失敗理由を保持する");
        }
    }
}
