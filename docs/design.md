# 設計判断（Design）

このドキュメントは、プロジェクトの重要な設計判断とその根拠を記録する。

- 設計判断を下したら（または既存の判断を発見したら）このファイルに追記する。
- 実装済みの設計の詳細（コード構造・依存関係）は `docs/knowledge/` を参照。ここでは「なぜそう設計したか」に焦点を置く。

---

## SQLite 移行設計（実施済み 2026-08-29）

> タスクは `docs/tasks.md` の「SQLite ライブラリ移行」を参照。Issue #20 対応で `Microsoft.Data.Sqlite 10.0.11` + `SQLitePCLRaw 2.1.12` に移行し、`bin` 直下の散乱を避けるため `lib` サブフォルダに集約済み（`FodyWeavers.xml` で `ExcludeAssemblies`）。

### Context

- nicorankLib は .NET Framework 4.8 環境で System.Data.SQLite 1.0.118.0 を使用。22 ファイル（nicorankLib 15 + UnitTest 7）にわたって `using System.Data.SQLite` が存在し、SQLiteCtrl.cs で `SQLiteConnectionStringBuilder` による接続文字列構築を行っていた。
- EntityFramework6 パッケージは存在するがコード上は未使用。
- packages.config を保持し続ける方針。

### Goals / Non-Goals

**Goals:**
- System.Data.SQLite から Microsoft.Data.Sqlite への完全移行
- 既存の全機能・振る舞いの維持（WALモード、同期設定、キャッシュ設定、バッチコミット、INSERT OR IGNORE 等）
- packages.config の継続使用
- app.config の DbProviderFactories セクション削除

**Non-Goals:**
- NuGet.config 移行（今回は保留）
- EntityFramework6 関連セクションの削除（今回は保留）
- .NET Core / .NET 5+ への移行
- DB ファイルパスの変更
- 新機能の追加

### Decisions

#### Decision: 接続文字列を単純な文字列で構築
- **選択**: `SQLiteConnectionStringBuilder` から `Data Source=...;Pooling=False;Default Timeout=30` 形式へ
- **理由**: Microsoft.Data.Sqlite に `SqliteConnectionStringBuilder` は存在するが、現状の固定パラメータ（Data Source, Pooling, Default Timeout のみ）であれば文字列連結で十分。複雑な組み立てが不要なため可読性が高まる。
- **代替案**: `SqliteConnectionStringBuilder` を使用する方法も検討したが、パラメータ数が少なく拡張性も不要なため採用せず。

#### Decision: 既存 PRAGMA 設定は維持
- **選択**: `PRAGMA journal_mode = WAL`、`PRAGMA synchronous = NORMAL`、`PRAGMA temp_store = MEMORY`、`PRAGMA cache_size = -8000` は従来通り `SqliteCommand` で実行
- **理由**: これはデータベース動作の安定性に直結する設定であり、移行後も同一の PRAGMA が発行されるべき。

#### Decision: API 名の機械的置き換え
- **選択**: `SQLiteConnection` → `SqliteConnection`、`SQLiteCommand` → `SqliteCommand`、`SQLiteTransaction` → `SqliteTransaction`、`SQLiteParameter` → `SqliteParameter`、`SQLiteDataReader` → `SqliteDataReader`、`SQLiteException` → `SqliteException`
- **理由**: 名前空間とクラス名の変更のみで、API シグネチャはほぼ互換。機械的な置き換えで対応可能。

#### Decision: packages.config のバージョン指定
- **選択**: Microsoft.Data.Sqlite 10.0.11 + SQLitePCLRaw 2.1.12（.NET Framework 4.8 対応の安定版。`10.0.11` の `net48` 依存は `2.1.12`）
- **理由**: `10.0.11` は `net48` でも動作確認済み（`dotnet test` 69件 PASS）。`3.0.5/3.53` は `AnyCPU` 禁止のため `2.1.12` を採用。`lib` 集約は `win-x64/x86/arm` の3種を同梱し `x64` 必須/`ARM` 任意に対応。
- **補足**: `Microsoft.Data.Sqlite` 本体はメタパッケージで実体は `Microsoft.Data.Sqlite.Core` の `lib/netstandard2.0/Microsoft.Data.Sqlite.dll`。`packages.config` には `Microsoft.Data.Sqlite` / `Core` / `SQLitePCLRaw.bundle_e_sqlite3` / `core` / `lib.e_sqlite3` / `provider.dynamic_cdecl` の 6 パッケージを列挙。`System.ValueTuple 4.6.2` / `System.Buffers 4.6.1` 等も同時更新。

#### Decision: 非互換 API の対応
- **SqliteCommand 単引数コンストラクタ**: `new SqliteCommand(conn)` は `conn.CreateCommand()` に置換（Microsoft.Data.Sqlite には単引数コンストラクタが存在しない）
- **SqliteConnection.CreateFile**: `System.IO.File.Create(path).Dispose()` に置換（Microsoft.Data.Sqlite には同等の静的メソッドが存在しない）
- **SQLiteParameter 型指定**: `System.Data.DbType` → `SqliteType`（`String`→`Text`、`Int64`→`Integer`）に変更（Microsoft.Data.Sqlite のコンストラクタは `SqliteType` を要求）
- **BeginTransaction 戻り値**: `SqliteConnection.BeginTransaction()` は `DbTransaction` を返すため `SqliteCommand.Transaction`（`SqliteTransaction` 型）への代入時に `(SqliteTransaction)` キャストが必要

### Risks / Trade-offs

- **[Risk] Microsoft.Data.Sqlite の .NET Framework 4.8 サポートバージョンに制限がある可能性** → `10.0.11` + `2.1.12` でビルド・テストが `PASS` したため解消（`3.0.5` は `AnyCPU` 禁止のため `2.1.12` を採用）
- **[Risk] 22 ファイルにおよぶ書き換えで typo や置き忘れが発生する可能性** → using 文の一括置換後、ビルドエラーで残存箇所（`CreateFile` / 単引数コンストラクタ / `DbType`）を検出し対応
- **[Risk] e_sqlite3.dll ネイティブ DLL の実行時解決** → `SQLitePCLRaw.lib.e_sqlite3` の `runtimes/win-{x64,x86,arm}/native/e_sqlite3.dll` を `None/Content` + `CopyToOutputDirectory` で `bin/lib/runtimes` に集約し、`FodyWeavers.xml` の `ExcludeAssemblies` + `AfterResolveReferences` 除外 + `probing privatePath="lib"` + `AssemblyResolve` で解決。`GetManifestResourceNames` で `SQLitePCLRaw/Microsoft.Data.Sqlite` の埋め込みが無いことを確認（`lib` 物理配置）。詳細は `pitfalls 4c` を参照
- **[Trade-off] 機械的置き換えで対応できるが、コードレビュー時の差分が大きくなる** → 1回のコミットで行い、差分の把握を容易にする

---

## APIリクエスト組み立ての型付き化（Issue #19・2026-09）

> タスクは `docs/tasks.md` の「ニコ動APIのリクエスト組み立てを型付きリクエストへ変更」を参照。背景（CLI等による外部検索条件指定の下地・スナップショット優先/nvapi横展開）は Issue #19「なぜ変更するか」を参照。

### Context

- スナップショットAPIのURLを `string.Format` リテラル直書き＋`%2B`手動エンコードで組み立てており、値のエスケープ未実施・必須 `_context` 未送信・フィルタ追加困難の技術負債があった。
- nvapi も `appendURL` 文字列連結で同種の問題（特に日本語 `tag` の未エンコード）を抱えていた。
- 公式仕様はいずれも GET クエリパラメータ形式のため、JSONボディPOST化はしない。

### Decisions

#### Decision: SnapShotRequest（型付きリクエストクラス新設・`nicorankLib/SnapShot/SnapShotRequest.cs`）

- **選択**: `q/targets/fields/filters/_sort/_limit/_offset/_context` をプロパティで保持し、`ToUrl()` で組み立て。キーは公式のブラケット記法（`filters[...][...]`）のまま、**値のみ `Uri.EscapeDataString`**。
- **理由**: ブラケットまでエンコードすると公式curl例の記法と乖離する。値のみのエンコードで `+09:00`→`%2B` の手書きが不要になり、日本語・`&`・`%` 混じり値のクエリ破壊を防ぐ。旧URLとのデコード等価性は単体テストで担保。
- **`_context` は `WeeklyNicoranProgram` を流用**（現行UAと同一・40文字制限内・追跡性維持）。
- **`_limit/_offset` はクランプ**（上限100/100000・下限0）。`_limit=0` の件数取得用途は維持。
- **見送り**: 日付逆転・`Context` 長・`Fields` 空等のバリデーションは将来のCLI外部指定時に実施（現行フローは内部生成のみのため）。
- **代替案**: `UriBuilder.Query`＋`ParseQueryString` は .NET Framework 4.8 で `System.Web` 依存を持ち込むため不採用。素の `StringBuilder`＋`EscapeDataString` で完結させる。

#### Decision: jsonFilter は string 経路のみ・型階層は先送り

- **選択**: `JsonFilterJson`（生JSON文字列＋エンコード経路）のみ用意し、`equal/range/or/and/not` の型階層は作らない。
- **理由**: 現行フローで使用箇所ゼロ。CLI要件未確定の段階で型を固めると手戻りになる。string経路があれば将来の型追加はビルダー内に閉じる。

#### Decision: SetRequestResult の flgLimit1000 不整合を解消

- **選択**: 旧 `SetRequestResult` は `flgLimit1000` を無視し常に1000制限URLを使っていた。`CreateRequestUrl(limit, offset, flgLimit1000)` に一本化し、件数取得時と同じフラグでページング取得する。未使用の `dateTime` 引数は `flgLimit1000` に置換。
- **理由**: 直近1年は「件数取得は無制限・実取得は1000制限」の矛盾があった。specs.md の「1000再生以上フィルタ（直近1年以外）」通りの挙動に合わせる。振る舞い変更のためレビュー依頼文・コミットメッセージに明記。

#### Decision: Replace(":null", ":0") は温存

- **選択**: シリアライズ設定側での解消は見送り、文字列ハックを維持。必須性を示す回帰テスト（`FromJson_NullCounters_RequireNullToZeroReplacement`）を追加。
- **理由**: 実証したところ null→`long` 直結の `FromJson` は `JsonSerializationException` で失敗する。POCOを `long?` 化すると `SnapShotDB.RegistDB` まで波及しリスク＞効果。
- **見送り**: カウンタ限定の正規表現への狭め化（文字列値中の `:null` 破壊は現実リスク極小のため）。

#### Decision: nvapi は辞書受け＋最小限ガード（横展開）

- **選択**: `requestAPI(apiurl, appendURL)` → `requestAPI(apiurl, query辞書)` に変更し文字列連結を廃止。`_frontendId=6`・UAを定数化。パス埋め込み（`genre/featuredKey`）も `EscapeDataString`。`tag` は `term=24h/hour` 以外では省略＋ログ（公式仕様の制約）。
- **理由**: 日本語タグの未エンコードが実害リスク最大のため。`tag` 省略は振る舞い変更のためレビュー依頼文・コミットメッセージに明記。
- **汎用組み立ては `nicorankLib.Util.ApiUrlBuilder` に抽出**（reviewer指摘対応）。値のエンコード・`?`/`&` 切替・null/空辞書を単体テストで担保し、`NicoRankiApi.BuildUrl` は `_frontendId` 付与＋委譲に縮小。`tag` 分岐自体はspec直結の条件のため抽出せず、両分岐のdict形状に対するテストで間接担保する。
- **見送り**: `term` の大文字小文字許容（`config.json` 由来の固定小文字語彙のため）・`BuildUrl` の順序テスト（oldlogは単体テスト対象外・委譲は目視済み）・フラグメント付きURL（呼び出し元なし）。
- **見送り**: `NicoApi.cs` のID連結（`sm/so`＋数字のみで実害なし）・`JsonReader`系のパス連結（クエリなし）・`InternetUtil` のデッドコードは対象外。理由はレビュー依頼文・コミットメッセージに残す。

#### Decision: エンコード済みURLの実サーバー受け入れは実証済み

- 全面エンコード（`fields` の `,`→`%2C`・日時の `:`→`%3A`・`+09:00`→`%2B`）＋`_context` 送信の件数取得1件で HTTP 200・`status:200` を確認（2026-09-04）。旧URLとのデコード等価性と併せ、移行の安全性を担保する。

---

## タグ出力の再設計（Issue #27・2026-09）

### Context

- 実利用者から「カテゴリ名と FavoriteTag が重複する」「ロックタグは3つだけ欲しい時と全部欲しい時がある」と要望があった
- 文字コード違いの出力群（SJIS / DB登録用CSV）は旧連携方式の名残で、現行は `result_DB登録用(UTF8).json` に一本化済みのため存在理由が消滅していた
- `FavoriteTags` は `HashSet<string>` で出力順が不定だったため、「最大3つ」の切り取りが決定的にならない問題があった

### Decisions

- **収集は無制限・制限は出力側**: `FavoriteTagReader` の件数上限を廃止し全件補完する。TSV系の3件制限は `NrmOutput` の上限パラメータで行う（`result(UTF8).csv`・`result_DB登録用(UTF8).json` はそれぞれ全件仕様）
- **カテゴリ重複の除外は出力側ヘルパー**（`Ranking.GetDisplayTags()`）: `UserInfoReader` が後段でカテゴリを補完するため、収集時点ではカテゴリ未確定の動画がある。最終カテゴリで判定する出力側が完全。DB格納値は重複のまま残ることを許容
- **順序保障のため `List<string>` 化**: 影響は宣言・初期化・マージ・3箇所の `Add`（重複判定化）のみ。DB・履歴内の既存 JSON は配列形式のため互換性あり
- **SJIS・DB登録用CSV の生成停止**: `CreateOutputCSV` の設定からSJIS除外、`CreateOutputCSV_rankDB`（週刊。SPは継承、中間は既にnull）を `null` 化。`frmMainSyukei` はnull安全のため無変更。`ResultCsvRankDB` クラスは温存（Issue #29で削除）
- **中間集計は外部取得なし**（`isLocalOnly`）: `FavoriteTagReader` にフラグを追加し、中間集計のみ `UpdateTumbInfo` を呼ばずキャッシュ参照で補完する。週刊/SPは先行オプション（`GenreInfoReader`/`UserInfoReader`/`MovieInfoReader`）が確保するため現状維持

---

## result(UTF8).csv不要列削除（Issue #29）

### Context

- `result(UTF8).csv` に運営ポイント系（情報が古すぎる）と補正内訳の一部が残り、列数・順序の見直しが必要になった
- `TextUtil.ReadCsv` が列番号固定のため、列削除・順序変更のたびに読取が壊れる技術負債があった
- `ResultCsvRankDB` は生成停止後もクラス・Factoryのnull枠だけが残っていた

### Decisions

- **TextUtilはカラム名から動的に検出**: ヘッダー行を辞書化し、欠落列は既定値（数値0・総合ランク空→9999999・タグなし→空リスト）で吸収する。新旧両対応とし、旧CSV（運営・補正あり、タグなし）も読める。`ColLmt` は動的化で不要になるため廃止し、`LastRankCsvReader` の第3引数を削除する
- **読み取らない列**: 運営2列は古すぎるため、マイリストポイントを含む補正系・ポイント内訳8列は再計算するため読まない。出力列のうち読取対象に残すのは人気タグのみ（カンマ区切りでリスト化）
- **ResultCsvは30列新順**: 人気タグを4列目（タイトルの後）に移動し、運営2列を削除する。マイリストポイントは23列目に単独配置し、マイリスト補正は26列目に残す。ヘッダー名は省略しない
- **ResultCsvRankDBはFactoryまで全削除**: クラス・csproj参照に加え、`ModeFactoryBase.CreateOutputCSV_rankDB` 抽象と派生override、`frmMainSyukei` の列挙1行を削除する（いずれもnull返却のみだったため実効出力数は不変）

---

## DB構成バージョン管理と集計開始時の自動移行（Issue #28）

### Context

- #27のタグ全件補完で `LastResult.JSON`（`rank.ToJson()` 全件保存）がさらに肥大化した。読み側（`LastRankReader`）は総合ランク・ポイントのみ参照しJSON列を使わないため、空文字化できる
- いいね列追加等の場当たり的ALTERが3箇所に分散していた（`ResultHistory` / `TyukanAnalyze` / `RankingHistory`）。DB構成変更のたびに判定方式が増える技術負債があった

### Decisions

- **DBVersionは LogOfficial / NicoranHistory の2DBに限定**: ニコ動仕様変更で構成が変わり得るDBのみを対象とする。`Dailylog` / `ApiXML` はキャッシュ扱い（最悪作り直し）のため対象外とし、既存の場当たりALTERは温存する
- **司令塔 `DbMigrationCoordinator` を新設（`nicorankLib/Util`）**: 集計開始時（`frmMainSyukei.AnalyzeAsync`・オープン直後・公式DB更新前）に更新を指示する。実処理は `IDbMigratable` として各DB担当クラスに委譲し、司令塔は具象クラスに依存しない（Util→上位層の依存を作らない）
- **失敗時は集計中断**: NicoranHistory不在時等は開始時点で中断する（fail-fast。従来は出力時失敗だったため振る舞い変更として記録する）
- **未記録DBはVer0から順に適用・未定義は失敗**: テーブルなし→いきなり最新Verにせず、`MigrateToVersion` をVer0から順に回して各段階を記録する。将来バージョン追加時はcaseを足す。未定義バージョンは取りこぼし防止のため失敗させる。記録Verが現在値より新しい場合（ダウングレード）は何もせず成功とする。VACUUMはVer0移行時の1回のみ実行する
- **新規INSERTからJSON列を除去・既存列はVer0移行でDROP**: 読み側不使用が確定したため空文字化からDROPに強化した。DROPは列存在確認後に実行し、最古スキーマ（JSON列なし）はスキップで成功する。DROP失敗時は空文字化へのフォールバックなしで集計中断する（中途半端な状態を作らない）。初回実行前の実環境DBバックアップを推奨する
- **移行手順はトランザクション化（VACUUM除く）**: Ver0移行のDDL＋UPDATEをBEGIN/COMMITで包み、失敗時はロールバックする。バージョン記録は成功確定後のトランザクション外書き込みとし、業務データとの巻き戻り連鎖を起こさない（pitfalls項目17との整合）。VACUUMはトランザクション不可のため確定後に実行し、失敗時は未記録→再実行でリトライする
- **新規INSERTは列維持・空文字**: `LastResult` のJSON列は残し空文字で登録する（`PRAGMA table_info` 互換維持）。`Execute()` 内の旧判定ブロックはヘルパー抽出して温存する（直接Execute呼びの互換性維持）
- **FavoriteTag見直しなし**: #27の収集無制限・出力側制限の分離が完成しているためコード不変とする
- **Ver0で旧SP種別行を削除（LastResult＋LastResultInfo）**: 旧SP集計が残した約11万行の残骸。SPは `CreateHistory()=null`＋前回順位CSV経路のためDB不使用で、新規書き込みもWeeklyのみ。種別指定は `EAnalyzeMode.SP.ToString()` のパラメータ化（ダブルクォート直書き回避）
- **`RankingHistory.Open` は注入済みの開接続を再利用**: テスト容易性のため。注入なしの本番経路は従来どおりファイルを開くため動作不変

### 将来検討（今回対応外）

- バージョンが進むと `MigrateToVersion` が各DBクラスの本来処理より肥大化する懸念がある。移行処理そのものを別クラス（例：DBごとのMigrator）に委譲する分離を将来検討する

---

## タグ検索ランキングの追加（Issue #30）

### Context

- SPモード相当の集計を、テキストの動画IDリストではなくスナップショットv2の検索結果で行いたい
- 検索条件は暫定でタグ式＋数値下限4種＋投稿日＋種別に絞る。ポイント計算はTAGRANK節（SP同型）で切り替え、節がなければ週間設定を使う
- UIは「タグ検索集計」タブを新設し、ポイント計算パネルは集計タブと共有する

### Decisions

- **入力のみ差し替え・差分以降はSP流用**: `TagRankAnalyze : InputBase` がライブ検索でID列を生成し、`SnapShotSabunReader`・`LastRankCsvReader`（任意）・`FavoriteTagReader`・`RankingAnalyze` パイプライン・7種出力はSP流用とする。新規 `ModeFactoryTagRank : ModeFactoryWeekly` は `CreateAnalyzer` / `CreateHistory(null)` / `CreateOutputJson_rankDB` のみoverrideする（SPの継承構成に倣う）
- **タグ式は空白AND・`|`OR・語尾`*`部分一致（#55で変更）**: `&` はタグの文字として扱う。`*`は語尾のみ`tags`部分一致・それ以外の位置は`tagsExact`。`TagConditionParser` が `equal`/`and`/`or` の jsonFilter に変換する（string経路。Issue #19 の拡張口を使用）。変更理由と制限は「タグ条件式の空白AND化（Issue #55）」を参照
- **数値・日付・種別は `filters[]` の実証済み記法**: jsonFilterの `range`（from/to必須可否が未検証）を避け、`filters[カウンタ][gte]`・`filters[startTime][gte/lt]`・`filters[contentType][0]` を使う。日付フィルタOFF時は中立期間（2000-01-01〜2100-01-01）で検索する。`q` は空・`targets` は不使用
- **5万件の自主規制は件数取得で判定**: `_limit=0` で `totalCount` を取得し、超過時は集計せず通知する（スナップショット取得側の5万で期間短縮する方式ではなく中断方式）。ページングは100件×直列でIDを重複除去・ID順にする（Issue #57。公式ガイドの同時リクエスト制限に従う）
- **TAGRANK節は節単位切替**: `Config.UseTagRank`（`IsTagRank && TAGRANK節あり`）で分岐し、節がなければ週間設定にフォールバックする。項目単位の補完はしない。OFFSET系は共通のためTAGRANK節に含めない
- **基準なし時は SnapShotSabunReader を使わない**: 差分なし専用の `TagRankTotalReader : BasicOptionBase`（AnalyzeDBのみ→`Total` 取得→`MovieInfoReader` 補完→全件 `Count=Total`。差分ループを持たない）を新設し、`ModeFactoryTagRank` でBase有無で分岐する（なし時は `BaseDay = TargetDay`）。`MovieInfoReader` には `AnalyzeTime`（＝`TargetDay`）を渡す（SPの `BaseTime` 渡しとは意図的に異なる。新規取得のため再取得寄りでよい）。SP共用クラスにTagRank専用分岐を入れない。空DBダミー案は不採用（`BaseTime` の置き方で古動画の误删・タグ範囲肥大が起き、分岐明示より見通しが悪いため）
- **v2最新値モードはReader分離・Input共有参照（Issue #35）**: `TagRankAnalyze.LiveCounters`（ID→4数値。従来は捨てていた `DefaultFields` のカウンタを保持）にし、新規 `TagRankLiveTotalReader`（基準なし）・`TagRankLiveSabunReader`（基準あり。Target=ライブ・Base=基準日DB）が参照する。なぜInput参照か: `RankingAnalyze` はInput→Optionの順に実行されるためOption実行時点では取得結果が確定しており、工場作成時点の未取得を共有参照で橋渡しできる。Input内完結案は入力と集計値の二役で肥大化するため不採用。純粋処理 `ApplyLiveTotals` は `TagRankLiveTotalReader` のstaticに置き両Readerで共用・単体テストで直接検証する（MovieInfoはネットワークのためReader成功系の結合テストは行わない前例を踏襲）。`TagSearchQuery.UseLiveCounter`（既定false）を唯一の切替とし、`SetInputFile` の引数は変えない（既存テスト・SP経路への影響を避けるため）。ポイント係数の見直しはコードと切り離し `TAGRANK` 節の運用調整に委ねる（累積値は桁が大きくSP同値のままでは順位の意味が変わるため）
- **共有パネルは実行時付け替え＋相対配置**: `panel3` の実体は1つのままタブ切替で親を付け替える（複製方式は同期ずれの温床のため不採用）。固定座標はAutoScaleの対象外でずれるため、`grpDb.Bottom` 基準の相対配置にする。タブ切替時はパネル値の保存（旧モード）→モード切替→読込（新モード）を行い、不正値があれば切替を中断して元のタブに戻す
- **いいね倍率の保存漏れを修正**: 従来の書戻しは `CALC_LIKE` を保存していなかった（表示のみ）。TAGRANK対応で全モード共通の `SavePointCalcPanel` に一本化する際に保存対象に加える。振る舞い変更として記録する

---

## タグ条件式の空白AND化（Issue #55）

### Context

- タグ名に `&` を含む実在タグ（`Akira,Jeans&Chinpo`）を検索できなかった。`TagConditionParser` が `&` をAND区切りとして無条件に分割していたため
- 同じ原因で `|` を含むタグと末尾が `*` のタグも検索できず、途中に `*` を含む実在タグ `DECO*27` は「`*` は末尾のみ」ルールでエラーになっていた
- ニコニコのタグ名はスペースを含められず（公式ヘルプ・大百科）、公式の検索仕様も「検索ワード間の半角スペースでAND」のため、AND記法を空白に寄せる

### Decisions

- **ANDは空白・`&`はタグの文字**: 公式のタグ検索に合わせる。引用符やエスケープを導入する案も検討したが、`&` をそのまま入力でき、パーサーも単純になるため空白ANDを採用した。タグ名にスペースが存在しないことが前提（公式ヘルプ・大百科で確認）
- **区切りは半角・全角スペース・タブなどの空白文字**: 全角スペースはIMEで混入しやすいため半角へ正規化する。全角スペースを含むタグは9,077件のサンプルで確認できていない
- **`*` は語尾のみ部分一致**: 途中の `*` をタグの文字として残すことで `DECO*27` を完全一致検索できる。APIは `tagsExact` の `*` をワイルドカード扱いしないことを実測確認（`DECO*27`=17,256件、`初音ミク*`=0件）
- **空ORグループは明示エラー**: `RemoveEmptyEntries` で空白分割すると `A||B` が空配列になり、空のANDフィルタを生成して素通りする。`terms.Length == 0` を明示チェックして入力エラーにする
- **入力時の構文検証**: `TryBuildTagSearchQuery` で `TryParse` し、構文エラーを「入力エラー」ダイアログと `StatusLog` の両方に出す。従来はコンソールログのみで、UIはネットワーク失敗風のメッセージになっていた
- **既知の制限**: `|` を含むタグ、末尾が `*` のタグ、全角スペースを含むタグは検索できない。2026-11-03 の9,077件サンプルではいずれも0件。実在が判明した場合は別Issueでエスケープ手段を検討する
- **`&` の意味変更の周知**: 条件式は保存されない（毎回UIから組み立てる）ため移行処理は不要。UI例ラベルとリリースノートで「ANDは空白、`&` はタグの文字」を明記する

---

## タグ検索集計のNG動画リスト除外（Issue #61）

### Context

- ニコニコ動画のタグはユーザーが自由に付けられるため、クリック数稼ぎの目的で明らかに無関係なタグを付ける動画が存在し、タグ検索集計のランキングに混ざる
- 無関係な動画のIDリスト（NG動画リスト）を渡して、集計対象から除外できるようにする
- まずUIスパイクで配置を確認してから中身を実装する方針とし、配置は「2. 絞り込み」（`grpFilter`）内の3行目に追加する案Bを採用した（下の `grpDb`・ランキング計算ボタンは下へ移動）

### Decisions

- **API側で除外せず取得後フィルタ**: v2検索APIの `jsonFilter` にID除外の条件がないため、検索結果を取得してから `TagRankAnalyze` 内でID一致の動画を除外する。除外対象は `rankingList` と `LiveCounters` の両方から外す（`LiveCounters` はv2最新値モードの集計値に使われるため、残すと除外した動画の値だけが残る）
- **上限判定・件数確認はAPIヒット件数のまま**: 5万件上限は取得負荷の制限、件数確認はAPI応答の件数がそのまま返るものであり、NG除外後の件数は追加の検索なしに確定しない。上限超過の判定は除外前に済ませるため、NG除外によって上限を超えることはない
- **ログで件数を見える化**: NGリスト指定時は読み込み件数と除外件数・集計対象件数を `StatusLog` に出す。件数確認の画面表示はAPIヒット件数のままなので、実際に何件除外されたかはログで確認する
- **読み込み・除外は入力側に閉じる**: リスト読み込みは `NgMovieList`（1行1ID、前後空白除去・空行無視・重複無視、SPの動画IDリストと同じ正規化）、除外は `TagRankAnalyze.AnalyzeRank` で行う。読み込み失敗は検索前に false で中断し、NGを適用できないまま結果を出さない。UIでは空欄をNGなしとし、指定されたパスが存在しなければ件数確認・集計の入力チェックで弾く
- **UIは「2. 絞り込み」の3行目**: NGリストは絞り込み条件の一種として既存グループに追加する。`tbNgList.TextChanged` は他の絞り込み欄と同じ `TagCondition_Changed` に配線し、変更時に件数確認状態をリセットする

---

## LogOfficialの1年保持とSoHistory併設（Issue #31）

### Context

- `LogOfficial.db` が7年運用で10GB超。年2GB弱の増加に対し、1年超データの用途はso再公開チェックの差分元のみだった
- 過去無制限に遡る問合せは `CheckSoMovieNeedSabun` の1箇所のみ。他はID点照会か直近窓のため、差分元さえ別に残せば古い `Ranking` を消せる
- `Movie` は削除動画専用の記録で読み手は呼出元なし。`集計日` 列がなく日付pruneのキーにできない

### Decisions

- **保持境界はDB内最新日起点**: 実行日ではなく `RankingDate` のMAXからさかのぼる。更新停止期間があっても窓がずれず、2環境比較でも安定する
- **SoHistoryはID＋4数値＋集計日**: 差分計算に使う分のみ。タグは差分に使わず `FavoriteTagReader` が別経路で取るため含めない。ID主キーで消えた行のうち最新のみ
- **読み側はRanking優先・SoHistoryは補い**: `CheckSoMovieNeedSabun` は `Ranking` ヒットなしのときだけ `SoHistory` を見る2クエリ逐次。`SoHistory` 側にも基準日以前の絞りを付け、混入行があっても基準日より新しい値は使わない二重化で守る。表なし旧DBでは新着扱いで正常終了し、DB異常扱いにしない（新着動画を誤除外しないため）。結合・VIEWの1本化は見送り（共通ケースで速くもならず読みにくくなるため）
- **SoHistoryはprune駆動で維持する**: 消す直前に消去行を拾い、入っている日付より新しい消去行だけ置き換える。当日分の上書きはしない（当日分は `Ranking` に残るため不要で、置き換えると基準日より新しい値になり再公開チェックが効かなくなる）。この不変条件（SoHistoryの日付は常に保持境界より古い）により、無制限履歴の「基準日以前の最新行」と同じ結果になる
- **Ver1移行は日付区切り確定**: 初回の大量削除を一括トランザクションにせず集計日ごとに確定する（一括はWAL肥大で破損の前例あり）。退避は境界より古い行のみ新しい日から順に無視方式で入れ、削除とDROPは存在確認系でやり直し可能。バージョン記録は全工程の成功後に行う。VACUUMは確定後の1回のみ
- **日次は同日トランザクションに同梱・VACUUMなし**: 当日分更新＋消去行拾い上げ＋古い分削除を同じ区切りにする。毎日の最適化は重いため将来の手動最適化（#32）に委ねる
- **prune用索引を恒久化**: PKが(ID,集計日)のため集計日だけの削除が全走査になる。`Ranking(集計日)` の索引を作り、日次削除を索引経路にする
- **Movieは表ごと廃止**: 孤児判定のpruneより表削除が単純で、容量も同じ最適化で回収できる。`GenreAnalyze` 本体＋csproj参照＋日次書込みを削除する。`SPAnalyze` の同名フィールドは別物（`Ranking` 系）のため残す。テスト側のMovieヘルパーは汎用JOIN確認として温存する

### 将来検討（今回対応外）

- 手動のDB最適化タブ（#32）。日次削除の断片化が気になったら使う

## 順位計算の同点時タイブレーク（Issue #34）

### Context

- #31対策の前後比較で前回順位が2件だけ1ずつずれた。今週の計算は完全一致で、ずれは先週時点で発生していた（同点で順位だけ±1）
- `RankingAnalyze.calcRanking` の6種は単一キー降順＋連番のみで、同点時の順序が入力順依存だった。入力は並列取得のため実行ごとに変わり得る

### Decisions

- **第二キーはIDのみ・6種すべて・連番維持**: 投稿日・再生数も同点があり得るため、重複なしのIDだけが単一キーで完全決定的になる。対象は総合・再生・コメント・マイリスト・いいね・カテゴリの6種すべて（絞ると他種で同じ不定が残るため）。順位値は連番のまま変えず、同順位スキップはしない（差分最小・T31比較への影響最小化のため）
- **辞書式ではなく数値認識（種別→数字）**: 単純Ordinalでは桁違いのID順が数値順と一致しない（sm199 が sm20 より先になる）。IDの大小を割り当て順と直感的に一致させるため、`RankingIdComparer`（`nicorankLib/Analyze/model`）で種別→数字の順に比べる。数字化できないIDが混ざっても例外にせず決定的順序を保つため、数値化の有無で群を分けてから群内で辞書式比較し、数値化できる正規IDを先にする（直接フォールバックすると推移律が崩れ sm10・sm10a・sm9 の循環になるため）。最終段も辞書式のため常に決定的になる
- **Comparer1個にまとめる**: ThenByの二次比較子は一次キーが等しい同点ペアにだけ呼ばれるため、同点時だけ分解すれば処理コストが最小になる。キー抽出をThenBy2段に分けると全件分解が毎回走るため不採用。`SabunReader` の `Substring(2)＋TryParse` と同型の defensive な扱いにする
- **並列ソート前にポイントを単一スレッドで確定させる**: `Ranking.CalcPoint` のキャッシュ（`workPointTotal`）はスレッドセーフでなく計算途中の部分値を書き込みながら進めるため、6タスクの並列初回計算が重なると別タスクが部分値を読んで順序が不定になる（単体テストの全件実行で1回だけカテゴリ順位がずれて発覚した既存の競合）。タイブレークの決定的保証のために `Task.Run` 群の前で全件の `PointTotal` を読んで確定させる。読むだけなら競合しない。`CalcPoint` 自体へのロックは範囲が広がるため見送る
- **T31ブランチにも取り込む**: 本来#34は#31比較終了後に着手する建前だったが、順位が安定しないと1ヶ月比較自体がやりにくいため、developと `feature/t031-logofficial-prune-sohistory` の両方へマージする（#35と同一方式）

---

## Snapshot API v2更新チェック（Issue #38）

### Context

- スナップショット v2 のデータは AM5:00（JST）時点だが参照可能になる時刻はデータ蓄積とともに後ろ倒し（2026-09-20実測で `last_modified=07:08`）。更新完了の後ろ倒しに合わせ定期タスクの開始時刻を見直してきた経緯があるが、それでも前日データをつかむ危険があり、前日DBで後段の差分がすべてずれる
- 公式ガイドに切り替え日時エンドポイント（`.../api/v2/snapshot/version` → `{"last_modified": "..."}`）があるため推測ロジックは不要
- WinForm（手動）とCLI（無人・NASメール運用）で事後動作が異なる。「取得成功なのに異常終了」を作ると運用の切り分けが難しくなるため、タイムアウト時は取得自体をやめて異常終了する方式にした

### Decisions

- **判定と待機と取得を3分離**: `SnapShotVersionChecker`（取得→パース→JST日付比較の3値判定）・`SnapShotVersionPoller`（5分×最大1時間の待機）・`SnapController`（取得専任のまま）。待機と取得を分けると「タイムアウト時は取得せず終了」が呼び出し側に素直に書ける。取得成功＋遅延の畳み込み（終了コードの意味が二重になる案）は不採用
- **JST比較は `ToOffset(+09:00)` で寄せる**: `DateTime.Today` は実行環境TZ依存でNAS側設定次第で日付境界がずれる。`last_modified` のオフセットと実行時刻の両方をJST化してから `Date` 比較する
- **タイムアウト時は `InitilizeDB` に触れない**: 既存DB削除を伴うため、前日データでの上書きも当日ファイルの破壊も起きない。終了コード2でNASメールが飛び9時枠見直しのトリガーになる。DBエラーとの切り分けのため `nicorankerr.log` にリトライタイムアウトであることを記録する
- **version日時パースは `DateParseHandling.None`**: `JObject.Parse` 既定ではISO日時が `Date` トークンに化けて `+09:00` が落ちる（実装中に単体テスト8件失敗で発覚）。`JsonTextReader` で None を指定し文字列のまま `DateTimeOffset.TryParse` に回す。詳細は `pitfalls` 項目22
- **Winコンソールモードは対象外**: Linux CLIのみにリトライを実装し、Windows引数あり起動は従来通り。揃える場合は別タスクとする
- **待機の数え方は経過時間ベース**: 初回＋12回再チェックで約60分。精度不要のため超過分の延びは許容する。`RetryInterval`/`Timeout` は定数化し変更時はIssue見直しと判断するためテストで縛る

---

## Snapshot API v2の同時リクエスト制限（429）対応（Issue #57）

### Context

- 2026/12/03 の公式仕様変更で、Snapshot API v2 は同一IPアドレスからの同時リクエスト数を制限し、超過時は HTTP 429（`meta.errorCode=TOO_MANY_REQUESTS`）を返すようになった。ガイドは「リクエストは並列にせず、前の応答を受け取ってから次を送る」と明記している。
- 現状は `SnapShotAnalyze` と `TagRankAnalyze` が100件ページングを4並列で取得しており、新仕様に違反する。429は `InternetUtil` の汎用リトライに吸収され、`SnapShotAnalyze` のページ取得は `while(true)` で無限に再試行し、失敗しても成功扱いのままDBが完成し得た。
- ページ取得の境界に `offset <= offset_end` の重複があり、各ページを約2回取得していた。リクエスト数が約1.7〜2倍になり、429を悪化させていた。
- 運用はNASで月1＋週1の全期間取得。直列化で取得時間は増えるが、ユーザー許容は最悪24時間以内。

### Decisions

- **並列をやめて直列ループにする**: 公式ガイドの「並列にせず」に従う。`Parallel.ForEach` / `TaskOffset` / `lock` を削除し、offset昇順の単純ループにする。プロセス内の `SemaphoreSlim` は入れない。根本原因はNASとPCなど別プロセス・別マシン間の同時実行であり、プロセス内排他では解決しないため。再発防止はコメントとナレッジで行う。
- **重複ページ取得は直列化と同時に解消する**: `TaskOffset` を廃止し、`for (offset = 0; offset < totalCount; offset += 100)` にすることで、境界の二重取得と `offset == totalCount` の空ページ取得がなくなる。直列化による速度低下を、リクエスト数半減で一部相殺する狙いもある。
- **429はHTTP層と本文層の2層で拾う**: HTTP 429は `InternetUtil` の `ProtocolError` で検知し、`TxtDownloadStatus.TooManyRequests` を返す。HTTP 200 + `meta.status=429` はJSONをパースする呼び出し側で検知する。ニコ動APIは503で「HTTP例外」と「HTTP 200＋本文status」の両方の形があるため（pitfalls #28）、429も同様に両方を見る。`SnapShotJson.MetaJson` に `errorCode` / `errorMessage` を追加する。リトライ判定は `meta.status` 非200で行い、`errorCode` はログ・429注記の特定用である（errorCode単独では判定しない）。
- **429の待機は Retry-After 優先・5秒起点の指数バックオフ・上限60秒**: `Retry-After` は秒数とHTTP-dateの両方を受け付け、60秒でキャップする。HTTP層も本文層も `InternetUtil.GetTooManyRequestsDelay` の同じ値を使い、方針の乖離を防ぐ。429のHTTP試行は5回で打ち切り、永続429で取得全体を長時間止めない。
- **リトライの掛け算をやめる**: 通信エラーは `InternetUtil` が最大20回再試行済みのため、呼び出し側では重ねない。呼び出し側は本文 `meta.status` 非200（429/503等）だけを3回程度の有界リトライにする。`SnapShotAnalyze` の `while(true)` を廃止し、ページ最終失敗は `AnalyzeRank` から `false` を返して `SnapController` が中断する。CLIは終了コード2になり、無言のデータ欠落を防ぐ。
- **部分DBは残す**: 次回実行時に `InitilizeDB` が同日DBを削除して作り直すため、中断時の物理削除は不要。失敗時に「DBは不完全（要再実行）」とログに明記し、成功と誤認させないことを優先する。
- **進捗をページ単位で出す**: 直列化で長時間化するため、100ページごとに `StatusLog` へ進捗を出す。1回の取得は5万件（500ページ）上限なので、5000ページでは一度も出力されない。期間ごとの1行だけでは停止して見えるため。
- **タグ検索の件数二重取得は今回のスコープ外**: `CheckTagCountAsync` と `AnalyzeRank` がそれぞれ件数を取得する既存の重複は残す。429対策の主眼は並列解消とリトライ上限であり、件数受け渡しは別の最適化として切り分ける。

---

## oldlogのAPI障害時リトライと終了コード（Issue #51）

### Context

- ニコ動 API（nvapi）が 503 を返すと、oldlog は全 term でデータ 0 件のまま「集計終了」＋ exit 0 で終わっていた。NAS は終了コードでメール通知する運用のため、欠損に気づけず再実行の機会も失われる。
- 原因は「取得の失敗が Program まで届かない」ことの積み重ねだった。`AsyncExecuteAnalyzeRank` が term の成否を捨て、`GetGenreInfoList` の戻り値も未使用で、`meta.status != 200` を成功扱いする分岐や、ジャンル分岐の `break` 欠落（成功しても 4 回取得）、保存の書き込み失敗の握りつぶしも重なっていた。
- SnapShot（#38）で「5 分×最大 1 時間・タイムアウトで exit 2」の実績があり、同じ形に揃えるのが運用（NAS のタスク枠・メール）に素直である。

### Decisions

- **待機制御は `nicorankLib/Util/RetryPoller` に分離**: `SnapShotVersionPoller` は「更新判定」専用で、判定結果の3値やversionのパースに密結合している。汎用の再試行部品として流用すると片方の都合で他方の運用を巻き込むため、別クラスにした。nicorankLib に置くのは、oldlog（net8）から参照でき、UnitTest（net48・nicorankLib のみ参照）でフェイク時計による検証ができるためである。待機値（5分・1時間）が二重化するが、共通化は別 Issue とする。
- **予算は「初回失敗時点から1時間」で、呼び出し間で共有**: 実行開始から数えると、週刊の更新待ち（正常系で数時間かかりうる）の後に起きた障害へ猶予を与えられない。一方でジャンル一覧と term 群がそれぞれ 1 時間待つと最悪 2 時間になり定期タスク 1 枠を超えるため、`RetryPoller` インスタンスを 1 つ作って予算を共有する。
- **term 単位でリトライし、成功済み term は再取得しない**: 週刊の `ApiXML.db` は約 26000 件の動画情報取得を伴うため、1 カテゴリの失敗で全体をやり直すと無駄が大きい。attempt ごとに `RankApi2Json` を作り直すのは、`RankApi2JsonDaily.Initilize` がトレンドタグのジャンルを `GenreResultList` へ追記するため、使い回すと重複するからである。`today` はコントローラ生成時に固定しているので、再試行が日付をまたいでも保存先フォルダは実行開始日に揃う。
- **成功判定は「取得できて、保存まで完了したか」**: 従来の `SaveOldRankingData` はデータがあれば書き込み失敗でも true を返していた。これを false に変え、ディスク容量不足やパス不正でも「成功」と報告しないようにする。`SaveApiXmlCache` の失敗は従来どおり JSON 保存の成否に影響させない（2019 側は無くても本地で継続できるため）。
- **書き込み失敗時は `CheckString` を更新しない**: `CheckString`（`lastweekly_all.json` / `lastmonthly_all.json`）は週刊/月次の更新チェックの比較元である。JSON 本体が欠けたまま比較元だけ新しくなると、次の再試行が「更新なし」と誤判定して #52 の無上限の更新待ちに入り、1 時間で打ち切る保証が崩れる。失敗時は前回値のまま残し、更新を検出し直せるようにする（レビュー指摘）。同じ理由で、失敗時に「結果を保存しました」ではなく「一部のファイルを保存できませんでした」と出す。
- **部分失敗は exit 0、全滅時だけ exit 2（ユーザー判断）**: 1 カテゴリの一時的な失敗で NAS のエラーメールを出し続ける運用負担を避ける。代わりに API エラー件数を数え、term 終了時に `StatusLog` と `nicorankerr.log` へ「何件欠けたか」を要約して残す。ヒット 0 件は API 正常なので数えない（空のトレンドタグを失敗と誤検知しないため）。
- **`meta.status` は HTTP ステータスと別**: 503 が HTTP 200＋本文 `meta.status=503` で返る場合、`EnsureSuccessStatusCode` では検出できない。5 つの取得メソッドすべてで非 200 を失敗として返す（従来は後続の null 参照で偶然 false になるか、true のまま成功扱いになっていた）。
- **`HttpClient.Timeout` を 30 秒**: 既定 100 秒のままだと、無応答の相手に 1 カテゴリで最大 100 秒×試行回数を待ち、「約 1 時間で打ち切る」保証が崩れる。503 は即座に返るため正常応答には十分である。
- **予期しない例外はリトライせず即 exit 2**: 取得失敗は `false` で返す契約とし、例外まで 1 時間リトライするとバグを隠して実行時間だけ延ばすため。Program の既存 catch がそのまま受ける。
- **更新待ち（週刊/月次の `while(true)`）は今回の対象外**: 正常系の待機であり、障害リトライとは別の上限設計が要る。無期限ハングは Issue #52 で扱う。

---

## 過去ランキングの取得不可日とデータなしマーカー（Issue #53）

### Context

- 2026-10-22 のニコ動緊急メンテナンスで oldlog が `old-ranking/daily/2026-10-22/` を作れず、nicorank2019 が存在しない日を毎回取得しようとして止まった。
- `TxtDownLoad` は 404 を20回リトライし、daily と total で約12分待つ。その後 `MessageBox` が出るが `Task.Run` の中から出るため見落としやすく、日付も登録されないので次回も同じことを繰り返す。
- 404 は「未提供」「Webサーバの設定ミス」「データ削除」の区別がつかず、自動でメンテナンス日にするのは危険である。

### Decisions

- **明示マーカー方式**: 空の `file_name_list.json`（`[]`）だけを「データなし（メンテナンス）」とみなす。404 からの推測はしない。運用者が置いた明示的な意思表示であり、404 より誤判定が少ない。
- **daily を基準にする**: daily が `[]` なら total/weekly/monthly を取得せず、その日をメンテナンス日として確定する。daily が 404 / 通信エラー / 0件のときも、total 等にデータがあれば登録せず、その結果区分をそのまま返す。total だけ登録すると累積値と日別値が混ざるうえ、`RankingDate` が進んで daily を二度と取得できなくなるためである。マーカーは1ファイルで済み、取得も速い。
- **当日404は登録しない**: 当日分はまだ公開されていない可能性がある。ここでメンテナンス日として登録すると、後から公開されたデータを永久に取り込めなくなる。翌日以降に404なら過去日としてダイアログを出す。
- **404は即断念**: データが無いことが確定している404を20回リトライしても結果は変わらない。`TxtDownLoad` に `retryOnNotFound` を追加し、過去ランキングJSONだけ false にする。他の呼び出し（スナップショット等）は「まだ公開されていない」を待つ従来動作を維持する。
- **200だが0件は失敗扱い**: ジャンル取得全滅や公開途中の可能性があり、メンテナンス日と誤認するとデータを永久に欠落させる。404（データ無しの確定）とは分ける。
- **マーカーはoldlogが全滅時だけ置く**: 1時間リトライしても全term失敗（exit 2）したときだけ、対象termの日付フォルダへ `[]` を置く。部分失敗（exit 0）では置かない（一部termのデータを日全体のメンテナンス扱いで捨てないため）。既存データは上書きしない。
- **過去ランキングJSONだけ5秒タイムアウト**: `NicoranWebClient` が定義だけされて未使用だったため、タイムアウトを指定できなかった。応答ヘッダー待ちの上限を引数化し、静的ファイルである過去ランキングJSONだけ5秒にする。スナップショット検索APIは応答に時間がかかることがあるため、既定は従来と同じ100秒のままにする（本文の読み込み時間は含まない）。
- **DB登録失敗は中断**: 従来は `break` して true を返し、日が欠けたまま集計を続ける可能性があった。今回の経路整理に合わせて false（中断）に揃える。

---

## ApiXML由来の削除判定を順位に影響させない（Issue #40）

### Context

- `ApiXML.db` は表示用キャッシュの位置づけだったが、`NicoApi.GetUserInfo` / `GetMovieInfo` が取得失敗・Status非ok・行なしで `isDelete` を立てていた
- `isDelete` は順位計算前の除外（SP・タグ検索）やポイント0化（週刊）に使われるため、取得タイミング次第で順位全体がずれた。再取得の有無は実行日で変わり、読む行も最新指定がなく不定だった
- SPは動画IDの一覧から出発し投稿日・タイトルを動画情報に頼るため、取れないだけで除外が起きていた

### Decisions

- **表示と存否の分離**: `GetUserInfo` / `GetMovieInfo` から `isDelete` 代入を除去し、失敗時は空欄・既定値のまま残す。各Reader（`MovieInfo` / `Genre` / `UserInfo` / `FavoriteTag`）も確保・読取の失敗で集計中断しない。なぜ中断しないか: キャッシュ扱い（最悪作り直し）のものを理由に集計全体を止めると、1件の取得失敗が全件失敗に見えるから。除外の判断は入力側（スナップショット差分・Sabun・Hidden）に残す
- **最新行読みに統一**: `GetLockedTags` と同じ `ORDER BY 取得日 DESC LIMIT 1` にする。複数行が残った場合の不定読みをなくすため
- **SPの欠落は案B（あるものを使う）**: `SpMovieInfoFallback` がタイトル空欄分だけ `LastResult` 最新タイトルと `LogOfficial` 期間内初見日（`MIN(集計日)`）で補う。新規取得はしない。初見日は本物の投稿日ではなく生成時刻の代わりの参考値であり、除外には使わない（方針は「残す」。検索下限が基準-7日のため除外分岐にも到達しない）。どちらもなければ空のまま残す。タイトル検索は `種別=Weekly` 限定で主キー経路を引き、なければ全体にフォールバックする（`LastResult` の主キーは種別・集計日・IDのためID単独では全表走査になる）。案A（スナップショットDBへの文字情報追加）は約900万行の肥大化と取得負荷のため見送り、Issue #41 に分離する。ジャンル空欄は許容し、影響が大きければ案Aを再検討する
- **週刊は事前取得で欠落自体を減らす**: oldlog週刊保存時に全ID約26000件を一括取得して日付フォルダへ `ApiXML.db` を置く。DB形式にした理由は、2019側が今のまま開けて読み書きコードが要らないから（json/tsvは取込コードが要る）。一時名で作ってから置き換え、2019側は一時置き場経由で新しい取得日だけ取り込む。運搬なしでも本地継続する
- **削除表示はタイトル欄の目印**: `Ranking.DeletedTitlePrefix`（【集計後削除】）を空欄タイトルに付ける。列追加・順序変更をしない理由は、手動アップロード先への互換を守るため。Status明言と行なしの区別はしない（区別のための再取得がタイミング依存を戻すため）

## 手動DB最適化（Issue #32）

### Context

- #31の日次pruneではVACUUMしないため、断片化が気になったときに手動で最適化する置き場所が必要になった
- 要求はIssue #32の壁打ちコメント（2026-09-08）にあり、DBごとに処理が異なる。素のVACUUMだけでは満たせない（VACUUMのみの初版はこの見落としで作り直した。経緯はarchive参照）
- UIは先にモック（32.1）で固めた。対象4DB・実行前後2列・#41予告枠・ログ欄なし・実行ボタン文言まで確定済みのため、中身実装ではレイアウトを変えない

### Decisions

- **`DbOptimizer` は `Util` の static クラス**: `DbMigrationCoordinator` と同層に置き、UIに依存させない。staticにしたのは状態を持たないため（`ApiUrlBuilder` と同型）。`Optimize(dbPath[, today])`・`FormatFileSize`・`GetDefaultTargets()`・`CutoffOneYearAgo(today)` を公開し、単体テストから直接呼べる。日付指定付き overload は境界テストの決定性のため
- **DBごとにprune＋VACUUM（順序DROP→DELETE→VACUUM）**: `PruneByDb` でパス判別する。VACUUM手順自体は移行時と同一（`SQLiteCtrl` で開いて `VACUUM;` を1発。トランザクションで包まない）。PRAGMA系は `Open()` 側で面倒を見るため呼び出し側では触らない
- **ApiXMLはDROP＋1年削除**: `IDConvert` は有効な読み書きがコメントアウト内のみで `CREATE` がないため、`DELETE` ではなく `DROP TABLE IF EXISTS` で表ごと落とす（冪等）。`NicovideoThumb` は `取得日 < 1年前` を削除する。取得日はyyyyMMdd文字列・INTEGERの両格納がありうるが、どちらも数値比較できるため整数パラメータで比較する（`ApiXmlCacheImporter` の比較と同一考え）。コメントアウト `convertMovieID` は実装時に除去する（壁打ち申送り通り）
- **DailylogはDELETE限定・DROP禁止**: 本番コードに `CREATE` 経路がなく、表を消すと再作成されないため。全削除でも再集計で自己回復する
- **NicoranHistoryはWeekly旧下位のみ**: `LastResult` の `種別=Weekly AND 総合ランク>1001位以下 AND 集計日<=1年前` を削除する。SP削除はしない（Ver0移行で削除済みのため毎回0件の空振りになる）。`LastResultInfo` には触れない（上位1000行が残る日の設定XMLを守るため）。種別はパラメータ化する（ダブルクォート直書き回避）。境界は1000位ちょうど残す・1年前当日を含む
- **1年前境界は実行日起点のローリング計算**: `CutoffOneYearAgo(today)` でyyyyMMdd整数にする。#31の保持境界（DB内最新日起点）とは起点が異なる。#31は日次更新の窓ずれ防止、こちらは手動実行の直感（押した日の1年前）のため。変える場合はIssueで合意する
- **ファイル不在はスキップ扱い（失敗にしない）**: Dailylog.db等は未実行モードでは存在しないのが正常であり、不在自体は異常ではないため。UIはサイズ欄に「なし」と出す
- **サイズは `.db` 本体のみ**: `-wal` / `-shm` の合算はしない。接続クローズ時のチェックポイント後に本体サイズを測るため前後比較は成立する（VACUUM自体の効果ではなく測定順序が根拠のため、順序を変えると壊れる）。合算すると実行前後で測り方がぶれるため採用しない
- **表なしDBへのpruneは失敗させる**: 期待する表がないDBは異常状態であり、黙ってVACUUM成功にすると異常を見逃す。fail-fastで理由を残す（移行時の失敗時中断と同一考え）
- **非同期は `Task.Run` + `await`（`BackgroundWorker` 不使用）**: 既存の `ExecuteAnalyzeAsync` と同型にする。DB件数ステップで進捗を更新でき、UI更新はawait復帰後のUIスレッドに寄るため、pitfalls項目19（集計スレッドからのコントロール参照禁止）に触れない。条件の退避もタグ検索の `TagExecuteContext` と同一理由で行う。`_vacuumRunning` フラグで実行中の条件編集によるボタン復活も抑止する
- **実行中は実行系ボタンを無効化**: 最適化ボタン・チェック4件・各集計ボタンを止め、逆方向（集計実行中の最適化開始）も `ExecuteAnalyzeAsync` 側で止める。集計との同時実行によるDBロック競合を防ぐ。VACUUM自体は原子性があるため、最悪でも失敗表示に留まり破損しない。タグ集計同士の相互ガードは既存挙動であり今回の範囲外（別扱い）
- **ApiXML／Dailylogのパス定数は `DbOptimizer` に持つ**: `DB.cs` に定数がないため、`NicoApi`／`ApiXmlCacheImporter`／`TyukanAnalyze` と同一値をここに定義する。値ずれは最適化対象と集計参照先の食い違いになるため、変更時は同時更新すること（単体テスト `GetDefaultTargets_MatchesKnownPaths` で既知値との一致を縛る）
- **サイズ表示の進数は1024固定**: Windowsのエクスプローラ表示と合わせるため。`BytesPerUnit` として定数化する（マジックナンバー抑止）。保持年数・順位境界も定数化する（仕様値のため。`RetentionYears`／`WeeklyRankKeepLimit`）

---

## タグ検索のデータ時点表示とOFFSET節別化（Issue #39）

### Context

- v2最新値モードは集計日DBを使わないため、画面上にデータ時点が残らず切り分けができなかった。参照インデックスは日次更新のスナップショットであり、表示すべき値は `last_modified` が正しい
- `MYLIST_OFFSET` をタグ検索用に変えると週刊・SPに波及した。`POINT` 系はSP／TAGRANK節で独立しているが、OFFSET系は共通1つのみだった
- ユーザー回答で確定した条件：時刻は `05:00` 固定・表示はON時のみ・取得は件数確認のたび・確認不能時は中断・OFFSETは4種すべて節別化

### Decisions

- **時刻は `05:00` 固定・日付は `last_modified` のJST日**：`last_modified` の時刻はDB反映完了時刻（実測07:07〜07:14）であり、仕様上のデータ時点（5:00）と異なる。完了時刻を出すと「その時刻の値」と誤解されるため、日付だけ使い時刻は固定する。JST化は `SnapShotVersionChecker.ToJst` に寄せる（#38と同一。NASのTZずれ防止）。`DataHour`／`DataMinute` は定数化し、変更時はIssue見直しと判断するためテストで縛る
- **表示場所は `grpTag` 内の件数近傍・OFF時は非表示**：要求の主語が「検索APIを直接たたく検索画面の機能」であり、DB使用モードに `DBVersion.集計日` 表示まで広げるとDB読み追加と分岐が増える。変更範囲最小のためON時のみ表示し、OFF時・未確認時・条件変更時は非表示に戻して古い時点の残留を防ぐ
- **取得は `CheckTagCountAsync` 内で件数成功後に直列**：Issueの「件数確認時点のデータ切り替え日時」に合わせる。件数失敗時は version を叩かず無駄打ちしない。並列化は見送り（件数失敗か version 失敗かの切り分けが不明瞭になるため）。`await Task.Run` でUIブロックしない（#38と同型の罠回避）
- **確認不能時は件数確認自体を失敗扱い（`null` 返却）**：不明な時点のまま集計すると切り分け不能な成果物が残る。ラベルは出さずエラーダイアログで中断し、両呼び出し（件数確認ボタン・ランキング計算ボタン）とも集計に進めない
- **整形は `TagSnapshotTimestamp` に分離**：WinFormsのラベルは単体テストで駆動しにくい。日付整形だけ純粋処理に切り出すと `05:00` 固定・JST日付・`Z` 表記・Unknown時をテストできる
- **OFFSET4種は項目単位フォールバック（読み）・節内生成（書き）**：`POINT` 系の節単位切替（4項目全部必須）を流用すると、1項目だけ変えたいときに4項目全部書く必要が生じる。コメントの要求（MYLISTだけ変えたい）に素直に対応するため、読み取りは節内に対応要素があれば節内値・なければ共通を使う。書き込みは読み取りと異なりモード別の節へ書く（なければ共通の現在値を引き継いで生成する）。なぜ生成するか：節内要素なしのまま共通へ書くと、タグ用のつもりが週間共通値を書き換え、Issueの目的であるモード間の波及防止が崩れるためである（reviewer指摘で発覚し修正した）。節そのものがない旧XMLでは空の節を新設してから要素を生成するが、`UseTagRank` の節単位判定には影響せず他項目は週間フォールバックのままである。なお節新設により `GetXMLString` の設定スナップショット（NicoranHistory.dbの `LastResultInfo`）に空節＋生成OFFSETが載ることがあるが、アプリは `nicorank.xml` 自体を書き戻さないためファイル肥大はなく、設定スナップショットとしての差分は許容する。既定値は `Config` 内の定数に集約する（将来の既定値変更での修正漏れ防止）
- **`Load`／`Save` の呼び出し側は不変**：タブ切替時の既存 `Load`・`Save` がそのままモード別表示・保存になる。参照・書込先の切り替えは `Config` 内に閉じる
- **集計中はタブ切替を止める**：`Ranking.CalcPoint` は `Config` を都度読むため、タグ検索集計の途中でタブを切り替えると残りの動画が別モードのOFFSETで計算され得る（ポイント倍率系の既存露出でもある）。`ExecuteAnalyzeAsync` で `tabPageOut.Enabled = false` にし、集計中のモード切替自体を塞ぐ。完了時は必ず戻す

---

## BasicOption の破棄経路整備（Issue #44・提案元 #42）

### Context

- #40 で `SnapShotSabunReader.Dispose` / `TagRankLiveSabunReader.Dispose` の中身は直し、予備補完が自前で開いた接続も閉じるようにした。しかし呼び出し側が `Dispose` を呼ばないため、実運用では閉じられなかった。`frmMainSyukei` が `MainFactory` を保持したまま集計し、完了後も Reader を破棄しない。既存のライフサイクル設計に起因する問題である。
- 1回の集計後にプロセスが終了する通常運用では実害は小さいが、同一プロセスで再集計するとハンドルが積み上がる。SP の1回集計で最大4本（集計日DB・基準日DB・予備補完2本）の接続が開く。
- `BasicOptionBase` が `IDisposable` を継承していなかったため、呼び出し側は個別の型を知らないと破棄できなかった。破棄の契約が型に表れていないことが根本原因である。

### Decisions

- **`BasicOptionBase : IDisposable` 化＋空の仮想 `Dispose`**：呼び出し側（`RankingAnalyze`）はリストとして一括破棄するため、個別の型を知らなくても破棄できる必要がある。資源を持たない7件（`HiddenMovieDelete`・`SabunReader`・`LastRankReader`・`LastRankCsvReader`・`GenreInfoReader`・`MovieInfoReader`・`TagRankLiveTotalReader`）は集計メソッド内で `using` / `try-finally` の都度破棄であり、集計後に残る資源を持たないことを実コードで確認済みのため、基底の空実装のまま何も書かない。将来資源を持つ派生が増えたら、そのクラスだけ `override` を追加すればよく、呼び出し側の修正は不要になる。
- **資源持ち3件は `override` に寄せ替え**：`SnapShotSabunReader` / `TagRankLiveSabunReader` / `TagRankTotalReader` の明示的実装（`void IDisposable.Dispose`）を `public override void Dispose` に変える。明示的実装のままだと、基底参照からの呼び出しでは基底の空実装が呼ばれて接続が残るため。冗長な `, IDisposable` 宣言は除去する。
- **注入接続の所有権は `SpMovieInfoFallback` と同一流儀**：3 Reader に `_ownsDbCtrl` フラグを持たせ、自前生成分のみ閉じる。コンストラクタはテスト差し替えのために注入を受け付けるが、読み手の接続を閉じると呼び出し側の所有権を壊すため。本番経路は常に `null` 渡しのため挙動は変わらない。
- **破棄の連鎖は Factory→RankingAnalyze→BasicOption**：保持と実行順の管理を担う `RankingAnalyze` が `BaseOptionList` を一括破棄し、生成責任を持つ `ModeFactoryBase` が `RankingAnalyze` の破棄に委譲する。`RankingList` は破棄しない（マネージの結果列表であり、出力処理が集計後に使うため）。`RankingAnalyze` / `ModeFactoryBase` の `Dispose` は冪等・null 安全とし、1件の破棄失敗でも残りを続けて `ErrLog` に残す。両者ともマネージドのみを保持するためファイナライザは付けない。
- **UI 側は付け替え前と出力後に破棄**：`frmMainSyukei.AnalyzeAsync` で新 Factory の代入前に旧 Factory を破棄し（再集計時の積み上がりの主犯対策。失敗経路でも漏らさない）、出力処理を `try-finally` で包んで終了後に破棄する。`RankingHistory` の `using` 破棄と対称にする。
- **失敗経路でも生成物を残さない**：`ModeFactroySP` / `ModeFactoryTagRank` の `Open` 失敗時は Reader を破棄してから `false` を返す。成功時は `RankingAnalyze` に渡して Factory 経由で破棄する一方通行とし、二重所有にしない。`TyukanAnalyze` 内側の使い捨て `RankingAnalyze`（中身は資源なしの `SabunReader` のみ）は `using` 化し、日別ループでの積み上がりに備える。
- **Ext 側は対象外（見送り）**：`IExtOptionBase` はインターフェースであり、.NET Framework 4.8 の C# では空の既定実装を付けにくい。現状の実装（`FavoriteTagReader`・`UserInfoReader`・`TyokiHantei`）は呼び出しごとに自前接続を生成して `finally` で破棄するため持ち越しがなく、今回の漏れの主犯ではない。将来の net8 移行時に再検討する。

---

## 実装済みの設計判断（要点）

詳細は `docs/knowledge/db.md`・`docs/knowledge/testing.md` を参照。

### SQLiteCtrl の接続設計（btreeInitPage 対策・2026-06-03）

- **接続文字列**: `Pooling=False`（環境によって問題を起こすため）、`JournalMode=Wal`、`DefaultTimeout=30`
- **PRAGMA**: `journal_mode=WAL` / `synchronous=NORMAL` / `temp_store=MEMORY` / `cache_size=-8000` を接続時に一律適用
- **グレースフルフォールバック**: PRAGMA 設定に失敗しても接続自体は維持（例外は握りつぶし、呼び出し側でログ出力）
- **根拠**: 単一の巨大トランザクションで WAL ファイルが肥大化し `btreeInitPage() returns error code 11`（SQLITE_CORRUPT）が発生していた。バッチコミットと併せて破損リスクを低減。

### SnapShotDB の大量データ登録設計（2026-06-03）

- **5000件ごとのバッチコミット**: 単一トランザクションでの WAL 肥大化を回避。1件ずつのコミットによるオーバーヘッドも回避（約200Byte/行 → 約1MB/バッチで I/O とメモリのバランスが良い）
- **INSERT OR IGNORE**: 従来の `INSERT ... WHERE NOT EXISTS` から変更。重複 ID 除外のセマンティクスを保ちつつ SQLite の最適化パスを利用
- **パラメータ事前生成・再利用**: `SQLiteParameter` をループ外で一度 `Add()` し、ループ内では `.Value` のみ代入。GC 圧力の削減
- **Rollback の例外処理**: `try { aCmd.Transaction?.Rollback(); } catch { }` でロールバック失敗を握りつぶし、元の例外を確実に上位へ伝播

### ISQLiteCtrl 抽象化とテスト容易性（2026-06-23）

- `SQLiteCtrl` から `ISQLiteCtrl` インターフェースを抽出し、`OpenInMemory()` を追加
- DB 操作クラスには `ISQLiteCtrl dbCtrl = null` のオプショナル引数でコンストラクタ注入（テスト時のみ注入、本番は従来通り `new SQLiteCtrl()`）
- **根拠**: SQLite 移行時に Microsoft.Data.Sqlite 版が同一インターフェースを実装すればテストコードの変更がゼロになる。DI コンテナは過剰設計。

### テスト観点は「操作パターン」単位（2026-06-23）

- クラス単位ではなく SELECT / INSERT / DDL / エラー の操作パターン単位でテストを整理
- **根拠**: 移行後のクラス構成が変わる可能性があり、操作パターンごとのテストがあればどの実装でも検証可能

### テスト基盤（2026-06-23）

- モック: Moq 4.x（.NET Framework 4.8 対応・MSTest との互換性・広く使われている）
- テストデータ: `UnitTest/Fixtures/` に配置し、ビルド時に出力ディレクトリへコピー（絶対パス依存の排除）
- 既存の実行不能テストは削除し、書き直し（`TestPointCalc_POINTALL_VOCACOLE2023` は維持）

---

## ライブラリ層の表示抽象への寄せ（Issue #43）

### Context

- #40で `NicoApi` の進捗表示を `StatusLog` 経由の `\r`＋間引き方式に直した際に、同種の層分離違反が残っていることが分かり束ねたもの。ライブラリが直接 `Console` を触ると、WinForm呼び出し・Linux CLI運用・ログリダイレクト時の振る舞いが不定になる。
- oldlogのエントリポイントは既に `StatusLog` 受け手（`ConsoleLogWriter`）を注入済み（#40）であり、lib直書き分は受け手経由分と出力先が二重化していた。`Cli` の `skipMessage` では `StatusLog`＋`ErrLog` の分け方で二重表示を避けた前例がある。
- `UIConfig.SilentMode`／`LocalXml` はどちらも書き換え箇所がなく常時既定値のデッドフラグであり、`GetWch` の `Console.ReadLine` 分岐と `ErrLog.Close` の待ち分岐は到達不能だった。
- `frmMesseageDialog.TextBoxWriter` は保持した `TextBox` を無視して `Console` に書く矛盾があり、ダイアログに何も表示されなかった。ダイアログ自体は現在 `new` されていないが、名前と実装の矛盾は将来の罠になる。

### Decisions

- **進捗・状態通知は `StatusLog`、例外の詳細は `ErrLog` に寄せる**：`SnapShotAnalyze` の件数表示・`NicoRankiApi` の状態通知・`RankApi2Json` 系の進捗・`Program` 系の結果報告は `StatusLog` へ出す。受け手がコンソールのため cron メールの見た目は変わらない。例外を伴う箇所は `ErrLog`（ファイル）に残す。なぜ分けるか: 進捗は運用の可視性（コンソール／メール）が主であり、例外詳細は事後切り分け（ファイル）が主だから。呼び出し側が黙って `false` を返す経路ではコンソール可視性が失われるため、その場合に限り両書きにする。
- **文面・終了コード・`--help` は変えない**：表示先の統一のみを行い、運用（NASメールの本文・終了コード判定）に影響させない。`--help` の使い方表示はログではなく引数応答であり、受け手の有無に依存させないため `Console` のまま残す。
- **`GetWch` は既定値返却のみにし、フラグ自体は温存する**：`Console.ReadLine` を除去して非コンソール環境のブロック懸念を消す。`SilentMode`／`LocalXml` の削除は `ErrLog.Close`・`NicoApi` まで波及し今回の目的を超えるため別タスクとする。
- **`TextBoxWriter` は `TextBox` 参照＋ `Invoke` 対応に修正する**：`BackgroundWorker` の `DoWork`（別スレッド）から呼ばれるため `BeginInvoke` で UI スレッドへ寄せる（pitfalls項目19と同型）。ダイアログ自体の削除・配線復活は別スコープとする。
- **進捗ヘルパーの共通化は見送る**：`\r` 上書き＋間引きが要るのは `NicoApi` の大量並列取得のみであり、`SnapShotAnalyze`（窓ごとに1行）・oldlog（ジャンル単位の低頻度行）は `WriteLine` の1行ずつで足りる。第二の利用者がいない共通化は先取り抽象になるため、高頻度進捗の利用者が出たら再検討する。

---

## ベースライン配布と自動取得（Issue #36）

### Context

- `old-ranking` の日別 JSON は2019年からの蓄積で数百GB規模になり、Web 側を直近1年に整理すると空 DB からの追いつき再構築ができなくなる。対策は完成済み DB のコピー配布で行い、日別 JSON 互換の維持にはこだわらない。
- PG 配布（GitHub Release のホワイトリスト、DB 含まず）と連動させると、2GB の肥大化と MOTW（pitfalls 項目16）や個人データ上書きの危険が戻る。データ配布は別寿命にする必要がある。
- 取得失敗を順位に響かせない分離（#40）、表示と記録の経路分離（#43）、自前接続のみ閉じる所有権（#44）がそろい、不在時取得を載せられる状態になった。週刊 `ApiXML` の蓄積は #41 に委ねる。

### Decisions

- **配布場所は NAS の Web 公開＋ `baseline.json` を最新ポインタにする**：`\\ds224\web\nicorank\baseline\` → `https://2daime.myds.me/nicorank/baseline/`。過去ランキング JSON（`Config.URL_JSON_TARGET` 既定）と週刊 `ApiXML.db` 運搬（`ApiXmlCacheImporter`）ですでに同ホストの参照実績があり、`InternetUtil.FileDownLoad` の経路を延長できる。nicoplayer の家庭内配布（`updates/`＋`version.json`）と同型の運用にする。
- **`baseline.json` はスクリプト自動作成・sha256 必須にする**：日付・ファイル名・サイズ・sha256 はすべて機械から取れる値であり、人間が写すと桁や文字列の取り違えが起きる。機械が書いて機械が読むことで運用負荷を増やさず検証を強くする。配布スクリプトは `tools/make-baseline.ps1` が原本であり、運用は配布フォルダのコピーを使う（PCのどこに置いたかを探す手間をなくすため）。
- **zip名は固定し改名作業はしない**：`LogOfficial.zip`／`NicoranHistory.zip` のまま置くだけにする。日付入りの長い名前に直す作業自体が取り違えの元だからである。日付は `baseline.json` の中にだけ持つ。単一最新の運用とし世代は残さない（世代を残したい場合は人間が事前に退避し、ツールでは対応しない）。
- **スクリプトは実行場所に依存させない**：出力先はスクリプト自身の場所（`$PSScriptRoot`）にし、DBフォルダは `-DbDir` で指定する（省略時はカレント）。カレント依存の既定値では置き場所と実行場所のずれで誤動作するためである。2GB級の圧縮では進捗バーが長時間出て不安になるため抑止し、開始と完了だけ表示する。
- **発火条件は本地ファイル不在時に絞る**：既存環境の DB を勝手に置き換えると蓄積データの上書き事故になる。不在の新規環境だけが通常起動で最新化できれば「手動と変わらない」状態は解消できる。取得失敗時は `EnsureMigrated` 前に中断する（fail-fast 維持）。
- **参照先は `SYSTEM/URL_BASELINE` の任意要素にする**：なければ既定 URL を使う。既存 `nicorank.xml` に要素がなくても従来通り読めるようにし、配布場所を変えたい場合だけ書けば済むようにするためである（#39 の OFFSET 節別化と同一の考え方）。
- **キャッシュ2種の確保は best-effort とする**：`ApiXML`（空ファイル＋`NicovideoThumb` 表確保）・`Dailylog`（空ファイル＋`Dailylog` 表確保。本番コードに CREATE 経路がないためここで持つ）。確保失敗を理由に集計全体を止めると 1 件の失敗が全件失敗に見えるため、中断しない（#40 と同一の考え方）。
- **zip は DB ごとに分離する**：一式 zip にすると部分欠損対応の中央管理者が必要になり、`DbMigrationCoordinator` の所有分離と逆方向になるためである（Issue #36 本文の方針を維持）。
- **取得本体は `Util` に置き UI に依存させない**：`DbMigrationCoordinator`・`DbOptimizer` と同層にし、取得処理の差し替え口を持たせて単体テストから直接呼べる。表示は `StatusLog`・記録は `ErrLog` に寄せる。

---

## 過去集計の抜けチェックとベースライン復旧（Issue #45）

### Context

- 担当制で週刊集計を回しているが、自分の担当週だけ集計する人が多く、集計抜けが発生している。短期の空きは前回順位が取れないため気づけるし翌週の集計しなおしで直せるが、長期の空きは長期動画判定（`History` の連続記録）が切れて後から直せず、しかも気づきにくい。
- #36 の不在時自動取得は既存DBを置き換えないため、抜けありDBを直す手段になっていない。配布者の更新忘れもゼロではないため、再集計による復旧（#46）もバックアップとして残すが、本命は配布DBによる復旧である。
- メンテ週に週刊モードが中間ロジックで代替した場合は `ModeFactoryWeekly.CreateHistory()` が `ResultHistory(Weekly)` を返すため `LastResult` が残り、抜けにならない。一方、土日の中間タブ（`ModeFactoryTyukan`）は `CreateHistory()` が null で `LastResult` を残さないが、期待週（月曜）とは別物のため対象外である。

### Decisions

- **判定材料は `LastResult（種別=Weekly）` に一本化する**：集計実行の存在証明として最も直接的だからである。`History` には種別列がなく週刊専用の前提が暗黙になるため、明示的な種別絞りができるこちらを選ぶ。`LogOfficial.Ranking` は公式取得の記録であり自前の集計実行とは一致しない場合があるため副資料に留め、`RankingDate` はメンテ除外のためだけに使う。
- **期待週は月曜固定・通常13週・1年オプション52週にする**：集計は月曜起点（`SabunReader` の基準日は月曜のみ変更可）のため固定する。通常の13週（約3か月）は全期間走査の処理負荷回避と、古すぎる検出が対処不能になること（`LogOfficial` は直近1年保持）の両立である。1年オプションは復旧可能な範囲と一致させる（1年より古い抜けは対処不能のため全期間モードは持たない）。週数は `DefaultLookbackWeeks`／`YearLookbackWeeks` に定数化する。
- **チェック本体は `Util` の static（`WeeklyGapChecker`）にする**：`DbOptimizer` と同型にし、UIを持たず単体テストから直接呼べる。日付計算・抜け判定は純粋処理に切り出し、DB読取は `ISQLiteCtrl` 注入でインメモリ検証する。メンテ判定の失敗は抜け側に倒す（除外側に倒すと本当の抜けを見逃し、長期判定の欠けが残るため）。
- **UIは手動ボタン先行・自動警告追加の2段階にする**：メンテタブの手動ボタン（`btnGapCheckExec`・1年オプション付き）は普段の集計フローを壊さず検証できる。週刊集計開始時の自動警告（続行／中止）は手動で誤検出がないことを確認してから足す。自動警告は週刊モードのみにし、集計対象日は抜けに数えない（`ExcludeTargetDay`。対象週の結果はこの実行で初めて書かれるため）。確認不能時は集計を止めない（DB不在は #36 の自動取得で解消できる正常系であり、初回利用者が詰むため）。集計スレッドからコントロールに触らない（pitfalls項目19）ため、チェック状態はUIスレッドで読み、実処理は `Task.Run` で行う。自動チェック中も `SetVacuumRunning(true)` で実行系ボタンを止め、連打による二重起動を防ぐ。
- **復旧は確認→退避→上書きの順にし、対象は NicoranHistory のみに絞る**：`BaselineDownloader.RestoreBaseline` が配布日確認・`DB/backup/<yyyyMMdd_HHmmss>/元名` への自動退避（`-wal`／`-shm` も一緒に運ぶ。WAL不整合で開けなくなる場合があるため）・サイズ・sha256照合・配置を行う。`LogOfficial` は毎回の日次更新で自己回復するため対象外とする（配布日が作成日のため内容日との比較では常に古い判定になり、復旧が実運用で使えなくなるため）。通常の不在時取得（`EnsureBaseline`・`ExtractSingleDb` の不置換方針）は変えず、復旧の上書き配置は検証付きの専用経路に分ける（一時展開DBの内容日検証→退避→移動。通常経路に上書き分岐を持たせると蓄積データの保護が崩れるため）。配布日 < 本地最大日の場合は警告して中断する（古い配布を被せると逆に抜けを増やすため）。上書き前には一時展開したDBの内容日でも比較する（manifest の日付は梱包日のため）。本地の最新日が確認できない場合（表なし・破損等）もデータ無しと区別して中断する（壊れたDBを古い配布で上書きし得るため）。退避コピー失敗時も配置を中止する（中途半端な上書きを作らないため）。失敗時は退避先から戻せる旨をメッセージに明記する。
- **再集計による復旧は別Issue（#46）に分離する**：再集計の自動化は範囲が大きい（当時の設定復元・前回CSVの連鎖・日付順の逐次実行）ため、今回のチェック＋配布復旧とは分けた方が安全だからである。

---

## アプリ自動更新（Issue #47）

### Context

- `lib/` 欠け事故（2026/10/03 報告の `batteries_v2` 不在エラー）の原因は、手作業上書きという配布形式にある。一部だけ上書きしても起動自体はでき、壊れていることに集計開始まで気づけない構造になっていた。文面改善では手順を読まない人に届かないため、構造を変える必要があった。
- DB 自動取得（#36）で「起動時にマスターと照合して足りない分を取る」仕組みと実装パターン（サイズ・sha256 照合・既存不置換）があり、流用できる。アプリ内取得のファイルには MOTW が付かないため、ブラウザ経由 DL 特有のブロック問題も消える。
- 壁打ちで確定した合意（対象は当面 nicorank2019 のみ・正本は GitHub Release・asset 名固定化・検出は NAS の `version.json`・エージェント生成＋人間は配置のみ・分離 updater が一式置換・第一段は任意適用）と、別セッションへの申し送り（updater 方式・版数刻印・確認タイミング・配置先・テスト計画・release.md 更新）を47.1で実装する。

### Decisions

- **確認本体は `Util` の `AppUpdateChecker` に置き UI に依存させない**：`BaselineDownloader`・`WeeklyGapChecker` と同層にし、fetch／時計／TEMP配置の差し替え口を持たせて単体テストから直接呼べる。表示の判断は呼び出し側（起動時の非同期確認・メンテタブの手動ボタン・更新ダイアログ）に委ねる。SQLite を使わないため lib/ 欠け時でも起動直後に動く。
- **参照先は `SYSTEM/URL_APPUPDATE` の任意要素にする**：なければ既定 URL を使う。既存 `nicorank.xml` に要素がなくても従来通り読めるようにし、配布場所を変えたい場合だけ書けば済むようにするためである（#36 の `URL_BASELINE` と同一の考え方）。
- **版数比較は数値 `version` に一本化し、自前正規化する**：`System.Version` は未指定成分を -1（未定義）として扱い、`version.json` の `2026.10.03` が Assembly `2026.10.3.0` より小さい誤判定になる。自前 `TryNormalizeVersion` で欠落成分を 0 扱いにし、両者を同じ物差しで比べる。タグ文字列の大小比較は将来の命名変更で壊れるため使わない。
- **間引きは最終確認JST日単位・記録は `%TEMP%` の別ファイルにする**：厳密な24時間差ではなくJST日比較で単純化する（#38 と同一の JST 寄せ）。`nicorank.xml` に書かないのは、`GetXMLString` の設定スナップショット（`LastResultInfo`）に混ざるためである（#39 で問題視した混入と同型）。DB に書かないのは、DB不在時（#36）に読めず DBオープン前の確認順序と矛盾するためである。削除・クリア時は確認し直すだけの fail-safe であり、永続化の強さは要らない。
- **同一版の再通知抑制は間引きで実現する**：通知後に最終確認日が当日になるため同日の再起動では取得自体を行わない。翌日は再通知する（1日1回まで）。通知済み版の記録は監査と将来の必須化に残す。
- **updater は専用 exe・最小依存・zip 同梱にする**：ps1／バッチでは実行ポリシー・MOTW・誤改変の懸念が残り、本体終了後の待機・置換リトライ制御も弱い。`nicorankLib` を参照せず Framework 同梱（`System.Web.Extensions`・`System.IO.Compression`）のみで単一 exe とし、更新対象の版ずれの影響を受けない。Costura・SQLite は持たない。指示はタスクファイル（URL・ハッシュ・サイズ全部入り）で渡し、updater 側に組み立てロジックを持たせない。
- **置換前退避・検証は #36／#45 と同型にし、失敗時は自動復元する**：`size`・`sha256` 照合後に `backup/<yyyyMMdd_HHmmss>/` へ旧版（exe・config・`lib/` 一式）を退避してから上書きし、部分展開の失敗時は退避先から自動復元して新旧混成を残さない（部分欠けの構造的防止という目的に直結するため）。復元も失敗した場合のみ退避先からの手動復元を案内する。再起動の成否も見て、失敗を成功と誤認しない。ZipSlip 対策として配置先外への展開は拒否する。updater 自身の置換は見送る（実行中の自分は置換できないため。別Issueで対応）。
- **起動時確認は非同期・集計実行中の適用はしない**：`frmMain_Load` で投げっぱなしにし、UI をブロックしない。集計との同時実行は `SetVacuumRunning` と同一の抑止に含める。確認不能時は旧版のまま黙って動かす（DB不在時の #36 自動取得で解消できる正常系を止めないため）。
- **必須化は今回入れない**：互換断絶版の必須ダイアログは画面分岐と判定を複雑にし、月曜直前の事故源になる。47.1は任意適用のみとし、必須フラグは将来Issueに分離する。

---

## SP集計の仮集計（Issue #54）

### Context

- SP集計の動画IDリストは外部のニコランWebから手動ダウンロードして用意している。SPは半期・年間に1回程度の実行のため、そのたびに外部サイトへ行く手順が残っている。
- ニコランWebのSP対象は「週刊ニコラン・月刊ニコランのTOP300までにランクインした全ての動画」であり、週刊分は本システムの `NicoranHistory.db` の `LastResult` から機械的に再現できる。月刊分だけが本システムに無い。
- 集計は `Task.Run` の別スレッドで動くため、その中からWinFormsのコントロールを読むとスレッド違反になる（`frmMainSyukei` に既存の注記がある）。

### Decisions

- **抽出部は `SPKariMovieListProvider` に分離する**：Factory にSQLを直書きするとテスト不能になり、`SPAnalyze` にDB依存を持たせると「ファイル読み」と「DB読み」の二重責務になる。`SpMovieInfoFallback` と同じ `ISQLiteCtrl` 注入可のヘルパーにして、インメモリDBで条件を検証できるようにする。注入接続は閉じず、自前生成分だけ閉じる（既存の所有権の流儀）。
- **週刊TOP300を既定にし、定数で変えられるようにする**：ニコランWebの定義はTOP300。月刊DBが無いため月刊分は週刊で代用する近似であり、取りこぼしが問題になったら `DefaultRankLimit` を広げられる。UIには出さない（頻繁に変える値ではないため）。
- **基準日は基準日DBの集計日（`BaseTime`）を使い、`集計日 >= 基準日` とする**：SPの集計期間は基準日DBから始まるため、それより前の週だけを見ても無駄になる。基準日直後の週刊は基準日より前の期間を含むが、候補が増える方向にしか働かない。実際のポイントはスナップショット差分（基準日DB→集計日DB）で決まるので、期間前にしか活動のない動画は上位に来ない。**入りすぎは無害、漏れが有害**という性質から広い側に倒す。
- **`LastResult.集計日` は整数で比較する**：列はINTEGERアフィニティであり、日付を文字列で渡すと比較が崩れ得る。`DateConvert.Time2String` でyyyyMMddにしたうえで `long` パラメータにする（`SpMovieInfoFallback`・`DbOptimizer` の既存の流儀と同一）。
- **0件・DB異常は中断する**：空のまま出力すると空の結果ファイルができ、誤って公開しかねない。既存の `CreateAnalyzer` が `Open` 失敗時に Reader を破棄して false を返す流儀に揃え、仮集計の失敗経路でも開いた Reader を破棄する。
- **`DISTINCT` ＋ `ORDER BY ID`**：最終順位はポイントのソートで決まるため順序は順位に影響しないが、入力順を決定的にして再現性とテストの安定を保つ（タグ検索の `OrderBy(ID, Ordinal)` と同思想）。
- **前回結果CSVは仮集計で任意にする**：タグ検索と同じ扱い。空欄なら `LastRankCsvReader` を追加せず、前回順位なしで集計する。黙って前回順位なしになると結果の意味が変わって見えるため、ログで明示する。通常のSPは従来どおり Reader を追加し、挙動を変えない。
- **チェック状態はUIスレッドで退避する**：既存SPは `GetModeFactory` からコントロールを直接読むレガシー実装だが、新機能でその形を増やさない。タグ検索の `_tagExecuteContext` と同型の `SPExecuteContext` をボタン押下時に作り、集計スレッドは退避値だけを見る。ついでに既存SPのパス読みも退避側へ寄せる。
- **近似であることをログと仕様に明記する**：抽出件数・基準日・参照した週刊結果の最新集計日・「ニコランWebと結果が異なる場合がある」を `StatusLog` に出す。最新集計日を出すのは、最新週の週刊集計が未了だとその週の新着が候補に入らず、どこまでの結果を使ったか分からないと差分の説明ができないためである。

---

## サムネイル直接ダウンロードの方針（Issue #56・2026-11）

### Context

- 既存の `queue.irv` / `queue_UserIcon.irv` は Irvine 等の外部ツール前提で、利用者は集計後に別途DL操作をする必要がある。
- 将来はアプリ内で完結させたいが、既存の外部ツール運用をすぐには壊せないため、今回は既存出力を残したまま直接DL機能を追加する。
- 外部仕様の実測値は `docs/knowledge/thumbnail.md` に集約した。

### Decisions

- **高画質URLの取得は視聴ページHTMLの `server-response` を使い、`v3_guest` は採用しない**：`v3_guest` は `nicosid` Cookie が必要で、Cookieなし＋ランダムな `actionTrackId` だと406になる。Cookie取得と対Bot仕様への依存を増やす割に、ED枠は最大200件程度でHTML取得（約49KB/件）でも十分間に合うため。
- **既定は `.L` 360x270、高画質オプションON時だけ `ogp` 1280x720 を試す**：通常のED表示には360x270で足り、1280x720は任意機能とする。`ogp` が取れない場合は `player` 960x540 → `.L` → base の順に落とす。
- **`ThumbnailURL` は変更せず、高画質URLも `Ranking` に持たせない（DL時に都度解決する）**：`Ranking` は `ResultJsonRankDB` が全量を `JsonConvert.SerializeObject` しており、`[JsonObject(OptIn)]` ではないため public フィールドを足すと配布物 `result_DB登録用(UTF8).json` に列が増える。さらに `ogp`/`player` の `key` は恒久保証がなく、集計時に保持するとDL時点で期限切れになり得る。`ThumbnailURL` 自体は `/video_deleted` 判定・DB・既存 `.irv` の互換に使われているので一切変更しない。
- **`.L` を付ける前に base へ正規化する**：`ThumbnailURL` は取得元によって中身が違う。週刊は公式JSONの `largeUrl`（既に `.L`）で、SP・タグは getthumbinfo の base である。無条件に付けると `...L.L` になるため、`.L`/`.M` を剥がしてから候補を組み立てる。
- **ファイル名は `ImageFileNaming` に純粋関数として切り出し、既存クラスは `return` の委譲だけにする**：名前規則が2箇所に分かれて将来ずれるのを防ぐ。`ResultImagegetBase.Execute` の出力処理には触れない。ただし `queue_UserIcon.irv` は `UserInfo.Num` の範囲（上位＋カテゴリ1位）に絞る。以前は全件出力で、実データでは6,414動画・3,100ユーザーになり、`UserInfo.Num=1000` の設定意図と合わなかった。`queue.irv`（動画側）は変更しない。
- **保存先ダイアログは `IFileOpenDialog` + `FOS_PICKFOLDERS` を使う**：`FolderBrowserDialog` の古いツリー表示は目的のフォルダまで階層をたどる必要があり使いにくい。`OpenFileDialog` のダミーファイル方式は見た目は新しいが「ファイルを開く」操作をさせるため意味がずれる。Ookii 等の外部パッケージは依存を増やす。Windows 標準の COM ダイアログなら追加依存なしでエクスプローラーと同じ操作感になり、初期フォルダも指定できる。COM 呼び出しに失敗した環境では従来の `FolderBrowserDialog` にフォールバックし、画像DL自体を止めない。
- **週刊のキー付き `ThumbnailURL` はそのまま使う**：週刊ランキングの `ThumbnailURL` には `img.cdn.nimg.jp/.../r640x360l?key=...` のようなキー付きURLが混ざる（実測: 221件中2件）。キーはパスとサイズに署名されており、`.L` を足すと400、クエリを落とすと取得できない。キー付きURLを最優先でそのまま使い、**403/429/5xxでも**動画IDから通常CDNの `.L`/base を組み立てて1回フォールバックする。あわせて400は「この候補が無効」として次の候補へ進める（404と同じ扱い）。
- **失敗は件数だけでなく理由と次の行動を出す**：利用者が「何が落ちたか」「再実行すべきか」を判断できないと、同じ設定で闇雲に再実行するしかない。失敗の種類を列挙（404/403/429/5xx/通信/保存）で持ち、ダイアログには失敗ファイル名・理由・対処を、保存先には `download_errors_*.txt` を残す。再実行時は既存スキップで成功済みを再取得しない、という最短手順を明示する。
- **中断はトークン＋HttpWebRequest.Abort で行う**：順次処理の区切りでトークンを見るだけだと、実行中の通信が最大30秒残る。`CancellationToken` を `IHttpDownloader` まで渡し、`Abort()` で待ち時間を短くする。中断時もそれまでの件数を表示する。
- **一覧（`NrmOutput`）とCSV（`ResultCsv`）のユーザーアイコン名も同じ `ImageFileNaming` に寄せる**：後工程は一覧・CSVが指すファイル名で画像をリンクするため、直接DLの保存名と1文字でも違うと画像が出ない。旧 `NrmOutput` は UserID が3文字未満だと `NoImage.jpg` を返していたが、同じユーザーでも出力ごとに名前が変わる原因になるため廃止し、`{UserID}.jpg` に統一した。稀な短いIDでは従来と出力が変わるが、リンク一致を優先する。
- **UserInfo/Icon取得数の変更は直接DLへ即時反映する**：`Config.UserNum` は集計時だけでなく、画像DLの対象件数と直接DLのフィルタにも使う。`tbUserInfoNum` の `TextChanged` で `Config.UserNum` を更新し、予定件数ラベルとDLボタンの状態を再計算する。再集計なしで「1000→500」などの変更を試せる。`queue_UserIcon.irv` は集計時の出力なので、変更後に `.irv` も更新する場合は再集計が必要（直接DLだけが即時反映）。
- **画像DLのUIは `frmMain.Designer.cs` に置き、`frmMain` を宣言する partial の扱いを1つに正規化する**：ユーザーがレイアウトを Designer で編集できる必要があるため、コントロールは Designer に配置する。`frmMainImageDownload.cs` には `<DependentUpon>frmMain.cs</DependentUpon>` を付け、Visual Studio が保存時に `<SubType>Form</SubType>` を復帰させることは許容する（実測。`frmMainSyukei.cs` も同様）。`DependentUpon` によって `frmMain.cs` の入れ子になり、Designer の入口が `frmMain.cs` であることを優先する。加えて、外部（AI）が Designer ファイルを書き換えたときは VS が自動で読み直さないことがあるため、作業前にデザイナータブを閉じ、実装後にソリューションを開き直す運用を前提にする。
- **ダウンロードは順次＋0.2秒間隔にする**：ニコ動への負荷を抑えつつ、数百件を数分で終えるため。ED枠200件なら約40秒、ユーザーアイコン最大1000件なら約3分20秒。並列化はしない。
- **403/429はリトライせずスキップし、404はフォールバックする**：レート制限中に再試行を重ねると悪化するため。404は「そのサイズが無い」だけなので次の候補を試す。
- **高画質ONで視聴ページ取得が403/429でも `.L` で保存を続ける**：高画質は任意機能であり、レート制限を理由に通常画質の保存まで落とす必要はないため。画像本体が403/429ならその画像は見送る。
- **中間モードは両ボタンを無効にする**：中間は `UserInfoReader` を通さず `UserImageURL` が空のため、ユーザーアイコンDLは0件になる。押しても意味がないので案内を出す。

---

## 中間集計の次日行を nvapi 直接取得で先取りする（Issue #58・2026-12）

### Context

- 中間集計は外部サーバー（NAS の `nicorank_oldlog` が定期取得した `old-ranking/daily/` の JSON）から日別ランキングを取り、`SabunReader` で前日 `LogOfficial` との差分を取る。oldlog の定期取得を待つため当日分の鮮度が上がらなかった。
- 検証（2026-12-19・Temp プローブ）で、cookie なしでも全カテゴリ（r18 除く 201 カテゴリ・45,137 ID・823 リクエスト・約24 秒・失敗 0 件）を取得できることを実測した。当日 JSON との比較では直接取得の方が累積値が新しく、顔触れも数時間で大きく入れ替わる。cookie なしでは r18（6 カテゴリ・約 1,831 ID）だけ欠ける。
- 試作の確認結果とユーザー間の相談を受け、リアルタイム集計は常時必要な場面が少ないため画面のチェックボックスで ON/OFF できるようにし、既定は OFF（従来どおり）とした。あわせて試作で見つかった「先取り用の疑似行を `Dailylog` の翌日日付に書くため、当日行を毎回再取得する必要がある」副作用を解消した。

### Decisions

- **リアルタイム集計は画面チェックボックスで ON/OFF（既定 OFF）**：集計方法グループの `chkTyukanRealtime` で切り替え、中間モード選択時のみ有効にする。既定を OFF にすることで、通常の集計では API 負荷・cookie 依存・処理時間の増加を避ける。設定は `nicorank.xml` に保存せず起動ごとに OFF から始める（リアルタイムが必要な場面が稀なため、常時設定として残す必要がない）。状態は `btnAnalyze_Click` で UI スレッドが退避し、`ModeFactoryTyukan.SetUseRealtime` → `TyukanAnalyze` のコンストラクタへ渡す（集計スレッドからコントロールを読まない）。
- **次日行だけ直接取得し、過去日と `LogOfficial` 更新は従来 JSON 経路のまま**：中間集計の鮮度を上げる狙いは、末尾の実日の 2:00 以降（実行時点まで）の窓に集まるため、変更範囲を `TyukanAnalyze` の先取り処理に閉じる。`LogOfficial` の基準日を変えると差分の窓全体が変わるため、直接取得は次日行の入力だけに留める。
- **`NvApiDailyReader` を `nicorankLib/Analyze/Input/Json` に置く（oldlog と重複を許容する）**：`nicorank_oldlog` は net8.0、`nicorankLib` は net48 で、net8 の `NicoRankiApi` を直接参照できない。URL 組み立て・POCO・カテゴリ構築・変換を同型で再実装する。将来 netstandard2.0 共通ライブラリへ抽出するのは別 Issue。
- **oldlog に `daily/today` を毎時更新させて重複をなくす案は今回は見送り**：oldlog の daily は同じ `term=24h` で JSON 形式も 2019 側の入力と揃うため重複解消の候補だったが、毎時更新は 1 回約 823 リクエストの 24 倍の API 負荷、部分取得を公開しない完全性の担保、書き込み途中を読ませない原子的公開、更新時刻と古さ判定の設計が必要になる。リアルタイム集計が既定 OFF で利用頻度が低い現状では割に合わないため、直接取得を残す。将来リアルタイム利用が増えた場合に再検討する。
- **1 カテゴリでも失敗したら先取り分全体を失敗にする**：oldlog は生産側なので部分取得を保存して消費者に判断を委ねられるが、中間集計は完全なデータを消費して期間合計を作る側であり、欠けたカテゴリを黙って混ぜるとランキングが壊れる。部分取得は oldlog だけに留め、直接取得は失敗したら先取りを諦めて実日分のみで集計する（従来 JSON へのフォールバックは廃止。Issue #58 で改訂）。
- **トレンドタグ失敗は警告のみ続行**：ジャンル本体は鮮度優先で採用し、タグ別ランキングだけ欠ける可能性を受容する（oldlog と同型）。欠けても集計全体は止めない。
- **先取り差分は `Dailylog` に書かずメモリ上で合算する**：当初は末尾実日の次日（例: 12/20）として `Dailylog` に登録し、集計後に削除していた。しかし疑似行が翌日の実日と日付衝突するため、当日行を毎回 `JsonReaderDaily` で取り直して置き換える必要があり、確定済みの当日行を毎回再計算する副作用があった。`Dailylog` には実日だけを入れ、先取り差分（`SabunReader` 適用後）を実日集計結果へ ID 単位でメモリ合算することで、疑似行の削除処理・日付衝突・スキーマ変更をなくし、当日行も過去日と同じく既存行を使い回せる（従来動作）ようにした。旧試作版が残した疑似行のうち未来日付のものは中間集計開始時に自動削除し、当日・過去日の残骸は値で判別できないため pitfalls 項目32の手順（`Dailylog.db` の削除）で対応する。
- **cookie は任意化**：`cookie.txt` があれば `user_session` を付与して r18 まで取得し、なければ cookie なしで取得する（r18 は欠ける）。`meta.status=400`（セッション切れ）は即時リトライせず失敗とし、セッション切れの可能性を `StatusLog` に出す。400 を非 200 と一律に扱うと cookie 切れが静かに隠れて r18 の鮮度だけ失われるため区別する。
- **テスト容易性のため `FetchJson` を `protected virtual` にする**：`JsonReaderBase.TryDownloadText` と同型で、スタブ差し替えにより HTTP なしで変換・カテゴリ構築・失敗判定を検証する。

---

## oldlog の更新有無による日付フォールバックとエラーログ保証（Issue #59・2026-12）

### Context

- 2026-12-21(月) 00:25 に中間集計を実行すると、まだ oldlog に無い当日 12/21 のデイリー JSON を取りに行って 404 で失敗し、さらにその失敗経路が `ErrLog.Write` を呼んでいなかったため「エラーログを確認してください」と表示されるのに `nicorankerr.log` が作られなかった。
- 旧 `JsonReaderBase.CheckAnalyzeTime` は「当日 0:59 まで不可、1:00 以降は可」と時刻で公開済みを推測していた。もともと 1:00 判定だったのは昔 0:00〜1:00 に週間更新が行われていたためで、更新時刻が後ろへ遅れた結果ずれた。2:00 固定へ変えても、さらに遅れれば同じ問題が再発する（問題を先送りするだけ）。
- 同じ時刻前提が、画面の集計日・先週基準日選択（`frmMain.SetEnableAnalyzeDay`）、`JsonReaderWeekly` / `JsonReaderMonthly` の日付調整、`RankingHistory.checkNeedUpdateOfficialRankingDB`、週刊抜けチェックの `today` にも波及していた。

### Decisions

- **更新有無は `file_name_list.json` の HTTP 結果で判定し、時刻の閾値を持たない**：`OldlogAvailabilityChecker` を新設し、200 で正しい JSON 配列（`[]` のデータなしマーカーを含む）を Available、404 を NotPublished、通信エラー・429・壊れた JSON を Failed とする。404 は「まだ更新されていない」正常系、Failed は確認不能として区別する。`CheckAnalyzeTime` と時刻に依存するループは撤去した。固定時刻を別の値に変える案を採らない理由は、公開時刻の遅れが今回の原因であり、固定値では再発するためである。
- **フォールバックは1段だけ・二重404は止める**：未公開の当日・当月曜は前日・前週へ1段戻す。前日・前週も 404 の場合は、ニコ動の長期メンテナンスなら oldlog が `200 []` を置く仕様であることから oldlog 側の異常と判断し、さらに遡らず失敗にして `ErrLog` に日付・URL・状態を記録する。何日も遡ると欠けを隠してしまうためである。通信エラー等は未公開ではないのでフォールバックしない。
- **中間集計は当日404だけを実効対象日から除く**：`TyukanAnalyze.calcDailyRank` は成功・当日未更新スキップ・失敗の3区分を返す。当日行が `Dailylog` に無く当日 404 のときは `Dailylog` に何も書かず、`StatusLog` に案内を出してスキップし、前日までで続行する。スキップした日は `targetDateList` から除くため、リアルタイム集計 ON の先取り日は通常「末尾の実効実日 + 1日」になり、従来の先取り処理がそのまま機能する。実効日が0日になった場合（対象日が未公開の当日のみ等）は、ON ならスキップした当日を先取り日として `NvApiDailyReader` 直接取得を試し、成功すれば先取り差分だけで成功、先取りも失敗なら失敗にする。実日がある場合の先取り失敗は従来どおり実日のみで続行する。OFF の0日・過去日・前日分の失敗は失敗にする。
- **失敗理由を画面とログで分かるようにする**：当日404スキップ時に `JsonReaderBase.LastFailureDetail`（URL・状態）を保持し、実効0日の失敗詳細には未更新日・URL/状態・先週基準日・対象期間・対処方法（前の月曜へ変更／公開後に再実行、OFF なら ON の案内）を含める。`TyukanAnalyze.LastFailureDetail` は `RankingAnalyze` が `ErrLog` に書くだけでなく、`RankingAnalyze.LastFailureDetail` → `ModeFactoryBase.LastFailureDetail` 経由で `frmMainSyukei.AnalyzeAsync` に渡し、UI スレッドへ退避して `ExecuteAnalyzeAsync` のダイアログに表示する。固定文の「エラーログを確認してください」だけでは原因が分からず、ログの「対象がありません」だけでも日付範囲や対処が追えなかったためである。詳細が取れない失敗は従来の固定文にフォールバックする。
- **入力失敗のログを `RankingAnalyze` で保証する**：`InputBase.LastFailureDetail` を追加し、`JsonReaderBase` が URL と `TxtDownloadStatus` 等を設定する。`RankingAnalyze` は入力・前処理・後処理の false 経路で段階と詳細を `ErrLog.Write` してから false を返し、catch も記録後に false を返す（旧実装は catch 後に true を返していた）。一方、中間集計の日次入力と先取り入力は失敗を呼び出し側が判定・案内するため、`suppressInputFailureLog` で入力失敗時のログとエラー表示を抑止する。当日404のスキップや先取り失敗をエラー扱いにしないためである。
- **週間の対象日は実ファイルで解決する**：`OldlogDateResolver` の純粋関数で、候補月曜が 404 なら前週へ1段フォールバックする。画面は週間モード選択時と集計押下時に非同期で確認し、自動選択中は更新後に当月曜へ追従、手動選択した過去月曜は尊重する。手動選択した月曜が未公開で前週へフォールバックした場合は自動選択へ戻し、公開後の次回確認で当月曜へ追従させる（手動選択とフォールバック上書きが混ざって公開後も戻れなくなるのを防ぐため）。フォールバック時はモード選択時も `StatusLog` に理由を出す。確認不能時はモード選択時はログのみ、集計押下時はダイアログで中断する。旧1:00判定の代わりに時刻で判断しないため、画面を開いたまま更新をまたいでも押下時に当月曜へ切り替わる。集計押下時の確認・抜けチェックの await 中は `SetVacuumRunning(true)` と `tabPageOut.Enabled=false` で実行系ボタン・画像DL・タブ切替を止め、確認待ちの間に最適化やモード変更が並行しないようにする。
- **先週基準日は曜日と日付だけで正規化する**：中間集計の既定はカレンダー上の今日より厳密に前の直近月曜。ピッカーは日付のみで正規化し、`DateTime.Now` と日付のみ `DateTime.Today` の比較混在をなくした。自動選択の基準日は対象月曜の前週に連動し、手動指定は対象日より前へ正規化する。
- **公式DB更新・週刊抜けチェックも時刻依存を外す**：`RankingHistory.checkNeedUpdateOfficialRankingDB` の時刻打ち切りを撤去し、カレンダー上の今日までを対象にして当日404は既存の defer で次回再取得する。週刊抜けチェックは公開確認済みの対象月曜を `today` として渡し、未公開の当日週を期待週に含めない。
- **SP・タグ検索・Snapshot・DB最適化は変更しない**：oldlog の更新時刻に依存しないため、日付の意味をずらさない。
- **テスト容易性のため日付・取得状態を差し替え可能にする**：`OldlogAvailabilityChecker.TryDownloadText`、`TyukanAnalyze.GetCalendarToday`、`OldlogDateResolver` の純粋関数、`InputBase.LastFailureDetail` により、月曜未明の404や二重404を HTTP なしで決定的に検証する。実機での月曜切り替わり確認は 2026-12-28 の 02:00 前後に行い、それまでは feature ブランチで保持してマージしない。

