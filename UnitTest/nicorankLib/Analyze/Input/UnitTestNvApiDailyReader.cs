using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.Analyze.Json;
using nicorankLib.Analyze.model;
using nicorankLib.Util;

namespace UnitTest.nicorankLib.Analyze.Input
{
    /// <summary>
    /// Issue #58: nvapi 直接取得（NvApiDailyReader）の変換・カテゴリ構築・失敗判定。
    /// 実際の HTTP は使わず FetchJson を差し替えて再現する（JsonReaderMissingDate と同型）。
    /// </summary>
    [TestClass]
    public class UnitTestNvApiDailyReader
    {
        private static NvApiDailyReader.Item MakeItem(string id, long view, long comment, long mylist, long like,
            int duration = 200, string largeUrl = null)
        {
            return new NvApiDailyReader.Item
            {
                Id = id,
                Title = "t-" + id,
                RegisteredAt = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.FromHours(9)),
                Count = new NvApiDailyReader.Count { View = view, Comment = comment, Mylist = mylist, Like = like },
                Duration = duration,
                Thumbnail = new NvApiDailyReader.Thumbnail
                {
                    Url = "https://example.invalid/" + id + ".jpg",
                    MiddleUrl = "https://example.invalid/" + id + ".M",
                    LargeUrl = largeUrl ?? ("https://example.invalid/" + id + ".L"),
                    NHdUrl = "https://example.invalid/" + id + ".nHd"
                }
            };
        }

        private static NvApiDailyReader.RankingRoot RankingPage(params NvApiDailyReader.Item[] items)
        {
            return RankingPage(false, items);
        }

        private static NvApiDailyReader.RankingRoot RankingPage(bool hasNext, params NvApiDailyReader.Item[] items)
        {
            return new NvApiDailyReader.RankingRoot
            {
                Meta = new NvApiDailyReader.Meta { Status = 200 },
                Data = new NvApiDailyReader.RankingData { Items = items, HasNext = hasNext }
            };
        }

        private class StubNvApiDailyReader : NvApiDailyReader
        {
            public bool FailAllGenre;
            public bool FailAllGenre400;
            public bool PagedAll;
            public int GenreAllCallCount;

            public StubNvApiDailyReader() : base(new DateTime(2026, 12, 19))
            {
            }

            protected override T FetchJson<T>(string url, IDictionary<string, string> query)
            {
                if (typeof(T) == typeof(GenresRoot))
                {
                    return (T)(object)new GenresRoot
                    {
                        Meta = new Meta { Status = 200 },
                        Data = new GenresData
                        {
                            Genres = new[]
                            {
                                new GenreItem { Key = "entertainment", Label = "エンターテイメント" },
                                new GenreItem { Key = "r18", Label = "R18" }
                            }
                        }
                    };
                }
                if (typeof(T) == typeof(TeibanKeysRoot))
                {
                    return (T)(object)new TeibanKeysRoot
                    {
                        Meta = new Meta { Status = 200 },
                        Data = new TeibanKeysData
                        {
                            Items = new[]
                            {
                                new TeibanKeyItem { FeaturedKey = "e9uj2uks", Label = "全ジャンル", IsEnabled = true, IsEnabledTrendTag = false },
                                new TeibanKeyItem { FeaturedKey = "fk1", Label = "エンターテイメント", IsEnabled = true, IsEnabledTrendTag = true },
                                new TeibanKeyItem { FeaturedKey = "fk2", Label = "定番のみ", IsEnabled = true, IsEnabledTrendTag = true }
                            }
                        }
                    };
                }
                if (typeof(T) == typeof(TrendTagsRoot))
                {
                    // fk2（定番専用）は FavoriteTags 検証用に「タグB」、fk1 は「タグA」＋ジャンル名（スキップ対象）
                    var tags = url.Contains("fk2") ? new[] { "タグB" } : new[] { "タグA", "エンターテイメント" };
                    return (T)(object)new TrendTagsRoot
                    {
                        Meta = new Meta { Status = 200 },
                        Data = new TrendTagsData { TrendTags = tags }
                    };
                }
                if (typeof(T) == typeof(RankingRoot))
                {
                    string tag = query != null && query.ContainsKey("tag") ? query["tag"] : null;
                    if (url.EndsWith("/genre/all"))
                    {
                        GenreAllCallCount++;
                        if (FailAllGenre400)
                        {
                            return (T)(object)new RankingRoot { Meta = new Meta { Status = 400 }, Data = new RankingData { Items = new NvApiDailyReader.Item[0], HasNext = false } };
                        }
                        if (FailAllGenre)
                        {
                            return (T)(object)new RankingRoot { Meta = new Meta { Status = 503 }, Data = new RankingData { Items = new NvApiDailyReader.Item[0], HasNext = false } };
                        }
                        if (PagedAll)
                        {
                            string page = query != null && query.ContainsKey("page") ? query["page"] : "1";
                            if (page == "1")
                            {
                                return (T)(object)RankingPage(true, MakeItem("sm1", 100, 10, 5, 20), MakeItem("sm2", 90, 9, 4, 18));
                            }
                            return (T)(object)RankingPage(MakeItem("sm10", 30, 3, 1, 6));
                        }
                        return (T)(object)RankingPage(MakeItem("sm1", 100, 10, 5, 20), MakeItem("sm2", 90, 9, 4, 18));
                    }
                    if (url.EndsWith("/genre/entertainment"))
                    {
                        return (T)(object)RankingPage(MakeItem("sm2", 90, 9, 4, 18), MakeItem("sm3", 80, 8, 3, 16));
                    }
                    if (url.EndsWith("/genre/r18"))
                    {
                        return (T)(object)RankingPage(MakeItem("sm8", 30, 3, 1, 6));
                    }
                    if (url.EndsWith("/teiban/e9uj2uks"))
                    {
                        return (T)(object)RankingPage(MakeItem("sm1", 100, 10, 5, 20), MakeItem("sm4", 70, 7, 3, 14));
                    }
                    if (url.EndsWith("/teiban/fk1") && tag == "タグA")
                    {
                        return (T)(object)RankingPage(MakeItem("sm7", 60, 6, 2, 12));
                    }
                    if (url.EndsWith("/teiban/fk1"))
                    {
                        return (T)(object)RankingPage(MakeItem("sm3", 80, 8, 3, 16), MakeItem("sm5", 50, 5, 2, 10));
                    }
                    if (url.EndsWith("/teiban/fk2") && tag == "タグB")
                    {
                        return (T)(object)RankingPage(MakeItem("sm9", 20, 2, 1, 4));
                    }
                    if (url.EndsWith("/teiban/fk2"))
                    {
                        return (T)(object)RankingPage(MakeItem("sm6", 40, 4, 1, 8));
                    }
                }
                throw new InvalidOperationException("未定義のURL: " + url);
            }
        }

        [TestMethod]
        public void ConvertItem_MapsCountsTotalsPlayTimeAndThumbnail()
        {
            var rank = NvApiDailyReader.ConvertItem(MakeItem("sm1", 100, 10, 5, 20, duration: 200));

            Assert.AreEqual("sm1", rank.ID);
            Assert.AreEqual(100L, rank.CountPlay);
            Assert.AreEqual(100L, rank.CountPlayTotal);
            Assert.AreEqual(10L, rank.CountComment);
            Assert.AreEqual(5L, rank.CountMyList);
            Assert.AreEqual(20L, rank.CountLike);
            Assert.AreEqual("3分20秒", rank.PlayTime);
            Assert.AreEqual("https://example.invalid/sm1.L", rank.ThumbnailURL);
        }

        [TestMethod]
        public void ConvertItem_ThumbnailFallsBackToNHdWhenLargeMissing()
        {
            var item = MakeItem("sm1", 1, 1, 1, 1);
            item.Thumbnail.LargeUrl = null;
            item.Thumbnail.MiddleUrl = null;

            var rank = NvApiDailyReader.ConvertItem(item);

            Assert.AreEqual("https://example.invalid/sm1.nHd", rank.ThumbnailURL);
        }

        [TestMethod]
        public void BuildCategories_MergesTeibanIntoGenreAndAll()
        {
            var categories = NvApiDailyReader.BuildCategories(
                new[] { new NvApiDailyReader.GenreItem { Key = "entertainment", Label = "エンターテイメント" } },
                new[]
                {
                    new NvApiDailyReader.TeibanKeyItem { FeaturedKey = "e9uj2uks", Label = "総合", IsEnabled = true },
                    new NvApiDailyReader.TeibanKeyItem { FeaturedKey = "fk1", Label = "エンターテイメント", IsEnabled = true, IsEnabledTrendTag = true },
                    new NvApiDailyReader.TeibanKeyItem { FeaturedKey = "fk2", Label = "定番のみ", IsEnabled = true }
                });

            Assert.AreEqual(3, categories.Count);
            Assert.AreEqual("e9uj2uks", categories[0].FeaturedKey);
            Assert.IsTrue(categories[0].IsTeibanRank);
            Assert.AreEqual("fk1", categories[1].FeaturedKey);
            Assert.IsTrue(categories[1].IsEnabledTrendTag);
            Assert.AreEqual("fk2", categories[2].FeaturedKey);
            Assert.IsFalse(categories[2].IsGenre);
        }

        [TestMethod]
        public void AnalyzeRank_MergesCategoriesAndAssignsCategoryAndTags()
        {
            var reader = new StubNvApiDailyReader();

            bool ok = reader.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            Assert.AreEqual(9, rankings.Count);
            var byId = rankings.ToDictionary(r => r.ID);
            Assert.AreEqual("エンターテイメント", byId["sm2"].Category);
            // ジャンル親のトレンドタグファイルは JsonReaderBase と同じく Category のみ（FavoriteTags には入れない）
            Assert.AreEqual("エンターテイメント", byId["sm7"].Category);
            Assert.AreEqual(0, byId["sm7"].FavoriteTags.Count);
            // 定番専用のトレンドタグファイルは FavoriteTags に入る
            Assert.AreEqual(string.Empty, byId["sm9"].Category);
            CollectionAssert.Contains(byId["sm9"].FavoriteTags, "タグB");
            Assert.AreEqual(string.Empty, byId["sm6"].Category);
            Assert.AreEqual(0, byId["sm6"].FavoriteTags.Count);
        }

        [TestMethod]
        public void AnalyzeRank_FollowsHasNextPages()
        {
            var reader = new StubNvApiDailyReader { PagedAll = true };

            bool ok = reader.AnalyzeRank(out var rankings);

            Assert.IsTrue(ok);
            CollectionAssert.Contains(rankings.Select(r => r.ID).ToList(), "sm10");
            // HasNext=false のページで止まることを厳密に縛る（page 3 を余分に取っても sm10 が重複除去されるため件数だけでは検出できない）
            Assert.AreEqual(2, reader.GenreAllCallCount);
        }

        [TestMethod]
        public void AnalyzeRank_Meta400_CutsOffWithoutRetry()
        {
            var reader = new StubNvApiDailyReader { FailAllGenre400 = true };

            bool ok = reader.AnalyzeRank(out var rankings);

            Assert.IsFalse(ok);
            Assert.AreEqual(1, reader.GenreAllCallCount);
        }

        [TestMethod]
        public void TryCreateCookieContainer_ValidCookie_ReturnsTrue()
        {
            bool ok = NvApiDailyReader.TryCreateCookieContainer("user_session_83033_abc123", out var container);

            Assert.IsTrue(ok);
            Assert.AreEqual(1, container.GetCookies(new Uri("https://nvapi.nicovideo.jp/v1/ranking/genre/all")).Count);
        }

        [TestMethod]
        public void TryCreateCookieContainer_InvalidCookie_ReturnsFalseWithoutThrow()
        {
            bool ok = NvApiDailyReader.TryCreateCookieContainer("a;b", out var container);

            Assert.IsFalse(ok);
            Assert.AreEqual(0, container.GetCookies(new Uri("https://nvapi.nicovideo.jp/v1/ranking/genre/all")).Count);
        }

        [TestMethod]
        public void TryCreateCookieContainer_EmptyCookie_ReturnsTrue()
        {
            bool ok = NvApiDailyReader.TryCreateCookieContainer("", out var container);

            Assert.IsTrue(ok);
            Assert.AreEqual(0, container.GetCookies(new Uri("https://nvapi.nicovideo.jp/v1/ranking/genre/all")).Count);
        }

        [TestMethod]
        public void AnalyzeRank_CategoryFailure_ReturnsFalse()
        {
            var reader = new StubNvApiDailyReader { FailAllGenre = true };

            bool ok = reader.AnalyzeRank(out var rankings);

            Assert.IsFalse(ok);
            Assert.AreEqual(0, rankings.Count);
        }

        /// <summary>StatusLog の出力をテストから確認するためのキャプチャ</summary>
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

        private static string CreateTempWorkDirWithCookie(string cookieContent)
        {
            string dir = Path.Combine(Path.GetTempPath(), "nicorank_nvapi_cookie_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "cookie.txt"), cookieContent);
            return dir;
        }

        private static void DeleteTempDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
            catch
            {
            }
        }

        [TestMethod]
        public void AnalyzeRank_InvalidCookieFile_ReportsOnceAndContinuesWithoutCookie()
        {
            // cookie.txt の内容が不正（区切り文字を含む等）でも取得自体は cookie なしで続行し、
            // 案内は AnalyzeRank 冒頭の 1 回だけにする（並列取得から同じ案内を繰り返し出さない）。
            string dir = CreateTempWorkDirWithCookie("a;b");
            string savedDir = Environment.CurrentDirectory;
            var writer = new CapturingStatusLogWriter();
            try
            {
                Environment.CurrentDirectory = dir;
                StatusLog.SetLogWriter(writer);
                var reader = new StubNvApiDailyReader();

                bool ok = reader.AnalyzeRank(out var rankings);

                Assert.IsTrue(ok);
                // 読込失敗（権限・文字コード等）と区別できるよう、不正値は専用の文言で 1 回だけ案内する
                Assert.AreEqual(1, writer.Lines.Count(l => l.Contains("cookie.txt の内容が不正です")));
                Assert.AreEqual(0, writer.Lines.Count(l => l.Contains("cookie.txt を読み込めませんでした")));
            }
            finally
            {
                StatusLog.SetLogWriter(null);
                Environment.CurrentDirectory = savedDir;
                DeleteTempDir(dir);
            }
        }

        [TestMethod]
        public void AnalyzeRank_ValidCookieFile_DoesNotReportCookieError()
        {
            string dir = CreateTempWorkDirWithCookie("user_session_83033_abc123");
            string savedDir = Environment.CurrentDirectory;
            var writer = new CapturingStatusLogWriter();
            try
            {
                Environment.CurrentDirectory = dir;
                StatusLog.SetLogWriter(writer);
                var reader = new StubNvApiDailyReader();

                bool ok = reader.AnalyzeRank(out var rankings);

                Assert.IsTrue(ok);
                Assert.AreEqual(0, writer.Lines.Count(l => l.Contains("cookie.txt を読み込めませんでした")));
                Assert.AreEqual(0, writer.Lines.Count(l => l.Contains("cookie.txt の内容が不正です")));
                Assert.AreEqual(0, writer.Lines.Count(l => l.Contains("cookie.txt が見つかりません")));
            }
            finally
            {
                StatusLog.SetLogWriter(null);
                Environment.CurrentDirectory = savedDir;
                DeleteTempDir(dir);
            }
        }
    }
}
