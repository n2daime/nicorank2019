# テスト構成（testing.md）

## 実行コマンド

```powershell
dotnet restore
dotnet test UnitTest/UnitTest.csproj
```

- 環境: **.NET Framework 4.8 ターゲットだが .NET 10 SDK でビルド・実行**（Windows）
- テストフレームワーク: MSTest 3.5.2 / モック: Moq 4.20.72
- 全 **514 件**のテストが PASS（内訳はテスト実行で確認する。#31で15件・#38で17件・#40で20件・#39で16件・#44で10件・#43で2件・#36で13件・#45で35件・#47で25件・#51で6件・#53で15件・#55で7件・#56で59件・#57で13件・#58で19件・#59で26件・#61で9件を追加）

## 構成

```
UnitTest/
├── UnitTest.csproj          # SDK-style csproj（重要・下記参照）
├── Fixtures/
│   ├── nicorank.xml          # Config テスト用設定ファイル（出力直下にコピー）
│   └── test_ranking.csv      # CSV読み取りテスト用データ
├── Helpers/
│   ├── TestDbHelper.cs       # DB操作テストの基底ヘルパー（インメモリSQLite）
│   ├── TestConfigBuilder.cs  # Config の非公開フィールドをリフレクションで書き換えるテスト用ビルダー
│   └── UnitTestTestDbHelper.cs
└── nicorankLib/
    ├── Util/       UnitTestSQLiteCtrl(12) / DbQuery(10) / DbWrite(9) / DbSchema(8) / DbError(4) / DbCommandReuse(6) / StatusLog(3) / TextUtil(6) / ApiUrlBuilder(7) / DbMigrationCoordinator(12) / UnitTestBaselineDownloader(13) / UnitTestWeeklyGapChecker(18) / UnitTestBaselineRestore(17) / UnitTestAppUpdateChecker(25) / UnitTestRetryPoller(6) / UnitTestOldRankingMarker(3) / UnitTestInternetUtilNotFound(2) / UnitTestInternetUtilTooManyRequests(3) / UnitTestImageFileNaming(8) / UnitTestImageDownloader(29)
    ├── Common/     UnitTestConfig(8)
    ├── output/     UnitTestOutput(8) / UnitTestUserIconNamingConsistency(2)
    ├── SnapShot/   UnitTestSnapShotRequest(13) / UnitTestSnapShotAnalyze(6) / UnitTestTagConditionParser(14) / UnitTestTagSearchRequest(7) / UnitTestSnapShotVersionChecker(12) / UnitTestSnapShotVersionPoller(5)
    ├── Analyze/     UnitTestRankingAnalyze(11) / UnitTestBasicOptionDispose(10)
    ├── Analyze/model/ UnitTestRanking(6) / UnitTestRankingDisplayTags(5) / UnitTestRankingDeletedMarker(2)
    ├── Analyze/Input/ UnitTestTagRankAnalyze(15) / UnitTestNgMovieList(5) / UnitTestJsonReaderMissingDate(5) / UnitTestTyukanAnalyze(15) / UnitTestOldlogAvailability(7) / UnitTestOldlogDateResolver(9)
    ├── Analyze/Official/ UnitTestRankingHistorySoHistory(15) / UnitTestRankingHistoryMissingDate(5)
    ├── Analyze/Option/Basic/ UnitTestTagRankTotalReader(4) / UnitTestTagRankLiveReader(7) / UnitTestSpMovieInfoFallback(4)
    ├── Analyze/Option/Ext/ UnitTestFavoriteTagReader(9)
    └── api/        UnitTestNicoApiLockedTags(6) / UnitTestNicoApiNoDelete(9) / UnitTestApiXmlCacheImporter(5) / UnitTestThumbnailUrlResolver(20)
```

### テスト一覧（観点）

| ファイル | 件数 | 対象・観点 |
|---|---|---|
| `UnitTestSQLiteCtrl` | 12 | SQLiteCtrl の Open/OpenInMemory/Close/Dispose ライフサイクル、二重呼び出し安全性 |
| `UnitTestDbQuery` | 10 | SELECT パターン（PK取得、存在しないID、過去/未来方向、BETWEEN、MAX、COUNT、IFNULL、JOIN、ORDER BY DESC LIMIT 1） |
| `UnitTestDbWrite` | 9 | INSERT（単行/重複防止/ループ）、DELETE、トランザクション（Commit/Rollback/例外時）、パラメータ再利用 |
| `UnitTestDbSchema` | 8 | CREATE TABLE、PRAGMA table_info、ALTER TABLE、sqlite_master、ATTACH/DETACH |
| `UnitTestDbError` | 4 | ファイル不在、未接続/多重 Dispose、複数インスタンス同時接続 |
| `UnitTestDbCommandReuse` | 6 | 同一コマンド再利用（Clearなし重複の例外・DELETEループ・DELETE→INSERT切替・SELECT切替・ALTER同一トランザクション・外部コマンド使い回し。Issue #22） |
| `UnitTestStatusLog` | 3 | StatusLog の Write/WriteLine/null writer（モック IStatusLogWriter） |
| `UnitTestUIConfig` | 2 | GetWch の既定値返却（SilentMode時・非SilentMode時。即時復帰と入力待ちなしの回帰防止。Issue #43） |
| `UnitTestTextUtil` | 6 | TextUtil.ReadCsv（List版/Dictionary版/ファイル不在） |
| `UnitTestConfig` | 14 | Config シングルトン、デフォルト値、SP モード、XML 文字列出力、TAGRANK節あり・なし・フラグOFF・項目欠落フォールバック（Issue #30）・OFFSET節別化の節あり・なし・部分あり・setter書込先・部分節／節なしsetterの共通不変（Issue #39） |
| `UnitTestOutput` | 8 | ResultCsv と NrmOutput の一時ディレクトリへの実出力検証（タグ列・上限3・全件・カテゴリ除外。Issue #27） |
| `UnitTestUserIconNamingConsistency` | 2 | NrmOutput / ResultCsv のユーザーアイコン欄が直接DLと同じ `ImageFileNaming` の名前になること。短いUserID（旧 NoImage.jpg）・チャンネル `ch` 接頭辞・NoImage.jpg が残らないこと（Issue #56） |
| `UnitTestRankingDisplayTags` | 6 | `GetDisplayTags` のカテゴリ除外・順序・Trim・重複・非破壊・null（Issue #27） |
| `UnitTestFavoriteTagReader` | 9 | 人気タグ＋ロックタグ全件補完・重複除外・対象外・確保失敗でも中断せず続ける・null行・`isLocalOnly`×2（Issue #27。確保失敗の扱いはIssue #40で変更） |
| `UnitTestNicoApiLockedTags` | 6 | `GetLockedTags` のlock抽出・行なし・最新取得日・非ok・破損XML（Issue #27） |
| `UnitTestNicoApiNoDelete` | 9 | `GetUserInfo`/`GetMovieInfo` の非ok・行なしでも除外せず中断しない・最新取得日読みの両方向・ThreadMax解決の優先順（Issue #40） |
| `UnitTestSpMovieInfoFallback` | 4 | LastResultタイトル補完・期間内初見日・予備なし残留・取得済み非上書き（Issue #40） |
| `UnitTestRankingDeletedMarker` | 2 | 空欄タイトルへの【集計後削除】付与・取得済み非変更（Issue #40） |
| `UnitTestApiXmlCacheImporter` | 5 | 新規取込・本地が新しい場合の保持・運搬が新しい場合の置換・同取得日の保持・Status NULL行の取込（Issue #40） |
| `UnitTestRanking` | 6 | PointTotal/HoseiAllPoint の補正計算（VOCACOLE2023実測、補正なし、sqrt、削除動画、ゼロ、境界値 0.25〜1.0） |
| `UnitTestRankingAnalyze` | 11 | 同点時タイブレーク（Issue #34。ID数値認識のsm20/sm199・桁境界・sm/so種別・非数値フォールバックと群分離順序・null/同一・空文字・前ゼロ・総合数値順・入力順反転の決定性・副順位数値順）・入力失敗で false と理由保持＋ErrLog 記録＋画面表示用 `LastFailureDetail` 保持・例外時 catch で false（Issue #59） |
| `UnitTestBasicOptionDispose` | 10 | 破棄経路の再発防止（Issue #44。空Dispose7件・全Option破棄と冪等・1件失敗でも継続・注入接続の非破棄・自前接続の解放2件・工場委譲と未生成時） |
| `UnitTestTagConditionParser` | 14 | タグ条件式→jsonFilter（完全一致・部分一致・空白AND/OR優先・全角スペース・連続空白・`&`は文字・途中`*`は文字・空条件・空ORグループ。Issue #30、#55で空白ANDへ） |
| `UnitTestTagSearchRequest` | 7 | CreateTagSearch の URL 生成（空q・targets省略・下限0省略・下限あり・種別long/short・不正種別・jsonFilter・中立期間・日付指定。Issue #30） |
| `UnitTestTagRankAnalyze` | 15 | 件数取得・ページ重複除去・ID順・上限超過・件数失敗・不正条件・ページ失敗・null条件（Issue #30）・LiveCounters保持（Issue #35）・直列offset順・本文429の有界再試行／恒久失敗（Issue #57）・NG動画リストによる除外（rankingList・LiveCountersから除外）・NGリスト読込失敗でAPIへ進まず失敗・NG未指定は従来どおり・NG IDの大文字小文字区別（Issue #61） |
| `UnitTestNgMovieList` | 5 | NG動画リストのパース（Trim・空行無視・重複無視・大文字小文字区別）・空/nullで空集合・ファイル不在でfalseと理由・テキストファイル読み込み（Issue #61） |
| `UnitTestTagRankTotalReader` | 4 | TotalReader の Open成否・AnalyzeTime・工場分岐（基準なし・あり）の失敗経路（Issue #30） |
| `UnitTestTagRankLiveReader` | 7 | ApplyLiveTotalsの対応付け・欠落除外・LiveTotal/LiveSabunのOpen成否・BaseTime・工場のDB不要成功系（Issue #35） |
| `UnitTestSnapShotRequest` | 13 | SnapShotRequest の URL 生成（1000フィルタ有無・`_context`・`%2B`・旧URL等価・日本語Q・クランプ・ゼロlimit・`_offset`上限・targets省略・jsonFilter・null回帰。Issue #19）・meta.status=429のerrorCode/errorMessage解析（Issue #57） |
| `UnitTestSnapShotAnalyze` | 6 | 直列ページング（offset昇順・各ページ1回）・total=1000でoffset>=totalを取得しない・total=0の早期正常終了・通信失敗の即失敗・本文429の再試行成功／恒久失敗の有界打ち切りと待機値5秒→10秒（Issue #57） |
| `UnitTestSnapShotVersionChecker` | 12 | version判定の同日・前日・月またぎ・非JST環境・非JSTオフセット・取得失敗・例外・JSON破損・欠落・パース失敗・ログ文面（Issue #38） |
| `UnitTestSnapShotVersionPoller` | 5 | 待機仕様値の固定・即更新・リトライ後更新・タイムアウト打ち切り・確認不能のまま打ち切り（フェイク時計。Issue #38） |
| `UnitTestTagSnapshotTimestamp` | 10 | 時点ラベルのJST日＋05:00固定・Z表記・日付境界・仕様値固定・TryFormat成功／確認不能／null・NotUpdated時表示・境界両側・05:00ちょうど（Issue #39） |
| `UnitTestApiUrlBuilder` | 7 | ApiUrlBuilder のクエリ組み立て（日本語tag・tag省略形状・null/空・null値・`?`付きベース・nullベース例外。Issue #19） |
| `UnitTestDbMigrationCoordinator` | 12 | 司令塔の全成功・失敗時中断・null例外、RankingHistory/ResultHistoryのDBVersion確保・JSON列DROP・SP行削除・冪等・記録Verが新しい場合の無変更・最古スキーマ対応（Issue #28。RankingHistoryのVer期待値はVer1に更新） |
| `UnitTestBaselineDownloader` | 13 | baseline.json の正常・破損・欠落・不正ハッシュ・パス区切り拒否・不足なし・不足時取得配置・ハッシュ不一致・キャッシュ2種確保と冪等・空ファイルからの回復・Config既定と上書き（Issue #36） |
| `UnitTestAppUpdateChecker` | 25 | version.json の正常・破損・欠落・不正ハッシュ・相対URL拒否・file許可・版数正規化と比較・間引き・抑制・状態ファイル・タスクファイル・Config既定と上書き・file取得（Issue #47） |
| `UnitTestRetryPoller` | 6 | 待機仕様値の固定（5分・1時間）・初回成功・途中成功・1時間打ち切り（13回試行/12回待機）・呼び出し間の予算共有・attemptの例外伝播（フェイク時計。Issue #51） |
| `UnitTestRankingHistorySoHistory` | 15 | SoHistory作成・境界より古い行の退避・混入行清掃・基準日ガード・保持境界prune・Movie廃止・冪等・索引作成・CheckSoMovieNeedSabunのフォールバック/優先/null/表なし・日次の消去行拾い上げと条件付き置換・まとめ消し（Issue #31） |
| `UnitTestOldRankingMarker` | 3 | 空の `file_name_list.json`（`[]`）の作成・BOMなし・既存データの非上書き・再実行時の非上書き（Issue #53） |
| `UnitTestInternetUtilNotFound` | 2 | 404 の即断念（`retryOnNotFound: false` で接続1回）・既定のリトライ維持（`maxAttempts: 2` で接続2回）。ローカルTCPリスナーで接続回数を検証（Issue #53） |
| `UnitTestInternetUtilTooManyRequests` | 3 | HTTP 429 + `Retry-After: 0` の再試行成功・`Retry-After` HTTP-date形式の再試行成功・恒久429の有界打ち切りと `TooManyRequests` 返却。ローカルTCPリスナーで接続回数を検証（Issue #57） |
| `UnitTestJsonReaderMissingDate` | 5 | `file_name_list.json` の404/`[]`/空文字/ジャンル404/正常データを `LastFileListStatus` と `LastFileListWasEmpty` で区別する（Issue #53） |
| `UnitTestRankingHistoryMissingDate` | 5 | 404 の当日以降はスキップ・過去日はダイアログ対象になる日付判定、daily が NoData/NotFound/Failed/0件のときは登録しない判定（Issue #53） |
| `UnitTestThumbnailUrlResolver` | 20 | server-response の抽出（属性順反転含む）・壊れたJSON・og:imageフォールバック・base正規化（.L/.M/クエリ/rand）・既定と高画質の候補優先順位・short優先・重複排除・ユーザーアイコン・キー付きURLのそのまま使用と通常CDNフォールバック（Issue #56） |
| `UnitTestImageFileNaming` | 8 | 動画 `{RankTotal}.jpg`・ユーザー `{UserID}.jpg`・チャンネル `ch` 接頭辞・UserID空・null・既存 `ResultImagegetMovieIcon`/`UserIcon` の GetDownLoadName と同値・`queue_UserIcon.irv` の `UserInfo.Num` 範囲フィルタ（上位＋カテゴリ1位）（.irv 回帰。Issue #56） |
| `UnitTestImageDownloader` | 29 | 404フォールバック・403/429即見送り・5xxの規定回数再試行・全候補404・スキップ/上書き・削除URL/空URL・ED枠クランプ・進捗累計・0.2秒間隔・高画質ogp・視聴ページ403時の`.L`継続・一時ファイル後始末・UserID重複排除・チャンネル別ファイル・中断（開始前/1件後）・失敗種別（403/5xx）・キー付きURLの403/429/5xxからのCDNフォールバック・UserInfo範囲フィルタ（Issue #56） |
| `UnitTestNvApiDailyReader` | 12 | nvapi 直接取得の変換（累積値・サムネイル優先・カテゴリ/タグ・全ジャンル除外）・カテゴリ構築・ページング・400即打ち切り・カテゴリ失敗・cookie コンテナ・cookie ファイルの不在/不正/正常の案内（Issue #58） |
| `UnitTestTyukanAnalyze` | 15 | 中間集計の先取り（ON成功のメモリ合算と疑似行非作成・ON失敗の実日のみ続行・OFFで先取り未実行・過去日/当日の既存行再利用・当日行なしの取得登録・未来日付行の自動削除。Issue #58）・当日404の前日フォールバックとリアルタイム先取り日・当日通信エラーはスキップせず失敗・過去日404の失敗理由・対象日組み立てのメンテ除外・当日のみ404のOFF失敗＋診断詳細（基準日・対象期間・404 URL/状態・対処）・ON実日0日の当日先取り成功/先取り失敗（Issue #59） |
| `UnitTestOldlogAvailability` | 7 | `file_name_list.json` の更新判定（200 正常配列・200 `[]` マーカー・404 NotPublished・通信/429 Failed・壊れた JSON・空文字。Issue #59） |
| `UnitTestOldlogDateResolver` | 9 | 日付フォールバック純粋関数（直近月曜・月曜前日・基準日正規化・候補月曜404で前週へ1段・前週も404で停止・Failedはフォールバックしない・フォールバック先Failed。Issue #59） |

## テストパターン

- **DB操作テスト**: `TestDbHelper` を継承し、`OpenInMemory()` でインメモリ SQLite を生成。`ISQLiteCtrl` 経由でコンストラクタ注入して差し替え
- **設定テスト**: `TestConfigBuilder` で `Config` の非公開フィールド（`xml` / `Instance`）を差し替え
- **ログテスト**: `IStatusLogWriter` の Moq を `StatusLog.SetLogWriter()` に注入

## 重要: csproj は SDK-style を使用すること

### 背景

旧 `UnitTest.csproj` は old-style csproj（packages.config + Reference）で、.NET 10 SDK 上の MSTest.TestAdapter 3.5.2 と組み合わせると testhost 起動時に **StackOverflow** が発生する。

### 解決策

SDK-style csproj に変換済み。ポイント:

- `TargetFramework` は `net48`
- `<IsTestProject>true</IsTestProject>` を設定
- パッケージは `PackageReference` 形式（packages.config は使わない）
- `MSTest.TestAdapter.ExternalAssemblies` が必要な場合がある（.NET Framework ターゲット時）

### 注意点

- SDK-style csproj の出力先は `bin\Debug\net48\`（old-style は `bin\Debug\`）。フィクスチャのコピー設定は出力先のパスに合わせる
- `app.config` は残してよい（binding redirect 用）

## フィクスチャファイル

テスト用データは `UnitTest/Fixtures/` に配置し、csproj の `<None Update="Fixtures\*">` + `CopyToOutputDirectory=PreserveNewest` で出力先にコピー。

- `Fixtures\nicorank.xml` → 出力直下の `nicorank.xml` としてもコピー（`Config.GetInstance().Initilize()` がカレントディレクトリから読むため）
- `Fixtures\*.csv` → `Fixtures\` サブフォルダにコピー

## 既知の制約・落とし穴

1. **テスト実行時に StackOverflow** — old-style csproj + .NET 10 SDK の MSTest 互換性問題。対処: SDK-style csproj に書き換え（済み）
2. **Config テストが失敗する（nicorank.xml が見つからない）** — `Config.GetInstance().Initilize()` がカレントディレクトリの `nicorank.xml` を読む。対処: 出力直下に配置
3. **TextUtil.ReadCsv の戻り値** — ファイル不在時、戻り値は `false` で out 引数は**空の List**（null ではない）。テストは `Assert.IsNotNull` + `Count == 0`
4. **nicorankLib の Costura.Fody は削除しない** — StackOverflow とは無関係
5. **絶対パスの使用禁止** — `T:\...` 等のハードコードは NG。Fixtures は相対パスで参照
6. **nicorank_oldlog（net8）は単体テスト対象外** — UnitTest は net48 で nicorankLib のみ参照するため、oldlog 本体の終了コード判定（全 term 失敗→2 / 部分失敗→0）は手動実行で確認する。再試行の制御は nicorankLib の `RetryPoller` に切り出してテストしている（Issue #51）

## 新規テスト追加の作法

1. `UnitTest/nicorankLib/` 以下に対象クラスと同じ名前空間パスでファイルを作成
2. 既存テストを参考にクラス・メソッドを記述
3. SQLite を使用するテストは `OpenInMemory()` でインメモリ DB を作成
4. `dotnet test UnitTest/UnitTest.csproj` で全件 PASS を確認
