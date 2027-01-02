# nicorankLib 構造（nicorankLib.md）

`nicorankLib/` — .NET Framework 4.8 の集計コアライブラリ。全プロジェクトの共通基盤。
詳細仕様（計算式・出力形式）は `../specs.md` を参照。

## ディレクトリ構成

```
nicorankLib/
├── Factory/       モード分岐（ModeFactoryBase / Weekly / Tyukan / SP）
├── Analyze/       集計パイプライン・入力・過去データ管理
│   ├── RankingAnalyze.cs   パイプライン制御
│   ├── Input/              入力（JsonReader系 / SPAnalyze / TyukanAnalyze / TagRankAnalyze）
│   ├── Official/           公式ランキング DB 管理（RankingHistory）
│   ├── Option/             オプション処理（Basic: 順位計算前 / Ext: 順位計算後）
│   └── model/              ドメインモデル（Ranking / DB / EAnalyzeMode / 各種 JSON モデル）
├── output/        出力（OutputBase 派生 8 クラス）
├── api/           NicoApi（動画情報取得・キャッシュ）
├── SnapShot/      スナップショット取得・DB 登録
├── Common/        Config（設定シングルトン）/ NicoRankXml
├── Util/          ユーティリティ（SQLiteCtrl / StatusLog / ErrLog / TextUtil 等）
└── Settings.cs    空（実質未使用。設定は Config が nicorank.xml から読む）
```

## Factory（モード分岐）

| クラス | 責務 |
|---|---|
| `ModeFactoryBase` | 抽象基底。`AnalyzeRank()` は `RankingAnalyze.AnalyzeRank` を呼び結果を `RankingList` に格納。`LastFailureDetail` で保持する `RankingAnalyze` の直近失敗理由を画面へ公開する（Issue #59）。出力系は抽象メソッド（`CreateAnalyzer` / `CreateHistory` / `CreateOutputCSV` / `CreateNRMRank` 等）。`IDisposable`（保持する `RankingAnalyze` の破棄に委譲。`RankingList` は破棄しない。Issue #44） |
| `ModeFactoryWeekly` | 週間集計。メンテ日は `RankingHistory.CheckMaintananceDay` で中間集計に代替。BasicOption: HiddenMovieDelete → SabunReader → LastRankReader → GenreInfoReader。ExtOption: FavoriteTagReader → UserInfoReader → TyokiHantei |
| `ModeFactoryTyukan` | 中間集計。TyokiHantei = null、履歴DB登録なし。`CreateNRMRank1000` は固定 1000 位。`SetUseRealtime` の値を `TyukanAnalyze` へ渡す（既定 false） |
| `ModeFactroySP` | **ファイル名タイポは元コードのまま**。`ModeFactoryWeekly` 継承。4種の入力ファイルを `SetInputFile` で設定（analyzeDB / baseDB / movieList / 前回結果CSV）。`useKariSyukei`（省略時false）が真なら動画IDリストを使わず、`SPKariMovieListProvider` で基準日以降の週刊300位以内から候補IDを作る（0件・抽出失敗は中断。前回CSVは任意。Issue #54） |
| `ModeFactoryTagRank` | タグ検索集計。`ModeFactoryWeekly` 継承・SP相当（履歴null・7種出力）。SnapshotDB時は `TagRankAnalyze`＋Base有無で `SnapShotSabunReader` / `TagRankTotalReader` を切替。v2最新値時（`Query.UseLiveCounter`）はDB不要で `TagRankLiveSabunReader` / `TagRankLiveTotalReader` を切替（集計日=実行日）。前回CSV・基準DBは任意 |

## Analyze / RankingAnalyze

`RankingAnalyze.cs` — 集計パイプライン制御。`IDisposable`（所有する BasicOption 群を一括破棄する。冪等・null 安全・1件失敗でも継続して `ErrLog` に記録。Input と Ext は破棄対象外。Issue #44）。

```
AnalyzeRank():
  Input.AnalyzeRank(out rankingList)   … データ取得
  BasicOptionBase.AnalyzeRank(ref list) … 順位計算前の付加処理
  calcRanking(list)                    … 順位計算（6種を Task.Run で並列）
  RankTotal 順にソート
  IExtOptionBase.AnalyzeRank(list)     … 順位計算後の付加処理
```

`calcRanking` の6種の順位（すべて並列）: 総合（PointTotal 降順）/ 再生 / コメント / マイリスト / いいね / カテゴリ（`!isDelete` のみ、Category グループごとに PointTotal 降順）。同点時は `RankingIdComparer`（種別→数字の数値認識、失敗時はOrdinalフォールバック）で決定的にする（Issue #34）。順位値は連番維持。

- **失敗時は必ず `ErrLog` へ記録する（Issue #59）**: 入力・BasicOption・ExtOption の `AnalyzeRank` が false のとき、失敗段階と入力の `LastFailureDetail` を `ErrLog.Write` してから false を返す。従来は入力側が無言で false を返す経路があり、「エラーログを確認してください」と表示しても `nicorankerr.log` が作られなかった。catch も例外を記録した後に false を返す（旧実装は記録後に true を返し、例外時も成功扱いだった）。失敗理由は `RankingAnalyze.LastFailureDetail` に保持し、`ModeFactoryBase` 経由で画面のエラーダイアログにも表示できるようにする（固定文だけでは原因が分からないため）
- **入力失敗のログ抑止フラグ**: コンストラクタの `suppressInputFailureLog`（既定 false）が true のときは、入力取得失敗時の `ErrLog` と汎用エラー表示を出さない。`TyukanAnalyze` の日次入力（当日404を前日までで続行する正常系）と先取り入力（失敗時は実日のみで続行）が、呼び出し側の案内と二重にならないようにするためである。

## Analyze/Input

| クラス | 責務 |
|---|---|
| `InputBase` | 抽象基底。`AnalyzeDay` / `AnalyzeRank(out List<Ranking>)` を規定。`LastFailureDetail`（Issue #59）に直近の失敗理由（URL・状態等）を具象入力が設定し、`RankingAnalyze` がログへ残す |
| `JsonReaderBase` | 公式過去ランキング JSON 取得の基底。`file_name_list.json` → ジャンル別 JSON を `Config.ThreadMax` 並列でダウンロード → `Ranking` に変換 → `MergeRankingList` で重複 ID マージ。旧 `CheckAnalyzeTime` の時刻判定は撤去（Issue #59）。404 と通信エラーを `LastFileListStatus`（`TxtDownloadStatus`）で区別し、200 かつ `[]` を `LastFileListWasEmpty` で「データなしマーカー」として保持する（Issue #53）。取得失敗・JSON解析失敗・例外では `LastFailureDetail` に URL と状態を保持する（Issue #59）。`BuildJsonTargetURL(term, date)` と `URL_FILENAME` / `DownloadTimeoutMs` をチェッカーと共用。`TryDownloadText` はテスト差し替え用の virtual |
| `OldlogAvailabilityChecker` | `file_name_list.json` の取得結果から更新状況を判定（Issue #59）。200 で正しい JSON 配列（`[]` 含む）は `Available`、404 は `NotPublished`、通信エラー・429・壊れた JSON は `Failed`（理由付き）。`CheckDaily` / `CheckWeekly` があり、`TryDownloadText` を差し替えてテストする。更新有無を時刻で推測しないための共通入口 |
| `OldlogDateResolver`（static） | oldlog の更新有無に応じた日付決定の純粋関数（Issue #59）。`GetLatestMondayOnOrBefore`（直近月曜）/ `GetMondayBefore`（厳密に前の月曜）/ `NormalizeMondayBefore`（基準日を対象日より前の月曜へ正規化）/ `ResolveWeeklyTarget`（候補月曜が Available なら採用、NotPublished なら1週前を確認し、前週も NotPublished ならエラー、Failed はフォールバックせずエラー）。UI・週刊対象日・テストで共用 |
| `JsonReaderWeekly` | 週刊用。`setAnalyzeDay` は月曜への正規化のみ（公開状況は `OldlogDateResolver` と oldlog の実ファイルで判定）。JSON取得後に oldlog 配布の `ApiXML.db` を `ApiXmlCacheImporter` で取り込む（失敗時は本地継続。Issue #40） |
| `JsonReaderDaily` / `Weekly` / `Monthly` / `Total` | 種別ごと。Weekly は月曜まで、Monthly は1日まで正規化する（時刻判定なし。Issue #59） |
| `SPAnalyze` | SP 用。動画 ID リスト（改行区切り）を読み込み Ranking リスト化。仮集計では `IEnumerable<string>` を受け取る ctor でID列を直接 Ranking 化する（Issue #54） |
| `NgMovieList`（static） | タグ検索のNG動画リスト読み込み（Issue #61）。1行1動画IDのテキスト/CSVを前後空白除去・空行無視で正規化し、ID集合にして重複を除く（SPの動画IDリストと同じ正規化に集合化を加え、大文字小文字は区別する）。`TryLoad` は読み込み失敗時に理由を返し、`TagRankAnalyze` は検索前に失敗させて集計を中断する |
| `TagRankAnalyze` | タグ検索用。snapshot v2 ライブ検索でID列を生成（件数→5万判定→100件×直列→重複除去・ID順）。`LiveCounters`（ID→4数値）も保持しv2最新値モードの材料にする。差分は後段の SabunReader / TotalReader が行う。`Query.NgListPath` 指定時は取得後にNG IDを `rankingList`・`LiveCounters` から除外し、読み込み件数・除外件数・集計対象件数を `StatusLog` に出す（Issue #61） |
| `TyukanAnalyze` | 中間集計。`Dailylog.db` を使用。対象日リスト（メンテ日除外）を日別に `JsonReaderDaily` で集計し Dailylog に INSERT → 期間合計で中間ランキング生成。当日行が無く当日のデイリー JSON が 404 なら当日だけを実効対象日から除いて前日までで続行し、`Dailylog` には書かない（Issue #59。前日以前の失敗・通信エラー等は失敗）。`UseRealtime`（画面の `chkTyukanRealtime`、既定 false）が ON のときだけ末尾実日の次日を `NvApiDailyReader` で先取りし、差分を Dailylog に書かず ID 単位でメモリ合算する（Issue #58）。先取り日は通常「当日を除いた後の末尾実日+1」で、実日0日ならスキップした当日を先取り日として直接取得を試し、成功すれば先取り分だけで成功する。実効0日の失敗詳細には未更新日の URL/状態・先週基準日・対象期間・対処方法を含め、画面のダイアログとログで原因を確認できるようにする。`Dailylog` の実日行は過去日・当日を問わず既存行を使い回す |
| `NvApiDailyReader` | 末尾実日の次日を先取りする nvapi 直接取得（`term=24h`）。ジャンル/定番/トレンドタグを並列 5・各カテゴリ最大 20 ページ取得し、`JsonReaderBase` と等価に `Ranking` 化する。`cookie.txt` があれば `user_session` 付与、なければ cookie なし（r18 は欠け、`StatusLog` に出す）。1 カテゴリでも失敗したら全体 false（呼び出し側は先取りを諦めて実日分で集計）。`FetchJson` はテスト差し替え用の virtual |

## Analyze/Official

`RankingHistory.cs` — LogOfficial.db（公式過去ランキング DB）の更新・参照。`IDisposable`。

- `Open()` / `Close()`: LogOfficial を開閉（注入済みの開接続は再利用）
- `EnsureMigrated()`（`IDbMigratable`）: RankingDate確保＋DBVersion確保＋Ver1でSoHistory・prune用索引・古いRanking削除・Movie廃止。集計開始時に司令塔から呼ばれる
- `UpdateOfficialRankingDB()`: RankingDate の `Max(集計日)+1`（初期値 20190610）からカレンダー上の今日までを日別に取得・登録（時刻による打ち切りは撤去。Issue #59）。結果は `DailyRankingFetchResult` で4区分する（Issue #53）。daily を基準にし、daily が取れていない日は total 等にデータがあっても登録しない。`NoData`（daily の `file_name_list.json` が `[]`）はダイアログなしでメンテ日登録、`NotFound`（404）は当日ならスキップして続行・過去日なら確認ダイアログ、`Failed`（通信エラー・200だが0件）はメンテ日と誤認せず中断する。404 は `TxtDownLoad(retryOnNotFound: false)` で即断念する
- `CheckMaintananceDay(DateTime)`: RankingDate でメンテ日判定
- `CheckSoMovieNeedSabun(id, baseTime)`: 公式チャンネル動画（so）の差分取得判定。過去ランキング既出なら差分データ、なければ `ranking = null`（差分なし）。`Ranking` に見つからない場合は `SoHistory`（消えた行のうち最新の差分元）を基準日以前の行に限って参照し、それもなければ新着扱いとする。`SoHistory` 表自体がない旧DBでも新着扱いで正常終了する。DB 非オープン・例外時は false
- `GetRankingSabunDataLogOfficial(id, baseTime, baseTime2)`: 過去ログから差分候補を取得（7日間に無ければ baseTime 以降の最古データを採用）
- `ISQLiteCtrl` コンストラクタ注入可

## Analyze/Option

### Basic（順位計算前に実行、`AnalyzeRank(ref List<Ranking>)`）

基底 `BasicOptionBase` は `IDisposable` であり、空の仮想 `Dispose` を持つ。なぜ基底で契約するか: 呼び出し側（`RankingAnalyze`）はリストとして一括破棄するため、個別の型を知らなくても破棄できる必要があるから。資源を持たない派生は空実装のまま何も書かず、資源を持つ派生だけ `override` する（Issue #44）。注入された接続は呼び出し側の所有物のため破棄せず、自前生成分のみ破棄する（`_ownsDbCtrl` フラグ。`SpMovieInfoFallback` と同一流儀）。

| クラス | 責務 |
|---|---|
| `HiddenMovieDelete` | サムネイル `/video_deleted` の動画を `isDelete=true` に |
| `SabunReader` | 基準日との差分計算。so 動画は差分が取れなければ ID 番号で新着判定（so40000000 未満は新着偽造で isDelete）。DB エラー等で判定不能な場合も isDelete |
| `LastRankReader` | NicoranHistory.db の Lastresult から前回総合ランク/ポイントをセット |
| `LastRankCsvReader` | SP 用。前回 result CSV から前回順位を付与 |
| `GenreInfoReader` | カテゴリ不明の動画を NicoApi で補完。失敗しても中断せず空欄のまま残す（Issue #40） |
| `MovieInfoReader` | NicoApi で動画情報（タイトル・投稿日）を取得。失敗しても中断せず空欄のまま残す（Issue #40） |
| `SnapShotSabunReader` | SP 集計の中核。スナップショット DB 2本（AnalyzeDB/BaseDB）の累積値差分を計算。動画情報の後に `SpMovieInfoFallback` で予備補完し、残欠落には削除目印を付ける（Issue #40）。`Dispose` を `override` して自前接続のみ閉じる（Issue #44） |
| `SpMovieInfoFallback` | SPの予備補完（Issue #40・案B）。タイトル空欄分だけ LastResult 最新タイトル（種別=Weekly優先の2段引き）＋LogOfficial 期間内初見日で埋める。新規取得なし・失敗でも中断しない |
| `SPKariMovieListProvider` | 仮集計の候補ID抽出（Issue #54）。`LastResult` から「種別=Weekly・総合ランク300位以内・集計日>=基準日」を `DISTINCT`・ID順で抽出する。既定上限は `DefaultRankLimit`（300）。`ISQLiteCtrl` 注入可・注入接続は閉じない。参照した週刊の最新集計日も返し、ログの鮮度表示に使う |
| `TagRankTotalReader` | タグ検索の基準DBなし専用。AnalyzeDBの累積値をそのまま集計値にする（差分なし）。`Dispose` を `override` して自前接続のみ閉じる（Issue #44） |
| `TagRankLiveTotalReader` | v2最新値の基準DBなし専用。`TagRankAnalyze.LiveCounters` をそのまま集計値にする（DB不要。`ApplyLiveTotals` は純粋処理で共用） |
| `TagRankLiveSabunReader` | v2最新値の基準DBあり専用。Target=ライブ値・Base=基準日DBで差分計算（新着救済はSabunReaderと同一）。動画情報の後に `SpMovieInfoFallback` で予備補完する（Issue #40）。`Dispose` を `override` して自前接続のみ閉じる（Issue #44） |

### Ext（順位計算後に実行、`bool AnalyzeRank(List<Ranking>)`）

`IExtOptionBase` は破棄契約を持たない。なぜ付けないか: インターフェースであり .NET Framework 4.8 の C# では空の既定実装を付けにくく、現状の実装（`FavoriteTagReader`・`UserInfoReader`・`TyokiHantei`）は呼び出しごとに自前接続を生成して `finally` で破棄するため持ち越しがないから（Issue #44 で見送り）。将来の net8 移行時に再検討する。

| クラス | 責務 |
|---|---|
| `TyokiHantei` | **長期動画判定**。NicoranHistory.db の History で過去ランクイン回数を数え、今回含め3回目以降を長期リストに。`Output/長期動画リスト.txt` 出力。`ModeFactoryBase.GetRank()` が件数を紹介枠に加算（門番拡張） |
| `FavoriteTagReader` | LogOfficial.db の Ranking.人気のタグ＋ApiXML.db のタグロック（全件・定義順）を FavoriteTags（List・挿入順）に取得（UserEnd 以内 or カテゴリ1位）。件数上限なし（Issue #27） |
| `UserInfoReader` | NicoApi でユーザー名/アイコン情報を取得（未取得のみ） |

## Analyze/model

- `Ranking` — 集計結果1件。`CalcPoint()`（ポイント計算、キャッシュ付き）・`PointCalcReset()`・`MergeRankingList`・`IsChannel`（`so` 始まり）。`DeletedTitlePrefix`＋`ApplyDeletedTitleMarker()`（情報欠落時の目印付け。Issue #40）。計算式の詳細は `../specs.md` セクション2
- `RankingIdComparer` — 動画IDの決定的な比較子（Issue #34）。種別→数字の数値認識、同点時だけ呼ばれるThenBy二次キー用
- `EAnalyzeMode` — Weekly / SP / Tyukan / Daily / Mothly（タイポ）/ TagRank / Unknown
- `DB` — DB ファイルパス定数（`LOG_OFFICEIAL` / `NiCORAN_HISTORY` / `LOG_SNAPSHOT`）
- `RankGenreJson` / `RankLogJson` — 公式ランキング JSON のデシリアライズ用モデル（`JsonReaderBase` / `RankApi2Json` で使用）

## output

`OutputBase`（抽象基底、`Execute(IReadOnlyList<Ranking>)`）の派生:

| クラス | 生成物 |
|---|---|
| `NrmOutput` | `rank.txt` / `rankED.txt` / `rank{UserNum}.txt` / `rank1000.txt`（TSV・タグ最大3件。全件はCSV・JSONのみ）。`GetDisplayTags()` でカテゴリ同名除外。ユーザーアイコン名は `ImageFileNaming` と共通（Issue #56） |
| `ResultCsv` | `result(UTF8).csv`（30列・人気のタグは4列目・全件。SJISは生成停止）。ユーザーアイコン名は `ImageFileNaming` と共通（Issue #56） |
| `ResultJsonRankDB` | `result_DB登録用(UTF8).json` |
| `ResultImagegetBase`（abstract） | 画像 DL キュー出力基底（.irv 形式） |
| `ResultImagegetMovieIcon` | `queue.irv`（動画サムネイル、ED枠まで）。ファイル名は `ImageFileNaming.GetMovieFileName` に委譲（Issue #56） |
| `ResultImagegetUserIcon` | `queue_UserIcon.irv`（ユーザーアイコン、`UserInfo.Num` の範囲＝上位＋カテゴリ1位。`UserNum=0` なら全件）。ファイル名は `ImageFileNaming.GetUserIconFileName` に委譲（Issue #56） |
| `ResultHistory` | NicoranHistory.db へ登録（History / LastResult / LastResultInfo）。LastResultのJSON列はVer0移行でDROP済みのためINSERT対象外（Issue #28）。`EnsureMigrated()`（`IDbMigratable`）は集計開始時に旧スキーマ移行＋SP行削除＋JSON列DROP＋VACUUM＋DBVersion確保 |

出力先は `Output/`（`ModeFactoryBase.OUTPUTDIR`、カレントディレクトリ相対・固定）。実行順は `ModeFactoryBase.AnalyzeRank()` 内で生成した各 OutputBase の `Execute()` を順次呼ぶ。

## api

- `NicoApi` — getthumbinfo API 取得 + `DB/ApiXML.db`（NicovideoThumb）キャッシュ。`Parallel.ForEach`（`Config.ThreadMax`。設定がなければ既定4）。失敗時は全スレッド一時停止 + 指数バックオフ（pitfalls 参照）。`GetUserInfo/GetMovieInfo` は表示補完のみで除外しない・最新行読み（Issue #40）。`OpenDB(path)` で既定外の場所も開ける（oldlog配布DB作成用）
- `ApiXmlCacheImporter` — 週刊キャッシュの受け渡し（Issue #40）。`EnsureNicovideoThumbTable`（表確保）・`ImportWeeklyCache`（日付フォルダから取得→取込。失敗時は本地継続）・`MergeCacheFile`（新しい取得日だけ置き換え。5000件バッチ）
- `ThumbnailUrlResolver` — サムネイルURLの解決（Issue #56）。`NormalizeToBaseUrl`（末尾 `.L`/`.M` とクエリを落として base 化）・`ParseServerResponse`（視聴ページHTMLの `server-response` を `HtmlDecode` → `JObject` で `ogp`/`player`/`short` 取得。無ければ `og:image`）・`BuildCandidateUrls`（既定 `.L`→base、高画質 short→ogp→player→`.L`→base）。ネットワークは使わず単体テスト可能
- `model/ThumbinfoBase` / `model/VideoResponse` — レスポンスデシリアライズ用 POCO。`GetUserID/GetUserName/GetUserIconUrl` はユーザー動画なら `user_*`、チャンネルなら `ch_*` を返す

## SnapShot

- `SnapController` — スナップショット一括取得エントリ。20070306 から現在まで 15 日間隔でループ。直近1年以内は 1000 再生制限なし URL、それ以前は制限あり URL。10000 件ごとに `SnapShotDB.RegistDB`
- `SnapShotVersionChecker` — 更新チェック（Issue #38）。version エンドポイントの `last_modified` と実行日をJST日付比較し更新済み/未更新/確認不能の3値を返す。取得実行はしない（事後動作は呼び出し側）。日時パースは `DateParseHandling.None`（pitfalls 項目22）
- `SnapShotVersionPoller` — 更新待ち制御（Issue #38）。5分ごと再チェック・最大1時間（定数化）。時計・待機は注入可（単体テストで実時間待ちなし）
- `SnapShotAnalyze` — snapshot API リクエスト構築・**直列ページング**（offset昇順・重複なし）。総件数 5 万超なら期間を狭めて再試行。`":null"` → `":0"` 置換。429はHTTP層（`InternetUtil`）と本文 `meta.status` の2層で検知し、有界リトライ後に失敗を `SnapController` へ伝播する（Issue #57）。直列化で長時間化するため100ページごとに進捗を `StatusLog` へ出す（1回の取得は5万件＝500ページ上限のため、5000ページでは一度も出力されない）。進捗の件数表示は `StatusLog` 経由（WinForm・コンソール・Linux CLIの3経路で受け手を統一するため。Issue #43）
- `SnapShotRequest` — スナップショット検索API v2 の型付きリクエスト（Issue #19）。`q/targets/fields/filters/jsonFilter/_sort/_limit/_offset/_context` を保持し値のみ `EscapeDataString` で URL 生成。`_context` 既定 `WeeklyNicoranProgram`、`_limit/_offset` クランプ。`CreateTagSearch` はタグ検索用（jsonFilter＋数値・日付・種別を `filters[]` で指定。Issue #30）
- `TagConditionParser` — タグ条件式（`A B|C*`）を jsonFilter に変換（Issue #30、条件式は #55 で空白ANDへ変更）。空白=AND（全角スペース・タブも区切り、全角は半角へ正規化）・`|`=OR・語尾の `*` だけ `tags` 部分一致・それ以外の位置の `*` はタグの文字。`&` はタグの文字。空条件・空ORグループはエラー
- `TagSearchQuery` — タグ検索条件の受け渡し用 DTO（Issue #30）。`UseLiveCounter`（既定false。真ならv2最新値モード。Issue #35）。`NgListPath`（既定空文字。空ならNGなし。Issue #61）
- `TagSnapshotTimestamp` — データ時点ラベルの純粋整形（Issue #39）。`Format`（JST日＋05:00固定）・`TryFormat`（確認不能時はfalse）・`DataHour`／`DataMinute` 定数を持つ。UIから分離して単体テストで縛る
- `SnapShotDB` — `LogSnapshot{yyyyMMdd}.db` の作成・登録（5000件バッチコミット・INSERT OR IGNORE・パラメータ再利用）。`ISQLiteCtrl` 注入可。旧 JSON ファイル読込（`GetJsonData`）も保持
- `SnapShotJson` — レスポンス POCO。`MetaJson` は `status` / `totalCount` / `id` に加え、429のログ・注記特定用の `errorCode` / `errorMessage` を保持する（リトライ判定は `meta.status` 非200。Issue #57）

## Common

- `Config` — **シングルトン**。`nicorank.xml` を `NicoRankXml` にデシリアライズして保持。ほぼ全クラスから参照。`IsSP` フラグで RANK/RANKED/UserInfo/POINT が SP 用 XML 節に切り替わる。`IsTagRank` で TAGRANK 節に切り替わる（節なし・項目欠落は週間フォールバック。Issue #30）。OFFSET4種（`CalcCommentKind`／`CalcCommentUnderLimit`／`CalcMyListKind`／`CalcPlayKind`／`CalcPointAllKind`）はIssue #39でSP／TAGRANK節別化し、読み取りは節内に対応要素があれば節内値・なければ共通を使う（項目単位フォールバック。1項目だけ変えたい要求への適合と既存XML互換のため）。書き込みはモード別の節へ書く（なければ共通の現在値を引き継いで生成し、共通への波及を防ぐ）。集計中はタブ切替を止めてモード変化を防ぐ
- `NicoRankXml` — nicorank.xml の POCO 群（`TAGRANK` は SP 同型。Issue #30）。`SP`／`TAGRANK` 節はIssue #39でOFFSET4種（`COMMENT_OFFSET`／`MYLIST_OFFSET`／`PLAY_OFFSET`／`POINTALL_OFFSET`）を任意要素として持てる。なければ共通の最上位要素を使う

## Util

| クラス | 責務 |
|---|---|
| `SQLiteCtrl : ISQLiteCtrl, IDisposable` | SQLite 接続管理（`Microsoft.Data.Sqlite 10.0.11` + `SQLitePCLRaw 2.1.12`）。`Open()`（`Data Source="<path>";Pooling=False;Default Timeout=30` 文字列構築 + PRAGMA 4種・失敗時継続。`lib` 集約で `probing`）/ `OpenInMemory()`（`Data Source=:memory:`）/ `Close()` / `Dispose()`。`Connection` は `SqliteConnection` 型 |
| `ApiUrlBuilder` | GETクエリ付きURL組み立ての静的ヘルパー（Issue #19）。キーはそのまま・値は `EscapeDataString`、`?`/`&` 切替、null/空対応 |
| `ISQLiteCtrl` | SQLite 操作の抽象化（`SqliteConnection` 公開。テストでインメモリ実装に差し替え） |
| `IDbMigratable` | 集計開始時のDB更新確認IF（`TargetDb` / `EnsureMigrated()`。実処理は各DB担当クラスが持つ。Issue #28） |
| `DbMigrationCoordinator` | 集計開始時の更新指示の司令塔（`EnsureAllAtAnalyzeStart()`。失敗時は中断。具象には依存しない。Issue #28） |
| `DbOptimizer`（static） | 手動DB最適化の実行本体（Issue #32・壁打ちコメント準拠）。`GetDefaultTargets()`（4DB・UI表示順）/ `Optimize(dbPath[, today])`（不在はスキップ・DBごとにDROP→DELETE→VACUUM・削除行数＋実行前後サイズ付き結果）/ `CutoffOneYearAgo()`（実行日起点の1年前yyyyMMdd）/ `FormatFileSize()`。ApiXML／Dailylogのパス定数も持つ |
| `WeeklyGapChecker`（static） | 週刊集計の抜けチェック本体（Issue #45）。`GetExpectedMondays()`（直近月曜から週数分）/ `FindMissing()`（実績・メンテ除外で抜け判定。判定失敗は抜け側）/ `ExcludeTargetDay()`（自動警告用に対象日を除外）/ `ReadWeeklyDates()`（LastResult Weeklyの集計日一覧）/ `IsMaintenance()`（RankingDate判定）/ `Check()`（接続注入版とパス版。UIは名前付き引数で呼ぶ）/ `FormatMissing()`。通常13週（`DefaultLookbackWeeks`）・1年52週（`YearLookbackWeeks`）・週の日数は `DaysPerWeek` に定数化。UI は未公開の当日週を期待週に含めないよう、公開確認済みの直近対象日を `today` に渡す（Issue #59） |
| `RetryPoller` | 「失敗したら一定間隔で再試行し、一定時間で打ち切る」制御（Issue #51）。`RetryInterval`=5分 / `Timeout`=1時間（定数）。`RunUntilSuccess(Func<bool>, Action<string>)` は初回即実行→失敗ごとに5分待機。予算は**このインスタンスで最初に失敗した時点**からで、呼び出し（ジャンル一覧／term）をまたいで共有する（oldlogの最悪2時間を避けるため）。`sleep`/`clock` はテスト用に差し替え可能。attempt の例外は捕捉せず呼び出し元へ伝播させる（取得失敗は false 契約。1時間リトライでバグを隠さないため）。`SnapShotVersionPoller` とは用途が違うため別クラス（待機値は同じ） |
| `StatusLog` | 静的。`IStatusLogWriter` を注入するプラグイン方式（UI 側が実装を注入。未設定なら何も出さない）。ライブラリ層の進捗・状態通知・成否報告の唯一の表示経路（Issue #43。`--help` と受け手自体を除く） |
| `ErrLog` | シングルトン。`nicorankerr.log` に追記（UTF8）。例外の詳細の記録先（Issue #43）。`Close()` で非 SilentMode ならキー入力待ちの表示のみ行う（入力待ち自体はしない） |
| `DateConvert` | 日付 ↔ 文字列（yyyyMMdd / yyyyMMddHHmmss）変換 |
| `InternetUtil` | HTTP ダウンロード（UA "WeeklyNicoranProgram"）。最大20回リトライ。403 相当（application/xml の ProtocolError）は即断念。それ以外は指数バックオフ。HTTP 429 は `TooManyRequests` として区別し、`Retry-After` 優先・5秒起点の指数バックオフ（上限60秒）で最大5回試行する（Issue #57）。`GetTooManyRequestsDelay` は本文 `meta.status=429` の再試行でも共用する |
| `IHttpDownloader` / `HttpWebDownloader` | 画像・HTML取得の抽象と実装（Issue #56）。`HttpWebRequest` で 403/429/404/5xx/通信エラーを区別し、タイムアウト30秒。画像DLでは書きかけファイルを削除する。既存 `InternetUtil` はリトライ回数・タイムアウトが今回の仕様に合わないため流用しない |
| `ImageDownloader` | サムネイル・ユーザーアイコンの直接DL本体（Issue #56）。順次処理・`DownloadIntervalMs`=200ms・`RetryCount`=2・404は次候補・403/429は即見送り・既存スキップ/上書き（`.tmp`→`File.Replace`）・UserID重複排除・`IProgress` 通知。待機処理はテスト用に注入可 |
| `ImageFileNaming`（static） | 既存 `.irv` と同じファイル名の純粋関数（Issue #56）。動画 `{RankTotal}.jpg`、ユーザー `{UserID}.jpg` / チャンネル `ch{UserID}.jpg` |
| `RegLib` | 正規表現置換ラッパー |
| `UIConfig` | シングルトン。SilentMode（既定 true）/ LocalXml。`GetWch` は常時既定値を返し入力待ちしない（Issue #43。どちらも書き換えなしのデッドフラグであり、削除は別タスク） |
| `Text/CsvUtil` | CSV/TSV 書き込み・読み込み（TextFieldParser） |
| `Text/TextUtil` | テキスト読み書き。文字コード自動判別（JIS/EUC/SJIS/UTF8/Unicode/ASCII）。`ReadCsv` はカラム名から動的に検出して Ranking リスト/辞書に変換（新旧両対応・人気タグはOption・マイリストポイントを含む補正系・ポイント内訳と運営列は読取対象外。ファイル不在時は false + 空 List） |
| `Text/XmlSerializerUtil` | XmlSerializer ラッパー |

## 依存関係の要点（new の一覧）

| クラス | new する | new される場所 |
|---|---|---|
| `RankingAnalyze` | InputBase, BasicOption 群, ExtOption 群 | ModeFactory 3種、`TyukanAnalyze.calcDailyRank` |
| `RankingHistory` | SQLiteCtrl, JsonReader 4種 | ModeFactoryWeekly, TyukanAnalyze, SabunReader, frmMainSyukei |
| `SabunReader` | RankingHistory | ModeFactoryWeekly, TyukanAnalyze |
| `TyokiHantei` | SQLiteCtrl | ModeFactoryWeekly |
| `SnapShotSabunReader` | SQLiteCtrl×2, MovieInfoReader, SpMovieInfoFallback | ModeFactroySP |
| `SPKariMovieListProvider` | SQLiteCtrl（NicoranHistory） | ModeFactroySP（仮集計時） |
| `SpMovieInfoFallback` | SQLiteCtrl×2（NicoranHistory・LogOfficial。失敗時は開かず続行） | SnapShotSabunReader / TagRankLiveSabunReader |
| `TagRankLiveSabunReader` | SQLiteCtrl, MovieInfoReader, SpMovieInfoFallback | ModeFactoryTagRank |
| `NicoApi` | — | GenreInfoReader / MovieInfoReader / UserInfoReader |
| `ModeFactory*` | — | `frmMainSyukei.cs`（Weekly:86 / Tyukan:93 / SP:99 で切替） |

テスト容易性のための `_dbCtrlOverride` パターン（`ISQLiteCtrl` コンストラクタ注入）は `RankingHistory` / `TyukanAnalyze` / `SnapShotSabunReader` / `LastRankReader` / `TyokiHantei` / `FavoriteTagReader` に実装済み。
