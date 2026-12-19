using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using nicorankLib.Analyze.Input;
using nicorankLib.Analyze.model;
using nicorankLib.Util;
using nicorankLib.Util.Text;

namespace nicorankLib.Analyze.Json
{
    /// <summary>
    /// 末尾の実日の次日を先取りするデイリーランキングを nvapi（https://nvapi.nicovideo.jp/v1/）から直接取得する。
    /// なぜ直接取得するか: 従来は NAS の nicorank_oldlog が定期取得した JSON を外部サーバーから
    /// 取りに行くため、当日分が oldlog の取得時刻に依存して鮮度が上がらなかった。
    /// nvapi の count は累積値で、差分は後段の SabunReader が実日（2:00 時点）の LogOfficial と引く構造のため、
    /// 次日行として直接引けば「実日 2:00 → 実行時点」の窓を合算できる（Issue #58）。
    /// cookie.txt が exe の隣（BaseDirectory）かカレントにあれば user_session を付与して r18 まで取得し、
    /// なければ cookie なしで取得する（r18 は欠ける。欠落は StatusLog に出す）。
    /// 取得失敗時は呼び出し側（TyukanAnalyze）が次日行を諦めて実日分のみで集計する。
    /// </summary>
    public class NvApiDailyReader : InputBase
    {
        /// <summary>公式仕様で必須の _frontendId</summary>
        public const string FrontendId = "6";

        /// <summary>公式仕様で必須の User-Agent（識別可能なツール名）</summary>
        public const string UserAgent = "WeeklyNicoranProgram/2025.04";

        /// <summary>1リクエストのタイムアウト。oldlog と同じく 30 秒（応答が返らない相手で集計を長く止めないため）</summary>
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

        /// <summary>カテゴリ 1 件あたりの即時試行回数。oldlog の CategoryAttemptCount と揃える</summary>
        private const int CategoryAttemptCount = 4;

        /// <summary>カテゴリ取得の並列度。oldlog の Parallel.ForEach(MaxDegreeOfParallelism=5) と揃える</summary>
        private const int MaxDegreeOfParallelism = 5;

        /// <summary>各カテゴリで取得する最大ページ数。oldlog の GetGenreRanking / GetTeibanRanking の maxpage 既定値と揃える</summary>
        private const int MaxPage = 20;

        /// <summary>1 ページあたりの取得件数。nvapi の上限と oldlog の pageSize 既定値（100）に合わせる</summary>
        private const int PageSize = 100;

        /// <summary>進捗ログを出すカテゴリ完了数の間隔。全カテゴリで画面が流れすぎないよう 20 件ごとに出す</summary>
        private const int ProgressLogInterval = 20;

        protected DateTime calcAnalyzeDay;

        public NvApiDailyReader(DateTime analyzeDay)
        {
            this.AnalyzeDay = analyzeDay;
        }

        public override DateTime getAnalyzeDay()
        {
            return calcAnalyzeDay;
        }

        public override void setAnalyzeDay(DateTime analyzeDay)
        {
            this.calcAnalyzeDay = analyzeDay;
        }

        #region レスポンス POCO（nvapi の meta / data 形式）

        public abstract class ResRoot
        {
            public Meta Meta { get; set; }
        }

        public class Meta
        {
            public int Status { get; set; }
        }

        public class GenresRoot : ResRoot
        {
            public GenresData Data { get; set; }
        }

        public class GenresData
        {
            public GenreItem[] Genres { get; set; }
        }

        public class GenreItem
        {
            public string Key { get; set; }
            public string Label { get; set; }
        }

        public class TeibanKeysRoot : ResRoot
        {
            public TeibanKeysData Data { get; set; }
        }

        public class TeibanKeysData
        {
            public TeibanKeyItem[] Items { get; set; }
        }

        public class TeibanKeyItem
        {
            public string FeaturedKey { get; set; }
            public string Label { get; set; }
            public bool IsEnabledTrendTag { get; set; }
            public bool IsEnabled { get; set; }
        }

        public class TrendTagsRoot : ResRoot
        {
            public TrendTagsData Data { get; set; }
        }

        public class TrendTagsData
        {
            public string[] TrendTags { get; set; }
        }

        public class RankingRoot : ResRoot
        {
            public RankingData Data { get; set; }
        }

        public class RankingData
        {
            public Item[] Items { get; set; }
            public bool HasNext { get; set; }
        }

        public class Item
        {
            public string Id { get; set; }
            public string Title { get; set; }
            public DateTimeOffset RegisteredAt { get; set; }
            public Count Count { get; set; }
            public int Duration { get; set; }
            public Thumbnail Thumbnail { get; set; }
        }

        public class Count
        {
            public long View { get; set; }
            public long Comment { get; set; }
            public long Mylist { get; set; }
            public long Like { get; set; }
        }

        public class Thumbnail
        {
            public string Url { get; set; }
            public string MiddleUrl { get; set; }
            public string LargeUrl { get; set; }
            public string NHdUrl { get; set; }
        }

        #endregion

        #region カテゴリ定義（oldlog の GenreInfo 相当）

        public class Category
        {
            public string Label { get; set; } = "";
            public string GenreKey { get; set; } = "";
            public string FeaturedKey { get; set; } = "";
            public string Tag { get; set; } = "";
            public bool IsGenre { get; set; }
            public bool IsGenreRank { get; set; }
            public bool IsTeibanRank { get; set; }
            public bool IsEnabledTrendTag { get; set; }
        }

        /// <summary>
        /// ジャンル一覧と定番区分一覧から取得カテゴリを作る（oldlog の GetGenreInfoList と同型）。
        /// 定番区分のラベルが既存ジャンルと一致すれば同じカテゴリにマージし、一致しなければ
        /// 定番専用カテゴリにする。ラベル「総合」は「全ジャンル」に対応する。
        /// </summary>
        public static List<Category> BuildCategories(GenreItem[] genres, TeibanKeyItem[] teibanKeys)
        {
            var list = new List<Category>();
            var byLabel = new Dictionary<string, Category>();

            var all = new Category { Label = "全ジャンル", GenreKey = "all", IsGenre = false, IsGenreRank = true };
            list.Add(all);
            byLabel[all.Label] = all;

            foreach (var genre in genres ?? new GenreItem[0])
            {
                var cat = new Category { Label = genre.Label, GenreKey = genre.Key, IsGenre = true, IsGenreRank = true };
                list.Add(cat);
                byLabel[cat.Label] = cat;
            }

            foreach (var key in teibanKeys ?? new TeibanKeyItem[0])
            {
                string label = key.Label == "総合" ? "全ジャンル" : key.Label;
                if (byLabel.TryGetValue(label, out var target))
                {
                    target.FeaturedKey = key.FeaturedKey;
                    target.IsTeibanRank = true;
                    target.IsEnabledTrendTag = key.IsEnabledTrendTag;
                }
                else
                {
                    var cat = new Category
                    {
                        Label = label,
                        FeaturedKey = key.FeaturedKey,
                        IsGenre = false,
                        IsTeibanRank = true,
                        IsEnabledTrendTag = key.IsEnabledTrendTag
                    };
                    list.Add(cat);
                    byLabel[label] = cat;
                }
            }

            return list;
        }

        #endregion

        #region 変換（nvapi Item -> Ranking。JsonReaderBase の RankLogJson 変換と等価にする）

        /// <summary>
        /// nvapi の 1 件を Ranking に変換する。oldlog が JSON 化した playtime と同じ
        /// 「m:ss」形式から再生時間を作り、サムネイルは largeUrl 優先・middleUrl・nHdUrl・url の順で選ぶ
        /// （JsonReaderBase.GetBestUrl と同じ優先順位。nHdUrl は oldlog の Thumbnail.Url に対応する）。
        /// </summary>
        public static Ranking ConvertItem(Item item)
        {
            var rank = new Ranking
            {
                ID = item.Id ?? string.Empty,
                Title = item.Title ?? string.Empty,
                Date = item.RegisteredAt.DateTime,
                CountPlay = item.Count?.View ?? 0,
                CountMyList = item.Count?.Mylist ?? 0,
                CountComment = item.Count?.Comment ?? 0,
                CountLike = item.Count?.Like ?? 0,
                CountPlayTotal = item.Count?.View ?? 0,
                CountMyListTotal = item.Count?.Mylist ?? 0,
                CountCommentTotal = item.Count?.Comment ?? 0,
                CountLikeTotal = item.Count?.Like ?? 0,
                ThumbnailURL = GetBestThumbnailUrl(item.Thumbnail)
            };
            rank.SetPlayTime(TimeSpan.FromSeconds(item.Duration).ToString(@"m\:ss"));
            return rank;
        }

        private static string GetBestThumbnailUrl(Thumbnail thumbnail)
        {
            if (thumbnail == null) return string.Empty;
            if (!string.IsNullOrEmpty(thumbnail.LargeUrl)) return thumbnail.LargeUrl;
            if (!string.IsNullOrEmpty(thumbnail.MiddleUrl)) return thumbnail.MiddleUrl;
            if (!string.IsNullOrEmpty(thumbnail.NHdUrl)) return thumbnail.NHdUrl;
            return thumbnail.Url ?? string.Empty;
        }

        #endregion

        #region HTTP 取得

        private string _cookie;

        /// <summary>
        /// meta.status=400 を一度でも見たか（並列取得から更新するため int + Interlocked で扱う）。
        /// 400 はセッション切れで、即時リトライしても回復しないため区別する（oldlog の NicoRankiApi と同型）。
        /// </summary>
        private int _meta400Seen;

        /// <summary>
        /// 取得用の HttpClient。リクエストごとに生成・破棄すると接続プールが効かず
        /// 大量の TIME_WAIT を作るため（net48 では顕著）、AnalyzeRank の間 1 つを共有して
        /// 終了時に破棄する。生成は並列取得から呼ばれるため lock で保護する。
        /// </summary>
        private HttpClient _httpClient;
        private readonly object _httpClientLock = new object();

        /// <summary>
        /// JSON を取得する。HTTP 非成功・meta.status 非 200・例外時は null（呼び出し側が再試行する）。
        /// テストでは差し替えて実際の HTTP なしで再現する（JsonReaderBase.TryDownloadText と同型）。
        /// </summary>
        protected virtual T FetchJson<T>(string url, IDictionary<string, string> query) where T : ResRoot, new()
        {
            var merged = new Dictionary<string, string> { { "_frontendId", FrontendId } };
            if (query != null)
            {
                foreach (var param in query) merged[param.Key] = param.Value;
            }
            string workUrl = ApiUrlBuilder.Build(url, merged);

            try
            {
                using (var response = GetHttpClient().GetAsync(workUrl).Result)
                {
                    response.EnsureSuccessStatusCode();
                    string text = response.Content.ReadAsStringAsync().Result;
                    var res = JsonConvert.DeserializeObject<T>(text, Settings);
                    if (res == null || res.Meta == null)
                    {
                        return null;
                    }
                    // meta.status を呼び出し側が区別できるよう、非 200 でも res を返す。
                    // 400 はセッション切れを示すため、リトライせずに失敗扱いにする（呼び出し側で判定する）。
                    if (res.Meta.Status == 400)
                    {
                        System.Threading.Interlocked.Exchange(ref _meta400Seen, 1);
                    }
                    return res;
                }
            }
            catch (Exception ex)
            {
                ErrLog.GetInstance().Write(ex);
                return null;
            }
        }

        /// <summary>
        /// 取得用の HttpClient を返す（初回だけ生成して AnalyzeRank の間共有する）。
        /// </summary>
        private HttpClient GetHttpClient()
        {
            lock (_httpClientLock)
            {
                if (_httpClient != null) return _httpClient;

                // Cookie は DefaultRequestHeaders.Add("Cookie") ではなく CookieContainer で送る。
                // net48 の HttpClientHandler は UseCookies=true のままだと手動 Cookie ヘッダーを
                // CookieContainer の内容で上書きするため、Add 方式だと cookie が届かず r18 が欠ける。
                var cookieContainer = new System.Net.CookieContainer();
                if (!string.IsNullOrEmpty(_cookie))
                {
                    // 不正な cookie は AnalyzeRank の冒頭で検証・クリア済み。ここで false になるのは
                    // AnalyzeRank を経由せず FetchJson を直接呼んだ場合だけなので、cookie なしで続行する。
                    TryCreateCookieContainer(_cookie, out cookieContainer);
                }

                // net48 の HttpClient は ServicePointManager.DefaultConnectionLimit（既定 2）に従うため、
                // 共有クライアントのままでは並列度 5 が活かせない。ホストあたりの接続上限を並列度以上へ
                // 引き上げる（プロセス全体の設定。取得を並列 5 で行うこのアプリの方針に合わせる）。
                if (System.Net.ServicePointManager.DefaultConnectionLimit < MaxDegreeOfParallelism)
                {
                    System.Net.ServicePointManager.DefaultConnectionLimit = MaxDegreeOfParallelism;
                }

                var handler = new System.Net.Http.HttpClientHandler { UseCookies = true, CookieContainer = cookieContainer };
                var client = new HttpClient(handler);
                client.Timeout = RequestTimeout;
                client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
                _httpClient = client;
                return _httpClient;
            }
        }

        /// <summary>共有している HttpClient を破棄する（AnalyzeRank の終了時に呼ぶ）。</summary>
        private void DisposeHttpClient()
        {
            lock (_httpClientLock)
            {
                _httpClient?.Dispose();
                _httpClient = null;
            }
        }

        /// <summary>
        /// cookie 値から CookieContainer を作る。内容が不正（予約文字等）なら false を返し、
        /// 例外を投げない（呼び出し側が cookie なしで続行できるようにするため）。
        /// </summary>
        public static bool TryCreateCookieContainer(string cookie, out System.Net.CookieContainer container)
        {
            container = new System.Net.CookieContainer();
            if (string.IsNullOrEmpty(cookie)) return true;
            try
            {
                container.Add(new System.Net.Cookie("user_session", cookie) { Domain = ".nicovideo.jp", Path = "/" });
                return true;
            }
            catch (System.Net.CookieException ex)
            {
                // 例外の詳細は ErrLog に残す（StatusLog の案内は原因区分だけ伝えるため）
                ErrLog.GetInstance().Write(ex);
                return false;
            }
        }

        /// <summary>API エラーだけを即時再試行する（ヒット 0 件は API 正常なので再試行しない）</summary>
        private T FetchWithRetry<T>(string url, IDictionary<string, string> query, string label) where T : ResRoot, new()
        {
            for (int attempt = 0; attempt < CategoryAttemptCount; attempt++)
            {
                var res = FetchJson<T>(url, query);
                if (res != null && res.Meta.Status == 200) return res;
                // 400 はセッション切れで即時リトライしても回復しないため打ち切る
                if (res != null && res.Meta.Status == 400) return null;
                WriteRetryLog(label, attempt);
            }
            return null;
        }

        /// <summary>
        /// 再試行ログを出す。最後の試行が失敗したときは「リトライします」と出さない
        /// （実際にはもう試行しないため、見ている人が待ち続けるのを防ぐ）。
        /// </summary>
        private static void WriteRetryLog(string label, int attempt)
        {
            if (attempt + 1 < CategoryAttemptCount)
            {
                StatusLog.WriteLine($"{label}の取得エラー。リトライします...{attempt + 1}回目");
            }
            else
            {
                StatusLog.WriteLine($"{label}の取得に失敗しました");
            }
        }

        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            DateParseHandling = DateParseHandling.None,
            Converters = { new IsoDateTimeConverter { DateTimeStyles = DateTimeStyles.AssumeUniversal } }
        };

        #endregion

        #region カテゴリ取得

        /// <summary>
        /// 1 カテゴリの全ページを取得する。1 ページでも失敗したら全体を失敗として再試行する
        /// （oldlog の GetGenreRanking / GetTeibanRanking と同型。部分取得のまま成功扱いにしない）。
        /// </summary>
        private bool FetchCategoryPages(string url, IDictionary<string, string> queryBase, string label, List<Item> outItems)
        {
            outItems.Clear();
            for (int attempt = 0; attempt < CategoryAttemptCount; attempt++)
            {
                var workItems = new List<Item>();
                bool ok = true;
                for (uint page = 1; page <= MaxPage; page++)
                {
                    var query = new Dictionary<string, string>(queryBase)
                    {
                        { "pageSize", PageSize.ToString() },
                        { "page", page.ToString() }
                    };
                    var res = FetchJson<RankingRoot>(url, query);
                    // 400 はセッション切れで即時リトライしても回復しないため、カテゴリ全体を打ち切る
                    if (res != null && res.Meta.Status == 400)
                    {
                        return false;
                    }
                    if (res == null || res.Meta.Status != 200 || res.Data == null)
                    {
                        ok = false;
                        break;
                    }
                    if (res.Data.Items != null) workItems.AddRange(res.Data.Items);
                    if (!res.Data.HasNext) break;
                }
                if (ok)
                {
                    outItems.AddRange(workItems);
                    return true;
                }
                WriteRetryLog(label, attempt);
            }
            return false;
        }

        private bool FetchCategory(Category cat, List<Ranking> outList)
        {
            var byId = new Dictionary<string, Ranking>();
            void AddItems(List<Item> items, string label)
            {
                foreach (var item in items)
                {
                    if (byId.ContainsKey(item.Id)) continue;
                    var rank = ConvertItem(item);
                    // JsonReaderBase と同じ割り当て: 全ジャンルはカテゴリ・タグなし、
                    // ジャンルはカテゴリ、定番専用はタグを FavoriteTags に入れる
                    if (cat.Label != "全ジャンル")
                    {
                        if (cat.IsGenre)
                        {
                            rank.Category = cat.Label;
                        }
                        else if (!string.IsNullOrEmpty(cat.Tag) && !rank.FavoriteTags.Contains(cat.Tag))
                        {
                            rank.FavoriteTags.Add(cat.Tag);
                        }
                    }
                    byId[item.Id] = rank;
                }
            }

            if (cat.IsGenreRank)
            {
                var items = new List<Item>();
                if (!FetchCategoryPages($"https://nvapi.nicovideo.jp/v1/ranking/genre/{Uri.EscapeDataString(cat.GenreKey)}",
                        new Dictionary<string, string> { { "term", "24h" } }, $"ジャンル:{cat.Label}", items))
                {
                    return false;
                }
                AddItems(items, cat.Label);
            }

            if (cat.IsTeibanRank)
            {
                var query = new Dictionary<string, string> { { "term", "24h" } };
                if (!string.IsNullOrEmpty(cat.Tag)) query.Add("tag", cat.Tag);
                var items = new List<Item>();
                if (!FetchCategoryPages($"https://nvapi.nicovideo.jp/v1/ranking/teiban/{Uri.EscapeDataString(cat.FeaturedKey)}",
                        query, $"定番:{cat.Label}:{cat.Tag}", items))
                {
                    return false;
                }
                AddItems(items, cat.Label);
            }

            outList.AddRange(byId.Values);
            return true;
        }

        #endregion

        public override bool AnalyzeRank(out List<Ranking> rankings)
        {
            rankings = new List<Ranking>();
            try
            {
                StatusLog.WriteLine("当日分のデータを取得します...(公式ランキングAPIに直接アクセスします)");
                // cookie.txt があれば user_session を付与する。なければ cookie なしで取得する
                // （r18 は欠ける）。不在は正常系なので、存在確認してから ReadText する。無条件に読むと
                // TextUtil.ReadText の catch が ErrLog に FileNotFound を記録し、
                // 集計成功時でも nicorankerr.log に「エラーが発生しました」が出てしまうため。
                // 探す場所は exe の隣（BaseDirectory）を優先し、カレントを次にする。カレントだけだと
                // VS から Debug 起動した時に Release に置いた cookie.txt を拾えないため。
                _cookie = string.Empty;
                System.Threading.Interlocked.Exchange(ref _meta400Seen, 0);
                string[] cookiePaths =
                {
                    System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cookie.txt"),
                    "cookie.txt"
                };
                bool cookieFound = false;
                bool cookieRead = false;
                foreach (var cookiePath in cookiePaths)
                {
                    if (!System.IO.File.Exists(cookiePath)) continue;
                    cookieFound = true;
                    // 存在するのに読めない場合は ReadText が ErrLog に残す（実エラーなので従来通り）。
                    // 同じファイルの二重読みを避けるため、存在したファイルで必ず打ち切る。
                    cookieRead = TextUtil.ReadText(cookiePath, out string cookieText);
                    if (cookieRead)
                    {
                        _cookie = cookieText.Trim();
                    }
                    break;
                }
                if (!cookieFound)
                {
                    // cookie なしは正常系（r18 以外は取得できる）だが、欠落の事実を明示する
                    StatusLog.WriteLine("cookie.txt が見つかりません（r18 は取得しません）");
                }
                else if (!cookieRead || string.IsNullOrEmpty(_cookie))
                {
                    StatusLog.WriteLine("cookie.txt を読み込めませんでした（r18 は取得しません）");
                }
                else if (!TryCreateCookieContainer(_cookie, out _))
                {
                    // cookie.txt の内容が不正（2 行・予約文字等）の場合、ここで 1 回だけ検証して
                    // cookie なしに確定する。取得のたびに検証すると並列スレッドから _cookie を
                    // 書き換えることになり、同じ案内が複数回出る恐れがあるため。
                    // 読込失敗（権限・文字コード等）と区別できるよう、不正値は別の文言にする。
                    StatusLog.WriteLine("cookie.txt の内容が不正です（user_session の値 1 行にしてください）（r18 は取得しません）");
                    _cookie = string.Empty;
                }

                var genreRes = FetchWithRetry<GenresRoot>("https://nvapi.nicovideo.jp/v2/genres", null, "ジャンル一覧");
                if (genreRes == null || genreRes.Data?.Genres == null)
                {
                    if (System.Threading.Interlocked.CompareExchange(ref _meta400Seen, 0, 0) == 1)
                    {
                        StatusLog.WriteLine("cookie.txt のセッションが切れている可能性があります（meta.status=400）");
                    }
                    return false;
                }
                var teibanRes = FetchWithRetry<TeibanKeysRoot>("https://nvapi.nicovideo.jp/v1/ranking/teiban/featured-keys", null, "定番区分一覧");
                if (teibanRes == null || teibanRes.Data?.Items == null)
                {
                    if (System.Threading.Interlocked.CompareExchange(ref _meta400Seen, 0, 0) == 1)
                    {
                        StatusLog.WriteLine("cookie.txt のセッションが切れている可能性があります（meta.status=400）");
                    }
                    return false;
                }

                // r18 は cookie（user_session）＋R18 表示設定が要る。cookie を読めたのに
                // ジャンル一覧に r18 がなければ、セッション切れ／R18 設定の可能性を明示する。
                // cookie が読めていない場合は上のメッセージで既に言っているためここでは出さない。
                if (!string.IsNullOrEmpty(_cookie) && !genreRes.Data.Genres.Any(g => g.Key == "r18"))
                {
                    StatusLog.WriteLine("cookie.txt は読み込みましたが r18 を取得できませんでした（セッション切れ／R18 表示設定の可能性があります）");
                }

                var categories = BuildCategories(genreRes.Data.Genres, teibanRes.Data.Items.Where(k => k.IsEnabled).ToArray());

                // トレンドタグ展開（RankApi2JsonDaily と同型）。失敗してもジャンル本体は取得できるため警告に留める
                var trendCategories = new List<Category>();
                foreach (var cat in categories.ToList())
                {
                    if (!cat.IsEnabledTrendTag || string.IsNullOrEmpty(cat.FeaturedKey)) continue;
                    var trendRes = FetchWithRetry<TrendTagsRoot>(
                        $"https://nvapi.nicovideo.jp/v1/ranking/teiban/featured-keys/{Uri.EscapeDataString(cat.FeaturedKey)}/trend-tags",
                        null, $"トレンドタグ:{cat.Label}");
                    if (trendRes == null || trendRes.Data?.TrendTags == null)
                    {
                        StatusLog.WriteLine($"---- {cat.Label} のトレンドタグを取得できませんでした（タグ別ランキングは取得しません） ----");
                        continue;
                    }
                    foreach (var tag in trendRes.Data.TrendTags)
                    {
                        if (tag == cat.Label) continue; // ジャンル名と同じタグは二重取得になるため対象外
                        trendCategories.Add(new Category
                        {
                            Label = cat.Label,
                            GenreKey = cat.GenreKey,
                            FeaturedKey = cat.FeaturedKey,
                            Tag = tag,
                            IsGenre = cat.IsGenre,
                            IsTeibanRank = true
                        });
                    }
                }
                categories.AddRange(trendCategories);

                if (categories.Count == 0) return false;

                var results = new List<Ranking>[categories.Count];
                int anyFailed = 0;
                int completed = 0;
                StatusLog.WriteLine($"当日分を取得中... 全{categories.Count}カテゴリ");
                var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism };
                Parallel.ForEach(categories.Select((cat, index) => (cat, index)), parallelOptions, pair =>
                {
                    var list = new List<Ranking>();
                    if (!FetchCategory(pair.cat, list))
                    {
                        System.Threading.Interlocked.Exchange(ref anyFailed, 1);
                    }
                    else
                    {
                        results[pair.index] = list;
                    }
                    // 万単位の取得で止まって見えるのを防ぐため、一定カテゴリごとに進捗を出す
                    int done = System.Threading.Interlocked.Increment(ref completed);
                    if (done % ProgressLogInterval == 0 || done == categories.Count)
                    {
                        StatusLog.WriteLine($"当日分を取得中... {done}/{categories.Count} カテゴリ");
                    }
                });

                // カテゴリ取得中に 400 が出たら、ここでもセッション切れを明示する
                // （一覧取得時だけ出すと、実際に起こりやすいカテゴリ取得時の cookie 切れが静かに隠れる）
                if (System.Threading.Interlocked.CompareExchange(ref _meta400Seen, 0, 0) == 1)
                {
                    StatusLog.WriteLine("cookie.txt のセッションが切れている可能性があります（meta.status=400）");
                }

                // 1 カテゴリでも失敗したら当日分全体を失敗にする。部分取得のまま成功扱いにすると
                // 呼び出し側が従来 JSON にフォールバックせず、欠けた当日分で集計してしまうため
                if (anyFailed == 1) return false;

                var taskResultList = results.Where(r => r != null).ToList();
                if (taskResultList.Count == 0) return false;
                rankings = Ranking.MergeRankingList(taskResultList);
                if (rankings.Count == 0) return false;
                StatusLog.WriteLine($"当日分のデータを取得しました（{rankings.Count}件）");
                return true;
            }
            catch (Exception ex)
            {
                ErrLog.GetInstance().Write(ex);
                rankings = new List<Ranking>();
                return false;
            }
            finally
            {
                // 成功・失敗どちらでも共有 HttpClient を破棄する（接続を残さない）
                DisposeHttpClient();
            }
        }
    }
}
