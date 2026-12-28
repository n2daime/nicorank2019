# 実装ノウハウ・再発防止（pitfalls.md）

過去に発生した問題とその対策の記録。**同じ失敗を繰り返さないために**、実装・修正時に必ず確認する。

---

## SQLite 関連

### 1. 巨大トランザクションで btreeInitPage() returns error code 11（SQLITE_CORRUPT）

- **症状**: スナップショット API から数十万件を登録する際、`btreeInitPage() returns error code 11`（SQLITE_CORRUPT）が断続発生し、DB が破損して以後の読み書きが不可能になる
- **原因**: 単一の巨大トランザクションにより WAL ファイルが肥大化し、ディスク I/O やページ管理の限界を超える
- **対策（実装済み）**:
  - 5000件ごとのバッチコミット（`SnapShotDB.RegistDB`）
  - `INSERT OR IGNORE` 化（重複 ID スキップ）
  - SQLiteCtrl で WAL モード + PRAGMA（synchronous=NORMAL / temp_store=MEMORY / cache_size=-8000）
  - パラメータの事前生成・再利用
- **詳細**: `db.md` を参照

### 2. WAL モードの副作用

- `.db-wal` / `.db-shm` ファイルが別途作成される（通常は自動管理）
- 不要になった場合は `PRAGMA wal_checkpoint(TRUNCATE)` で手動整理可能
- バッチコミットの途中でクラッシュした場合、未コミット分（最大5000件未満）は失われるが、`LogSnapshot*.db` は日次作成されるため再実行で復元可能

### 3. PRAGMA 設定のグレースフルフォールバック

- PRAGMA 設定（WAL 等）に失敗しても接続自体は開いているため、**例外を握りつぶして継続する**（`SQLiteCtrl.Open()`）。呼び出し側でログを出す
- PRAGMA 設定の失敗で接続を閉じてしまうと、エラー処理が複雑化するため

### 4. 接続文字列の Pooling

- プーリングは**環境によって問題を起こすことがある**ため無効化（`Pooling=False`）

### 4b. Microsoft.Data.Sqlite 移行時の非互換

- `new SQLiteCommand(connection)` → `connection.CreateCommand()`（単引数コンストラクタが存在しない）
- `SQLiteConnection.CreateFile(path)` → `System.IO.File.Create(path).Dispose()`（同等の静的メソッドが存在しない）
- `SQLiteParameter` の型指定は `System.Data.DbType` ではなく `SqliteType`（`String`→`Text`、`Int64`→`Integer`）
- `Connection.BeginTransaction()` の戻り値は `DbTransaction` のため `SqliteCommand.Transaction` への代入時に `(SqliteTransaction)` キャストが必要
- 接続文字列は `SQLiteConnectionStringBuilder` ではなく `Data Source="<path>";Pooling=False;Default Timeout=30` の文字列連結で構築
- ライブラリ本体は `Microsoft.Data.Sqlite.Core` の `lib/netstandard2.0/Microsoft.Data.Sqlite.dll` に存在（`Microsoft.Data.Sqlite` パッケージは空のメタパッケージ）
- `packages.config` 形式では `packages.config` への列挙だけでは `CopyLocal` されず、`csproj` への `Reference` 追加が必須（`SQLitePCLRaw.core` / `batteries_v2` / `provider.dynamic_cdecl` の 3件を `HintPath` + `Private=True` で追加。`Version`/`PublicKeyToken` は `AssemblyName.GetAssemblyName` の実値と一致させる。例: `batteries_v2` は `8226ea5df37bcae9`、`provider.dynamic_cdecl` は `b68184102cba0b3b`）
- `e_sqlite3.dll` ネイティブは `runtimes/win-{x64,x86,arm}/native/e_sqlite3.dll` を `Content` + `CopyToOutputDirectory` と `buildTransitive/net461/SQLitePCLRaw.lib.e_sqlite3.targets` の明示 Import で `bin/runtimes` にコピー（`SQLitePCLRaw.lib.e_sqlite3` は `build/` がなく `buildTransitive` のみのため `packages.config` では自動 Import されない。両方併用で確実にコピー）

### 4c. `lib` サブフォルダ集約と `Costura` 埋め込み除外（2026-08 大規模トラブル）

- **背景**: `System.Data.SQLite 1.0.118` → `Microsoft.Data.Sqlite 10.0.11` / `SQLitePCLRaw 2.1.12` 移行時に `bin` 直下の `Dll` 散乱を避けるため `lib` サブフォルダに集約。`SQLitePCLRaw.batteries_v2` は自 `Assembly.Location` を基準に `runtimes/{rid}/native/e_sqlite3.dll` を `NativeLibrary.TryLoad` するため、埋め込むと `Location=""` になり必ず `e_sqlite3 not found` となる。
- **対策**:
  - 5 DLL (`Microsoft.Data.Sqlite.dll` / `SQLitePCLRaw.core.dll` / `batteries_v2.dll` / `provider.dynamic_cdecl.dll` / `provider.e_sqlite3.dll`(3.xのみ)) と `runtimes/win-{x64,x86,arm,arm64}/native/e_sqlite3.dll` を **同一親 `lib` 配下** に配置。`lib` と `lib\runtimes` が別親だと `batteries_v2` の `Location` 基準探索が失敗する。
  - `csproj` の `Reference` は `Private=False` ではなく `FodyWeavers.xml` の `<Costura ExcludeAssemblies="SQLitePCLRaw.core|SQLitePCLRaw.batteries_v2|SQLitePCLRaw.provider.dynamic_cdecl|SQLitePCLRaw.provider.e_sqlite3|Microsoft.Data.Sqlite" />` と `AfterResolveReferences` ターゲットの `EmbeddedResource` 除外で二重に埋め込み抑止。`Private=False` だけでは `ProjectReference` 経由で `ReferenceCopyLocalPaths` に残り `Costura` が再埋め込みするため。
  - 実行 `EXE` 側にも同じ `None/Content` を冗長配置（`ProjectReference` の `None` は `transitive` で流れない場合がある）。`probing privatePath="lib"` を `App.config` に加え、`Program.cs` の `AssemblyResolve` で `lib\*.dll` へのフォールバックを実装。
  - `FodyWeavers.xml` は `DisableCleanup="true"` を併用し `Costura` の `cleanup` が `lib` の物理 `Dll` を削除しないようにする。

### 4d. `SQLitePCLRaw.lib.e_sqlite3` の `AnyCPU` 禁止と `Prefer32Bit`（2026-08）

- `3.53.3` は `build/net471/SQLitePCLRaw.lib.e_sqlite3.props` で `Platform==AnyCPU && RuntimeIdentifier==""` の場合に `error : This package does not support Any CPU builds` を出す。`net48` の `AnyCPU` ビルドが必ず失敗する。
- **対策**: `csproj` 末尾に空ターゲット `<Target Name="CheckForAnyCPU" />` を後勝ち定義して上書き無効化。`x64` 必須/`ARM` 任意のため `AnyCPU` でも手動で `lib\runtimes` を配置して動的ロードで対応する。
- `AnyCPU` で `Prefer32Bit` 未指定は `64bit` 起動だが、VS テンプレート既定は `true` のため `32bit` で起動し `win-x86` を探す。`x64` 必須化のため `nicorank2019.csproj:19` の `Debug|AnyCPU` に `<Prefer32Bit>false</Prefer32Bit>` を明示し `64bit` 起動で `win-x64` を使用。`win-x86` は削除せず `win-x64/x86/arm` の3種を同梱して互換性を維持（`x86` 不要だが `32bit` フォールバック用）。

### 4e. `System.ValueTuple` / `bindingRedirect` の落とし穴（2026-08）

- `System.Memory 4.6.3` 等は `System.ValueTuple 4.0.2.0` に依存するが、`.NET 4.8` の `GAC` は `4.0.0.0`、`System.ValueTuple 4.6.2` のパッケージは `4.0.5.0`。`nuget` 更新で `System.ValueTuple` の参照が `GAC` の `<Reference Include="System.ValueTuple" />` のまま `CopyLocal=false` になると `bin` に `System.ValueTuple.dll` が出力されず `FileNotFoundException: System.ValueTuple 4.0.2.0` となる。
- **対策**:
  - `nicorankLib.csproj:233` を `HintPath` 付き `System.ValueTuple 4.0.5.0` (`..\packages\System.ValueTuple.4.6.2\lib\net47\System.ValueTuple.dll`) に変更し `CopyLocal` 化。
  - `None` で `System.ValueTuple.dll` を `CopyToOutputDirectory` で `bin` 直下に手動配置。`PostBuildEvent` の `del System.*` は `System.ValueTuple` を除外（現在は `del System.*` 自体を廃止し `System.Buffers/Memory` 等のみ個別削除）。
  - `App.config` の `bindingRedirect` は `SQLitePCLRaw.core 2.1.12.3116` と `System.ValueTuple 4.0.5.0` を単一 `assemblyBinding` 内に集約し `probing` と分離。`AutoGenerateBindingRedirects=true` のままでは二重 `assemblyBinding` が生成され後者が無視されるため `csproj:14` で `false` にし手動管理。
  - EXE 側 `App.config` の redirect は `nicorankLib/app.config` と整合させること。食い違うと `MSB3276` になる（#25 で `System.Memory` が EXE 側 `4.0.1.2`・Lib 側 `4.0.5.0` に乖離して発覚。詳細ログの「マップし直してください」が正解バージョンを示す）。

### 4g. net8プロジェクトからnicorankLibのSQLiteを使う場合のDLL不足（2026-09・Issue #40）
- **症状**: `nicorank_oldlog`（net8.0）で `new SQLiteCtrl()` しただけで `TypeInitializationException` → 内側 `FileNotFoundException: SQLitePCLRaw.batteries_v2`。`SaveApiXmlCache`（週刊の動画情報キャッシュ保存）で発覚
- **原因**: `nicorankLib` は packages.config 形式のため、SQLiteのDLL（`Microsoft.Data.Sqlite` / `SQLitePCLRaw.*` / `runtimes/` ネイティブ）が参照元のSDK-styleプロジェクトに出力されない。oldlogは今回初めてSQLiteを使ったため今まで見えなかった
- **対策（実証済み・`nicorank_SnapShot.Cli` と同一方式）**:
  - 参照側csprojに `<PackageReference Include="Microsoft.Data.Sqlite" Version="10.0.11" />` を直接追加する。バージョンはnicorankLibと同一の10.0.11（SQLitePCLRaw 2.1.12系）に統一する（3.xは競合・AnyCPU禁止のため不可。4f参照）
  - 参照側にCosturaがある場合は `FodyWeavers.xml` の `ExcludeAssemblies` にSQLite5件（`SQLitePCLRaw.core|batteries_v2|provider.dynamic_cdecl|provider.e_sqlite3|Microsoft.Data.Sqlite`）を追加する。埋め込むと `batteries_v2.Location` が空になりネイティブ探索に必ず失敗する（4c参照）
  - 確認: 出力直下に `SQLitePCLRaw.batteries_v2.dll` 等がファイルとして存在し、`runtimes/win-x64/native/e_sqlite3.dll`（win-x86も）があること

### 4h. oldlog配置時の新旧DLL混在とJIT解決失敗のtry透過（2026-09・Issue #40）

- **症状**: NAS側で `MissingMethodException: set_ThreadMaxOverride` が `SaveApiXmlCache` から上がり、DB登録前に終了する。メソッド内のtry/catchでは捕まらない
- **原因**: 配置ミス。`nicorank_oldlog.dll` だけ新版に替え、`nicorankLib.dll` が旧版のままだった。新旧不整合の検出方法は例外名（`MissingMethodException`＝呼ぶ側と呼ばれる側の版ずれ、`FileNotFoundException`＝欠落）で切り分ける
- **対策**: Release出力一式（exe/dll・`nicorankLib.dll`・SQLite群・`runtimes/`・runtimeconfig・config.json・cookie.txt）をまとめて配置する。単品配置はしない
- **注意**: メンバー解決の失敗は実行前のJIT解決時点で起きるため、メソッド内のtry/catchを透過して呼び出し元へ飛ぶ。最善努力（best-effort）扱いにしたい処理でも配置不整合だけは防げない

### 4f. `packages.config` と `buildTransitive` の不一致（2026-08）

- `SQLitePCLRaw.lib.e_sqlite3 2.1.12` は `build/` がなく `buildTransitive/net461` のみ。`packages.config` 形式では自動 `Import` されないため `csproj` で `Import Project="..\packages\...\buildTransitive\net461\..."` を明示。`EnsureNuGetPackageBuildImports` の `Exists` チェックも `buildTransitive\net461` に合わせる。存在しない `build\net471\*.props` をチェックすると `MSB3030` で必ず失敗する。
- `nuget` 更新で `Microsoft.Data.Sqlite 10.0.11` ( `net48` 依存は `2.1.12` ) に対して `3.0.5/3.53.3` を手動で入れると `UnitTest` の `PackageReference` と競合し `MSB3277` で `2.1.12` が優先されて `Batteries_V2.Init() → 3.0.5` の `FileLoadException` となる。`net48` では `2.1.12` に統一すること。

---

## ニコニコ API 関連

### 5. 連続アクセスによる 403 エラー

- **症状**: 大量の動画情報取得（getthumbinfo 等）で連続アクセスすると 403（AccessDenied）になり、XML を取得できない
- **対策（実装済み・NicoApi）**: 取得失敗時に `ManualResetEventSlim` で**全スレッドを一時停止**し、指数バックオフ（`1.5^retry × 1000ms`、最大100回）で再試行 → 成功したら再開
  - 各スレッド冒頭に `Sleep(rnd.Next(50,200))` のジッターを付与して同時アクセスを分散
- **TxtDownLoad（InternetUtil）**: 最大20回リトライ。`ContentType == "application/xml"` の ProtocolError（403 相当）は**即断念**（再試行しない）。404 は呼び出し側が `retryOnNotFound: false` を指定した場合だけ即断念する（過去ランキングJSON用。既定は従来どおりリトライ）。HTTP 429 は `TooManyRequests` として区別し、`Retry-After`（秒数・HTTP-date）を優先、無ければ5秒起点の指数バックオフ（上限60秒）で最大5回試行する（Issue #57）。それ以外は `2^retry×100ms`（上限30秒）の指数バックオフ + ランダム遅延。応答ヘッダー待ちのタイムアウトは既定100秒（従来どおり）で、過去ランキングJSONだけ `timeoutMs` で5秒を指定する（以前は `NicoranWebClient` が定義だけで未使用だった。Issue #53）

### 6. ニコ動の仕様変更への追従

- 過去に発生した仕様変更と対応（コミット履歴より）:
  - **RSS 廃止**（2025-04）: RSS 取得を廃止し、ニコ動 API 経由でランキングを取得するよう変更。取得元は設定ファイルで切替可能（`URL_JSON_TARGET`）
  - **FQDN 変更**（2024-03）: snapshot API のエンドポイント URL を変更
  - **サイバー攻撃対策**（2024-06）: 公式過去ログ提供停止 → 互換サイトを自前運用（個人 NAS 上。URL は公開しない）
  - **24/08/14 の更新**（2024-08）: 中間ランキングの集計対象が正しく産出されない不具合を修正
  - ニコ動側の仕様変更はコミット履歴に情報が残っている。仕様変更を疑ったら `git log` を確認する

### 7. スナップショット取得の 1000 再生足切り（自前の運用判断）

- **1年超のデータは累積 1000 再生未満を除外**（`flgLimit1000` で URL 切替）。ニコ動側の仕様ではなく v20240806 での自前判断（由来は項目 21）
- **5万件を超える期間は 1日ずつ狭めて再取得**（自主規制）
- レスポンスの `":null"` を `":0"` に置換してからデシリアライズ（null 対策）

### 7b. サムネイル高画質URLの key と `.L` の年代制限（2026-11・Issue #56）

- `player` / `ogp` / `short` の `key` はパスとサイズに署名されている。`a960x540l` を `a1280x720l` に変える、`r405x720l` を `r720x1280l` に変える、といったサイズだけの差し替えは400になる。必要なサイズのURLを視聴ページから取り直すこと。
- `getthumbinfo` のURLに `.L` を付けると360x270になるが、2015年より前の動画では404になる（2010年の動画で確認）。古い動画は `.L` 失敗時にbase（130x100）へフォールバックする。高画質の `player` / `ogp` は古い動画でも取得できることが多い。
- **週刊の `ThumbnailURL` 自体がキー付きのことがある**（`img.cdn.nimg.jp/.../r640x360l?key=...`）。このURLに `.L` を付けると400、`key` を落とすと取得できない。キー付きURLはそのまま使い、失敗時だけ動画IDから通常CDNのURLを組み立てる（Issue #56）。
- 視聴ページHTMLはCookie不要で `server-response` を返す。`v3_guest` は `nicosid` Cookieが無いと406になるため、サムネイル取得の土台にしない。
- 詳細は `thumbnail.md` を参照。

### 7c. `Ranking` に public メンバーを足すと配布JSONに列が増える（2026-11・Issue #56）

- `ResultJsonRankDB` は `JsonConvert.SerializeObject(rankingList)` で `result_DB登録用(UTF8).json` を全量出力する。`Ranking` は `[JsonObject(MemberSerialization.OptIn)]` ではないため、public フィールド／プロパティを追加すると**そのまま列が増える**。
- 高画質サムネイルURLのように「表示のためだけに持ちたい値」は `Ranking` に足さず、必要なときにローカルで解決する。今回（Issue #56）はDL時に視聴ページから都度取得する方式にした。
- `ThumbnailURL` の中身は取得元で違う。週刊は公式JSONの `largeUrl`（既に `.L`）、SP・タグは getthumbinfo の base。`.L` を付ける前に必ず base へ正規化する（`...L.L` 防止）。
- 同じ理由で `IsShort` のような計算プロパティも安易に足さない。ショート判定は `short` フィールドの有無で足りる（`thumbnail.md` §3.2）。
- ユーザーアイコンのファイル名は `ImageFileNaming.GetUserIconFileName` に一本化する。`NrmOutput` / `ResultCsv` / 直接DL / `queue_UserIcon.irv` が同じ名前を返さないと、一覧・CSVと実ファイルがリンクしない。`NoImage.jpg` のような出力先ごとの別名を復活させない（Issue #56）。
- ユーザーアイコンの取得対象は `ImageDownloader.IsUserIconTarget` に集約する（上位 `UserInfo.Num` 位＋カテゴリ1位。0は全件）。`ResultImagegetUserIcon` / 直接DL / UI件数の3箇所で条件を複製しない（Issue #56）。
- `UserInfo.Num=0` は全件だが、集計時の `UserInfoReader` も全件取得になるため、数千〜数万件のAPIリクエストになる。アイコンだけ全件にしたい意図で0を入れない（Issue #56）。

---

## テスト関連

### 8. old-style csproj + .NET 10 SDK で StackOverflow

- **症状**: MSTest 3.5.2 の testhost 起動時に StackOverflow が発生
- **原因**: old-style csproj（packages.config + Reference）と .NET 10 SDK の組み合わせ問題
- **対策（実装済み）**: SDK-style csproj に変換。**UnitTest.csproj は SDK-style を維持すること**（詳細: `testing.md`）

### 9. Config テストの nicorank.xml 依存

- `Config.GetInstance().Initilize()` がカレントディレクトリの `nicorank.xml` を読むため、テストでは出力直下にフィクスチャをコピーする
- `TestConfigBuilder` で非公開フィールドを差し替える方式もある

### 10. TextUtil.ReadCsv の戻り値仕様

- ファイル不在時、戻り値は `false` で out 引数は**空の List**（null ではない）
- テストアサートは `Assert.IsNotNull(rankingList)` + `Assert.AreEqual(0, rankingList.Count)`

---

## 運用・その他

### 11. 週刊ランキングの差分の平等性

- 公式データは取得件数に制限があり、半年/1年の差分で「片方の情報がない」ことがある
- 差分計算できた動画とできなかった動画を同じ数字としてランキング計算するのは結果の平等性に問題がある
- 過去は人間が差分情報を手入力していたが、**スナップショット DB で自動化**した（SP 集計）

### 12. 公式チャンネル動画（so）の再公開問題

- so 動画は非公開→再公開で**投稿日時が更新される**（更新条件は不明）
- 本ツールの DB は 2019 年以前の情報を持たないため、以前は nicochart.jp の TSV で過去数字を補完していた
- nicochart.jp が利用できなくなったため補完機能を廃止（#23・2026-08）。代替として、過去ログに差分が取れない so 動画は **ID 番号で判定**する: so40000000 未満は新着偽造（再公開）として集計対象外、so40000000 以上は新着として扱う
- so ID の数字部分は一般動画（sm 等）と共通の採番とみなしている。ID の割り当てルールが変わった場合は閾値を見直す
- 事実（2019-06〜2026-09-07時点）: LogOfficial の起点は 2019 年 6 月で、その頃の so は 3400 万台。以降も予約公開の多い so は同日投稿でも ID 幅が 200 万超に広がり、当時は ID 足切りが誤検知多発で使えず、2007 年〜蓄積のニコチャート TSV に依存した。2026-09-07 時点で so は 4600 万台まで進行（7 年で +1000 万超）、4000 万台の割当ては 2022 年頃
- 判断（2026-08-31 #23）: TSV 遮断を機に自前蓄積＋マージンで脱却可能と判断し ID 判定に切替え。3900 万・4100 万台でも成立するが切りの良さで 4000 万を選択。2024-06 攻撃で予約は全取消のため長期予約の逆転リスクは考慮外とし、誤判定は基本ない想定
- 運用（聞き取り 2026-09-07・#33）: 閾値は上げる予定なし（LogOfficial に 2019 年 6 月以前のデータがない、という前提は時間が経っても変わらないため）。ID 割当ルール自体が変わった場合のみ見直す
- 事実（2019〜2026-09-07時点）: so 再公開は投稿日のみ更新・再生/コメント/マイリス/いいねは引き継がれる。最初に発覚した事例は見るタイツ 1 話（当時 2019/5/18→2019/7/xx に更新、現時点では元の投稿日に訂正済み）。ID は基本シーケンスだが、予約公開（投稿時に ID 割当て・公開日は未来日のため ID 順と日時順が逆転する）があり、so 再公開も予約公開と同じ仕組み（初回 ID のまま投稿日だけ更新）で起きる。審査非公開の ID は再利用されず欠番になる。キリ番祭りはユーザー動画（sm/ss）の話
- 実測（2026-09-07調査・読取り専用）: so 全約 1000 万行走査で同一 ID 間隔 365 日超のギャップ持ち約 5.6 万件（so 全体約 28 万件の約 20％）、イベント累計約 7 万件、直近 1 年再浮上約 2.2 万件（日平均約 60 件）、最大約 2600 日。厳密な発火条件（基準日より新しい投稿日＋再生 1000 超）での絞り込み前母数という留保付き
- 判断（#23・2026-08／聞き取り 2026-09-07・#33）: 更新条件は不明のまま追わない（ニコ動側の場当たり対応のため）。非公開の公式動画が無料再公開されると万単位の再生が付くことは珍しくなく、上位に紛れ込むと週刊ランキングの信頼に関わるため、差分が取れずポイント・各種数値が異常になるリスク回避を優先して除外する。毎回の遭遇頻度は #23 の除外対応済みのため不明だが、母数規模から無視不可

### 13. ビルド・環境の注意

- `nicorankLib` の Costura.Fody は削除しない（単一 EXE 化のため）
- nicorank_oldlog は net8.0 から net48 ライブラリを参照するハイブリッド構成
- 設定ファイル（`config.json` / `cookie.txt`）はリポジトリに含めない（手動配置）

### 14. gh コマンドが見つからない（PATH 未反映）

- **症状**: opencode の bash ツールから `gh` を実行すると「認識されない」エラー
- **原因**: `gh.exe` は `C:\Program Files\GitHub CLI\gh.exe` にあり、Machine/User PATH にも登録済みだが、**opencode デスクトップアプリが起動時点の古い環境変数を保持**しており、そのプロセスツリー全体（bash ツール含む）に PATH が反映されていない
- **対処**: opencode アプリを**再起動**すればレジストリの PATH が反映される（gh の再インストール・PATH 再設定は不要）
- **注意**: opencode のシェルは PowerShell プロファイルを読まないため、プロファイルへの PATH 追記は無効
- **代替**: 再起動前はフルパス `& "C:\Program Files\GitHub CLI\gh.exe"` で実行可能

### 15. 将来対応時の再発防止（Issue #20 関連）

- **背景**: `SQLite` 移行後に残る将来タスクは `NuGet.config` 移行 / `EF6` 関連セクション削除（`entityFramework` 自体は保持、`SQLite.EF6 provider` 行のみ） / `.NET Core/.NET 5+` 移行（未決定） / `DB` ファイルパス変更・新機能追加。いずれも本件と同様に `packages.config` / `csproj` / `App.config` / `FodyWeavers.xml` を横断するため同じ落とし穴に再遭遇しやすい。
- **NuGet.config 移行時**: `packages.config` → `PackageReference` に変える際は `csproj` の `Reference` + `HintPath` + `Private` / `EnsureNuGetPackageBuildImports` / `Import` / `FodyWeavers.xml` / `App.config` の `bindingRedirect` / `lib` の `None/Content` を **同時** に更新すること。片方だけ更新すると `MSB3030`（`HintPath` の `packages\*.dll` が見つからない）や `MSB3277`（`System.*` の二重バージョン）で即失敗する。移行後は `AutoGenerateBindingRedirects` の二重 `assemblyBinding` に注意（`4e` 参照）。
- **EF6 削除時**: `App.config` / `nicorankLib/app.config` の `<entityFramework>` / `<DbProviderFactories>` から `SQLite.EF6` のみ削除し、`System.Data.SQLite.EF6` の `Reference` も同時に削除。`System.Data.SQLite` 本体が残っていると `Costura` が再び `e_sqlite3` を `runtimes` 直下にコピーしようとして `lib` 集約と競合する。
- **.NET Core 移行時**: `Costura.Fody` は `net8.0` では不要（単一ファイル発行は `PublishSingleFile`）。`SQLitePCLRaw` の `AnyCPU` 禁止は `3.53` 以降で顕在化するため `CheckForAnyCPU` 空ターゲットや `RuntimeIdentifier` の扱いを再確認。`Microsoft.Data.Sqlite` の `net48` 依存は `2.1.12` だが `net8.0` では `3.0.5/3.53.3` のため `TargetFramework` ごとに `Condition` 分岐が必要。`System.ValueTuple` は `net8.0` では `Inbox` のため `HintPath` 追加は不要。
- **DB パス変更時**: `DB.cs` の定数と `PostBuildEvent` の `xcopy` 元を同時更新。`lib` 集約と同様に `Probing` や `AssemblyResolve` の対象パスが変わるため `SQLiteCtrl` の診断メッセージ（`batteries_v2.dll の場所`）も更新すること。
- **接続文字列の見送り**: `SQLiteCtrl.Open()` の接続文字列は `SqliteConnectionStringBuilder` 未使用の生連結のため `;` を含むパスは不可。現行 `DB.cs` のパスに `;` は含まれずリスク低のため今回は見送り。`DB` パス変更時に `SqliteConnectionStringBuilder` 化を検討すること。

### 16. 配布 zip 展開時の MOTW でリモートゾーン DLL のロードが失敗する（Issue #26・2026-09）

- **症状**: GitHub Release から DL した zip をエクスプローラで展開した環境で、起動時に `'nicorankLib.Util.SQLiteCtrl' のタイプ初期化子が例外をスローしました` が発生。配布 lib の DLL は正常環境とバイト一致しており、開発 PC でも再現する
- **原因**: エクスプローラで zip を展開すると中の全ファイルに Zone.Identifier（MOTW, ZoneId=3）が付く。.NET Framework 4 系は `loadFromRemoteSources` 未設定のアプリでリモートゾーンのマネージ DLL のロードを `FileLoadException` で拒否するため、`lib` フォルダの `SQLitePCLRaw.core.dll` 等がロードできず `Batteries_V2.Init()` が失敗する。ネイティブの `e_sqlite3.dll` は `LoadLibrary` のため MOTW の影響を受けない
- **対策（実装済み）**: `nicorank2019` / `nicorank_SnapShot` の `App.config` に `<loadFromRemoteSources enabled="true" />` を追加
- **エンドユーザー向け即時回避策**: `Get-ChildItem "<展開先>\lib" -Recurse -File | Unblock-File` または各 DLL のプロパティ「許可する」
- **切り分けの教訓**: 差分が MOTW・ACL・隠し属性などメタデータだけの場合、ファイルのバイト比較では検出できない。`Get-Item -Stream Zone.Identifier` で ADS を確認する。エラー詳細は `nicorankerr.log` に例外チェーン込みで記録されるため、ユーザー報告時はそちらを取得する

### 17. ライブラリ移行時のランタイム挙動差分チェックリスト（Issue #22・2026-09）

- **背景**: #20 移行ではビルド成功・単体テスト全件 PASS 後に実行時テストでのみ同一コマンド再利用問題が発覚した。API 互換だけでなくランタイム挙動差分を検証する。
- **チェック項目（移行・更新時に全件確認）**:
  - 同一 `SqliteCommand` の使い回し箇所を `CreateCommand()` 単位で列挙し、`CommandText` 差し替え前とループ内 `AddWithValue` 前に `Parameters.Clear()` があるか確認する。`Microsoft.Data.Sqlite` では重複追加が `InvalidOperationException`（重複バインド）になる
  - `CommandText` 差し替えでもパラメータ名が同一で追加し直さない連続実行（`ResultHistory` の SELECT→DELETE 等）は `Clear` 不要のため対象外とする。機械的に `Clear` を足さず用途で判断する
  - `ALTER TABLE` と `INSERT` を同一トランザクションで行う箇所（`TyukanAnalyze.calcDailyRank` / `ResultHistory.Execute` 型）では、失敗時のロールバックで `ALTER` も巻き戻る連鎖を想定する。回帰テストは成功系（列存在確認→`ALTER`→`INSERT`→コミット）のみ再現し、ロールバック→再実行の検証は残課題とする。再実行時の列存在確認（`PRAGMA table_info`／`PRAGMA_TABLE_INFO`）と後続処理の列参照は移行時に目視確認する
  - 単体テストは操作パターン単位だけでなく、実際の呼び出しシーケンス（差し替え・ループ・トランザクション境界）を再現する。再利用シナリオの回帰テストは `UnitTest/nicorankLib/Util/UnitTestDbCommandReuse.cs` に集約する
  - 大量登録は `db.md` のバッチ設計（バッチコミット + `INSERT OR IGNORE` + パラメータ再利用）を維持し、ループ内 `Add` ではなく `Value` 更新または毎回 `Clear` のいずれかに統一する

### 18. 2026-09-04より前のスナップショットDBは全期間1000再生以上のみ（Issue #30切り分け・2026-09）

- **症状**: タグ検索のヒット件数（例：900件）に対して集計対象が大幅に少ない（例：90件）。`SELECT COUNT(*) FROM Ranking WHERE 再生数 < 1000;` が0件
- **原因**: 2024-08-30〜2026-09-04の取得コード不具合で `flgLimit1000` を無視し常時1000制限URLを使っていた（Issue #19で修正）。件数取得だけ無制限・実取得は1000制限のため、エラーなく低再生動画が欠落する。直近1年も例外ではない
- **対策**: 現行コードでDBを作り直す。目安は上記クエリが0件でないこと（正常DBでは低再生行が大量にある）。2026-09-04より前のDBは総合・SP集計には支障ないがタグ検索には不十分
- **件数不一致の切り分け順**: 1. 1000再生フィルタ（1年超の古動画は仕様で1000以上のみ）2. DBの鮮度（作成日より後の投稿は未収録）3. DB作成の中断（前回比でファイルサイズが著しく小さい場合は再取得）

### 19. 集計スレッド（Task.Run内）からUIコントロールに触らない（Issue #30・2026-09）

- **症状**: `ランキング計算` 押下で「有効ではないスレッド間の操作: コントロールが作成されたスレッド以外のスレッドからコントロール 'tabPageOut' がアクセスされました」
- **原因**: `AnalyzeAsync` が別スレッドで `GetModeFactory()` を呼び、タグ分岐が `tabPageOut.SelectedTab` 等に直接触っていた。週間/SP経路は例外にならないプロパティだけ触っていたため顕在化しなかった
- **対策**: 実行ボタン押下時（UIスレッド）に検索条件・DBパスを専用クラス（`TagExecuteContext`）に退避し、集計スレッド側は退避値のみ使う。`GetModeFactory()` 内ではコントロール参照禁止（週刊/SPの `DateTimePicker.Value` 参照も本則違反のため将来の改修対象）

### 20. 週間差分の7日窓の根拠（SabunReader）

- 事実（2019〜2024-06-15）: 本来は窓を入れたくなかったが、2019年以前のデータがなく完璧な差分補完はできない問題の一つ。週ごとに出入りする動画が多く差分なしがノイズになるため編集部と協議し、「先週の差分なし」で諦めると足切りが多かったことから区切りよく先々週月曜（＝7日）までを窓にした。7に厳密な数字的根拠の記憶なし。`b3a8567`でメンテ日を日数に数えない方式に変更。きっかけは2024-06攻撃・長期メンテ（従来はニコ動のメンテナンスは数時間〜半日で影響考慮不要だった）。先々週丸ごとメンテなら同じ問題になるためメンテ分を除外した
- 判断（2024-06-15／聞き取り2026-09-07・#33）: メンテ日はランキング取得不可＝差分基準になりえないため、日数に数えると窓が実質狭まるので除外する。窓外でも投稿日が窓内なら差分なしで採用・窓より前なら対象外とするのは、古い動画の再浮上より新着動画を優先するため。基準を無計画に変えるのはリスク（#31の1年保持の根拠にもなっている）のため7は変える予定なし

### 21. 外部仕様の変化点と自前運用（#33）

- 公式タグ（〜2026-09-07時点）: 更新停止の明確な日付はなく徐々に頻度減→時代で変わらないタグが固定化（2019-06-12は当時放送アニメ等、2026-09-07は不変系タグ等）。流行していても人気タグが空の動画が増えたため#27（タグロック補完）で対応
- 1000再生制限（2024-08-06・v20240806）: ニコ動側仕様ではなくこちら側の運用判断。取得2000万件超で32bitビルドがメモリオーバーしたため、累計1000未満除外＋定期DB書込でメモリ解放し処理時間・DBサイズを削減（1年区切りの導入時期は記録なし）。[v20240806](https://github.com/n2daime/nicorank2019/releases/tag/v20240806)
- 過去ログ→自前スナップショット（2024-06攻撃→2024-08-06切替・v20240805）: 公式過去ログ廃止（[公式表明2024-08-02](https://x.com/nico_nico_talk/status/1819281180384284975)）→RSS提供→RSSは順位のみ毎時更新・再生数等は取得時点値のため集計タイミングに依存→自前取得に切替え（[Issue #6](https://github.com/n2daime/nicorank2019/issues/6#issuecomment-2266347042)・[v20240805](https://github.com/n2daime/nicorank2019/releases/tag/v20240805)）。運用は自宅NAS＋バックアップWinPCの多重＋他2名宅でも集計し停電欠損を回避。NAS以外・ローカル参照もXML設定で可。URLは公開しない

### 22. JObject.Parse 既定の日付自動パースでオフセットが落ちる（Issue #38・2026-09）

- **症状**: `{"last_modified":"2026-09-20T07:08:34+09:00"}` を `JObject.Parse` して `obj["last_modified"].Type == JTokenType.String` で判定すると不一致になり、単体テスト8件が全滅（すべて確認不能扱い）
- **原因**: `JObject.Parse` の既定（`DateParseHandling.DateTime`）ではISO日時文字列が `Date` トークンに自動変換され、文字列比較の前提が崩れる。`ToString()` した値では `+09:00` のオフセット情報も落ちる
- **対策**: `JsonTextReader` で `DateParseHandling.None` を指定して `JObject.Load` し、文字列のまま `DateTimeOffset.TryParse` に回す（オフセット保持）。`SnapShotJson` の `Settings`（`DateParseHandling.None`）と同型の対処
- **教訓**: JSON内の日時を「文字列として」扱いたい場合はパース設定を明示する。`try { JObject.Parse } catch` の握りつぶしは原因特定を遅らせるため、失敗時はテストで検出できる形（3値返却等）にしておく

### 23. 朝の測定・調査と本取得タスクの競合（Issue #38・2026-09）
- **症状**: 調査用の5分ポーリングで A（version取得）・B（件数取得）が同時失敗し次枠で復帰する枠が散発した（9/21に4枠）
- **原因**: 同日朝のスナップショット本取得（06:37〜08:11・100件ページング4並列の大量リクエスト）と時間帯が重なった。宛先ホストが同一（snapshot.search.nicovideo.jp）のため巻き添えで失敗したと判断する（うち3枠が実行時間帯と一致。残り1枠は別の一過性）
- **対策**: 朝の測定・調査で失敗枠が出たら、まず本取得タスクの実行時間帯と突き合わせる。API異常やスクリプト不具合と誤診しない
- **補足**: 本実装（#38）は `InternetUtil` の20回リトライ＋確認不能時の継続設計のため、この程度の一過性は吸収される

### 24. ErrLog.Write の並列呼び出し時の排他不足（既知・Issue #43レビューで指摘）

- **症状（潜在）**: `RankApi2Json` は最大4並列で取得し、API障害時に複数スレッドから同時に `ErrLog.Write` が走り得る。`Write` 内の「WriteOpen→ヘッダ書込→IsWrite=true→本文→Flush」が一連でロックされておらず、ヘッダ重複やストリーム競合の余地がある
- **原因**: `TextUtil` の個別書き込みにはロックがあるが、`ErrLog.Write` 全体にはない。`NicoApi` の並列内 catch など従来からの同根箇所も同じ構造
- **対策（将来）**: `ErrLog.Write` 全体を `lock` で硬化する。影響範囲が広いため #43 では見送り、別タスクで対応する

### 25. WinForms Designer が「基本クラス 'System.…' を読み込めませんでした」になる（Issue #56・2026-11）

- **症状**: `frmMain.cs` をデザイナーで開くと「デザイナーの読み込み前に以下のエラーを解決する必要があります」「基本クラス 'System.…' を読み込めませんでした」となり、デザイン面が表示されない。ビルド自体は成功する。
- **確認した事実**: ビルド済み `nicorank2019.exe` をリフレクションで読み込み、`nicorank2019.frm.frmMain` の `BaseType` を調べると `System.Windows.Forms.Form` に正しく解決できた。つまり生成物の型階層は壊れていない。`MSBuild.exe`（Visual Studio 同梱）でのソリューションビルドも成功した。
- **原因の見立て**: コードの型エラーではなく、Visual Studio のデザイン時ビルド／Designer ファイルの解釈側。Designer ファイルへコントロールを追記した直後に再現し、そのファイルを元に戻すと開けるようになった。加えて、外部（AI）が Designer ファイルを書き換えても VS が自動で読み直さないことがあり、開いたままのデザイナーと実ファイルがずれるとこのエラーになり得る。
- **対策（Issue #56）**: レイアウトを Designer で編集できるよう、コントロールは `frmMain.Designer.cs` に配置する。`frmMainImageDownload.cs` には `<DependentUpon>frmMain.cs</DependentUpon>` を付け、Visual Studio が保存時に `<SubType>Form</SubType>` を復帰させることは許容する（実測。`frmMainSyukei.cs` も同様）。`DependentUpon` で `frmMain.cs` の入れ子になり、Designer の入口が `frmMain.cs` であることを優先する。新規 `.cs` は既存に合わせて **UTF-8 BOM + CRLF** にする。
- **運用（重要）**: 外部から Designer ファイルや csproj を変更する前に、VS のデザイナータブを閉じる。変更後は、VS が再読み込みを促さなくても**ソリューションを閉じて開き直し、リビルドしてから**デザイナーを開く。これを省くと、ファイルは正しくてもデザイナーだけが壊れたように見える。
- **切り分け手順（次回）**: ①コマンドラインで `MSBuild.exe` ビルドが通るか ②ビルド済み exe の `BaseType` が `System.Windows.Forms.Form` か ③VS を再起動／プロジェクトを再読み込みしても再現するか ④直前に `frmMain.Designer.cs` を編集していないか。①〜②が正常なら生成物ではなく IDE 側の問題として扱う。それでも再発する場合は、画像DL部分を UserControl に切り出し、`frmMain` の Designer には UserControl を1個置くだけにする案を次善とする。

### 26. docsの文字コード混在によるarchive.mdの文字化け（2026-10・約1万バイト）

- **症状**: `docs/tasks/archive.md` の既存部分に約1万バイトの不正UTF-8が混入し、日本語が `�E` 混じりで読めなくなった。新規追記部（2026-09-26以降の8件）はCP932単独、既存部（2026-09-23以前）はUTF-8とCP932の混合だった
- **原因**: `16d217c` までは正常なUTF-8だったが、`328a439` の22行追記がCP932で行われ不正が1046バイト発生した。続く `c395e38` でファイルをCP932と誤認して全体をCP932寄りに書き換えたため不正が5104バイトに拡大し、以降の追記で10859バイトまで増加した。背景としてLLMが符号化を混ぜたこと、`.editorconfig` がなく `.gitattributes` に符号化指定がなかったこと、PowerShell既定やエディタ既定でCP932追記が容易だったことがある
- **対策（実施済み）**: `docs/` をUTF-8（BOMなし）に統一する。作業ツリーはCRLF・リポジトリはLFとし、`.gitattributes` に `docs/**/*.md text eol=crlf working-tree-encoding=UTF-8` を明記した。ファイル書き換えは `edit` ツールまたは `[System.IO.File]::ReadAllBytes/WriteAllBytes` によるバイト操作で行い、PowerShell 5.1 の `Set-Content`・`Out-File`・`Add-Content` 既定（ANSI読み書き）を使わない（AGENTS.md §5の注意通り）
- **例外（`.ps1` はBOMあり）**: `tools/*.ps1` は `powershell -File`（5.1）で実行するため UTF-8 **BOMあり**で保存する。BOMなしだと5.1がANSIとして読み、日本語コメントの文字化けで構文エラーになる（`tools/make-version.ps1` で実証済み。Issue #47レビューで発覚）。`edit` ツールや `write` ツールはBOMなしで書くため、`.ps1` 新設・更新後は `[System.IO.File]` のバイト操作でBOM（`239,187,191`）を付ける。出力する `version.json`・`baseline.json` 自体はBOMなしのままにする（読む側はどちらでも読めるが差分比較のため）
- **検証方法**: バイト列でUTF-8として不正なバイト数を数え、0になることを確認する。不正がある場合は `16d217c` を正本として既存部を戻し、新規部はUTF-8厳密→失敗時はCP932で個別に復元する。今回は基準版24部＋新規11部（CP932が8件・UTF-8が3件）の分離復元で不正0・置換文字0・目視正常を確認した

### 27. OneDrive配下＋パス長260超えでbatteries_v2がFileNotFoundになる（2026-10・配置確定）

- **症状**: OneDrive上に一式を配置した環境で集計開始時に `'nicorankLib.Util.SQLiteCtrl' のタイプ初期化子が例外をスローしました` が発生。内側は `FileNotFoundException: SQLitePCLRaw.batteries_v2` で、`BaselineDownloader.EnsureCacheFiles()` の `EnsureApiXmlFile()`／`EnsureDailylogFile()` 経由の `new SQLiteCtrl()` で起きる。リリースZIPを新規展開した手元では再現しない
- **原因（確定）**: 実行パスの全長がWindowsのMAX_PATH（260文字）前後を超え、`lib\SQLitePCLRaw.batteries_v2.dll` が探せなくなっていた。本プログラムの問題ではなくWindows＋.NET Framework 4.8の仕様である。OneDrive配下は `C:\Users\...\OneDrive\...` と基点が長く、日本語の長いフォルダ名が加わると `lib\runtimes\win-x64\native\e_sqlite3.dll` までの requirement で上限を超えやすい。浅い階層（`Documents` 直下の `nicorank` フォルダ）への移動で解消したため確定した
- **対策（配置）**: `Documents` 直下や `C:\nicorank` などの浅い固定配置を推奨する。実務上はフォルダ＋ファイル名を256文字以内に収める。OneDriveに置くこと自体は可能だが、「空き容量を増やす」等のオンデマンド機能でファイルは存在するのに実体がないという矛盾した状態になることがあるため、「常にデバイスに保持」にして実体を置く
- **Defender除外（任意の補足・管理者権限が必要）**: Defenderの誤爆削除を避ける目的では、次を管理者PowerShellで登録する。対象exeが増えたため2行になった（`nicorankUpdater.exe` を含める）。実行時初回のSmartScreen警告（Defenderとは別物）を回避するものではないため、案内時は区別して書く
  ```powershell
  Add-MpPreference -ExclusionProcess "nicorank2019.exe"
  Add-MpPreference -ExclusionProcess "nicorankUpdater.exe"
  ```
- **切り分けの教訓**: `FileNotFoundException` は欠落、`FileLoadException` はブロック（MOTWの#16）と例外名で切り分ける。MOTW対策の `loadFromRemoteSources` 済みでも本件は起きる。疑ったら浅い階層への移動で試し、`lib` 直下と `lib\runtimes` のファイル一覧と実行パスの全長を確認する

### 28. ニコ動APIの503は「HTTP例外」と「本文 meta.status」の両方で起き、失敗が成功扱いになりやすい（Issue #51・2026-10）

- **症状**: `nicorank_oldlog` が、ニコ動 API が落ちている間も何も取得できずに「集計終了」＋ exit 0 で終わっていた。NAS は終了コードでメール通知するため欠損に気づけなかった
- **原因1（経路の断絶）**: `AsyncExecuteAnalyzeRank` の戻り値（term の成否）と `GetGenreInfoList` の戻り値が Program で捨てられており、`SaveOldRankingData` の `false`（データ0件）が最終結果に反映されなかった
- **原因2（503の形が2通り）**: `requestAPI` は `EnsureSuccessStatusCode()` の例外を握って `null` を返す（HTTP 503）。一方 nvapi は **HTTP 200＋本文 `meta.status=503`** でも返すことがあり、`GetTeibanRanking` はそれを `break` して `true` を返していた。`GetGenreRanking` も `getResult` を false にしていなかった。判定は必ず両方（HTTP と `meta.status`）で行う
- **原因3（無駄打ちと握りつぶし）**: ジャンル取得のリトライループに成功時の `break` がなく、成功しても4回取得していた。`SaveOldRankingData` は書き込み失敗を ErrLog に書くだけで true を返し、`RankApi2JsonDaily.Initilize` はトレンドタグ取得失敗を無視して true を返していた
- **対策**: `RetryPoller`（5分×最大1時間）で term 単位に再試行し、全 term 失敗時のみ exit 2。`meta.status` 非200は5メソッドすべてで false、成功時は即 break、書き込み失敗は false、トレンドタグ失敗は警告。詳細は specs.md「nicorank_oldlog の障害時リトライと終了コード」と design.md
- **教訓**: 取得系の `bool` を返すメソッドを足すときは「呼び出し元がその bool を見ているか」まで確認する。見ていなければ、失敗は静かに成功へ化ける

### 29. 過去ランキングの「データなし」は404ではなく空JSONで示す（Issue #53・2026-10）

- **症状**: oldlog がメンテナンスでデータを作れない日があると、nicorank2019 が存在しない `file_name_list.json` を20回リトライして約12分待ち、確認ダイアログで止まる。日付が登録されないので次回も同じことを繰り返す
- **原因**: 404 を「未提供」「Webサーバ設定ミス」「削除」と区別できないため、404 から自動でメンテ日を判定すると誤ってデータを永久に欠落させる危険がある。かといって毎回ダイアログを出すとバッチが止まる
- **対策（実装済み）**: oldlog が約1時間リトライしても全term失敗（exit 2）したときだけ、`old-ranking/{term}/{yyyy-MM-dd}/file_name_list.json` へ `[]` を置く（`OldRankingMarker`）。nicorank2019 は daily の `[]` だけをメンテ日として自動登録する。404 は `retryOnNotFound: false` で即断念し、当日ならスキップ・過去日ならダイアログにする
- **注意**: マーカーは `[]`（0バイト・空文字は不可）。既存データがあるフォルダは上書きしない。後からデータが公開された場合はマーカーを消し、`RankingDate` のメンテ行も手動で消す必要がある（自動再取得はしない）
- **教訓**: 「データが無い」を外部のHTTPステータスから推測せず、運用側の明示的なマーカーとして表現する。404 は原因が複数あり、自動判定の根拠にしない

### 30. Snapshot API v2の同時リクエスト制限（429）と並列取得（Issue #57・2026-12）

- **症状**: 2026/12/03 の仕様変更後、スナップショットの全期間取得が HTTP 429（`TOO_MANY_REQUESTS`）で失敗する、またはページ取得の無限ループでハングする可能性があった。タグ検索も4並列のため、429時に長時間リトライしたうえで失敗し得た
- **原因**:
  - `SnapShotAnalyze` と `TagRankAnalyze` が100件ページングを4並列で取得しており、同一IPの同時リクエスト数制限に違反していた
  - `InternetUtil` は429を汎用の通信失敗として扱い、`Retry-After` を見ずに指数バックオフしていた。`SnapShotAnalyze` のページ取得は `while(true)` で、失敗するたびに無期限に再試行していた
  - ページ取得の戻り値が `AnalyzeRank` に無視され、ページ失敗が成功扱いのままDBが完成し得た
  - `offset_end = offset + 100` を `offset <= offset_end` で回していたため、隣接タスクが境界ページを二重取得していた（`total=250` で 100 と 200 が二重、`total=1000` で全ページ二重＋`offset=1000` の空ページ）。リクエスト数が約1.7〜2倍になり、429を悪化させていた
- **対策（実装済み）**:
  - ページ取得を offset 昇順の直列ループに変更し、`TaskOffset` / `Parallel.ForEach` / `lock` を削除した
  - 重複の原因だった境界条件をなくし、`offset < totalCount` の単純ループにした
  - `TxtDownloadStatus.TooManyRequests` を追加し、HTTP 429 は `Retry-After` 優先・5秒起点の指数バックオフ（上限60秒）で最大5回試行する。HTTP 200 + `meta.status=429` は本文層で同じポリシーにより有界リトライする。`errorCode=TOO_MANY_REQUESTS` はログ・429注記の特定用で、リトライ判定は `meta.status` 非200で行う
  - 通信エラーは `InternetUtil` に任せ、呼び出し側で掛け算にしない。本文エラーは3回程度で打ち切り、最終失敗は `AnalyzeRank` から `false` を返して `SnapController` が中断する。部分DBは残すが「不完全」とログに明記する
  - 直列化で長時間化するため、100ページごとに進捗を `StatusLog` へ出す（1回の取得は5万件＝500ページ上限のため、5000ページでは一度も出力されない）
- **運用上の注意**: NASの本取得とWindows PCのタグ検索は別プロセス・別マシンだが、同じ公開IPを使うため429になり得る。コード側の直列化では防げないので、本取得中はタグ検索を同時実行しない（時間帯を分ける）
- **教訓**: 外部APIの利用制限は、HTTP層のリトライだけでなく、呼び出し側の並列度・リトライ回数・失敗伝播まで含めて設計する。取得系の `bool` を返すメソッドは呼び出し元が必ず見る。並列取得の境界条件は「最後のページを1回だけ取得するか」をテストで縛る

### 31. nvapi 直接取得の落とし穴（Issue #58・2026-12）

- **meta.status=400 を区別しないと cookie 切れが静かに隠れる**：`FetchJson` が非 200 を一律 null にすると、セッション切れでも一般の失敗と同じ扱いになり、原因が画面に出ないまま先取りが諦められる（r18 が欠けた状態で成功することもある）。400 は即時リトライしても回復しないため、`meta.status` を呼び出し側まで伝えて 400 は打ち切る。先取りは画面のチェックボックスが ON のときだけ実行され、400 を含む取得失敗時は先取りを諦めて実日分のみで集計する。
- **`term=24h` は日次でも元々 rolling 窓**：日次 JSON も `term=24h` で、差分の窓が 24h ぴったりでないのは既存性質。直接取得の変更点は取得時刻だけであり、窓補正は不要。
- **csproj への `Compile` 登録忘れ**：`nicorankLib.csproj` は old-style のため、新規 `.cs` は `<Compile Include>` 追加が必須（忘れると `CS0246`）。
- **cookie.txt は `user_session` の生値 1 行**：`CookieContainer` に `user_session` を入れ、Domain `.nicovideo.jp`・Path `/` で送る（フル Cookie 文字列ではない）。`DefaultRequestHeaders.Add("Cookie")` 方式だと net48 の `HttpClientHandler`（`UseCookies=true` 既定）が手動 Cookie ヘッダーをコンテナ内容で上書きし cookie が届かず r18 が欠ける。net8 の oldlog はヘッダー方式でも動くため、方式はランタイムごとに要確認。
- **`EnsureSuccessStatusCode` 前提**：`meta.status=400` の判定は HTTP 200＋本文 `meta.status` で返る前提。nvapi が HTTP 4xx を返すようになると 400 打ち切りが効かず無駄打ちになる（oldlog と同一構造）。

### 32. 試作版の先取り疑似行が Dailylog に残った場合（Issue #58・2026-12）

- **症状**: #58 の試作版（`1be1e29` 以前）は、末尾実日の次日付（例: 12/19 実行なら 12/20）で先取り行を `Dailylog` に登録し、集計後に削除していた。削除に失敗すると疑似行が残り、新方式（実日行は既存行を使い回す）では「確定済みの実データ」と誤認されて集計に取り込まれ続ける。当日・過去日に残った疑似行は値だけでは実データと区別できない。
- **対策**: `Dailylog` は再集計可能なキャッシュなので、試作版を実行した環境では一度 `DB/Dailylog.db` を削除するか、残存する日付の行（`DELETE FROM Dailylog WHERE 集計日 >= <試作実行日の翌日>`）を削除してから新しい版を実行する。新方式では中間集計の開始時に「今日より未来の日付」の `Dailylog` 行を自動削除する防御を入れているが、当日・過去日分は自動判定できないため案内で対応する。

### 33. 公開時刻を固定時刻で推測すると遅延で再発する（Issue #59・2026-12）

- **症状**: 月曜未明に中間集計を実行すると、まだ oldlog に無い当日のデイリー JSON を取りに行って 404 で失敗する。週間集計日・月間・公式 DB 更新・週刊抜けチェックも同じ時刻前提で誤判定する。エラー表示は `nicorankerr.log` を案内するのに、入力側が無言で false を返すためファイルが作られない。
- **原因**: 旧 `CheckAnalyzeTime` は「当日 0:59 まで不可、1:00 以降は可」と時刻で公開済みを推測していた。昔は 0:00〜1:00 に更新されていたが後ろへ遅れてずれた。2:00 等の固定値に変えても、さらに遅れれば同じ問題が再発するだけである。
- **対策**: 更新有無は `file_name_list.json` の HTTP 結果（200 の正しい JSON 配列＝更新済み、404＝未公開、その他＝確認不能）で判定し、未公開なら前日・前週へ1段だけフォールバックする。フォールバック先も 404 なら長期メンテナンス（oldlog が `200 []` を置く）ではなく oldlog 側の異常とみなし、それ以上遡らず失敗＋ログにする。時刻判定は撤去した。
- **エラーログ**: `RankingAnalyze` の失敗経路（入力・前処理・後処理・例外）で必ず `ErrLog.Write` してから false を返す。入力の詳細は `InputBase.LastFailureDetail` に載せる。ただし中間集計の日次入力・先取り入力は失敗を呼び出し側が正常系として案内するため `suppressInputFailureLog` で抑止する。
- **画面のエラー表示**: 失敗ダイアログを固定文「エラーログを確認してください」だけにすると、ログを見ても原因が分からない。`RankingAnalyze.LastFailureDetail` を `ModeFactoryBase` 経由で画面へ渡し、具体的内容（中間の実効0日なら先週基準日・対象期間・404のURL/状態・対処方法）を表示する。実効0日はリアルタイム集計ONなら未公開の当日を先取りして成功できるため、OFFの0日とONの先取り失敗だけを失敗にする。
- **教訓**: 外部データの公開状態を時刻で推測しない。実際の取得結果（404 等）を正とし、フォールバックは1段に制限して二重失敗は顕在化させる。「エラーログを確認してください」と表示する経路では、すべての false 分岐でログが書かれることを保証する。
