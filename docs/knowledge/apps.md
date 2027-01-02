# アプリケーション詳細（apps.md）

## nicorank2019（集計メイン UI）

**役割**: 週刊/中間/SP/タグ検索の4モードで集計し、各種ファイル・DB を出力する WinForms アプリ。

- 起動: 引数なし。UI モードのみ（コンソール切替なし）
- `Program.cs`: 埋め込み DLL（Costura.Fody）を `AppDomain.AssemblyResolve` で解決 → `StatusLog.SetLogWriter(new ConsolWriter())` → `Application.Run(new frmMain())`
- `frm/frmMain.cs`: メインフォーム。Load 時に `SelectMode()`。`btnAnalyze_Click` で `Config` に補正値を設定し `AnalyzeAsync()` を実行。Load では `tbUserInfoNum.TextChanged` をコード側で配線し、UserInfo/Icon取得数の変更を画像DLの予定件数・対象へ即時反映する（Issue #56）
- `frm/frmMainSyukei.cs`: `frmMain` の partial。モード選択（Weekly/Tyukan/SP）＋タグ検索タブ（TagRank）→ `GetModeFactory()` → 集計フロー実行。集計開始時は `BaselineDownloader` でベースライン不足の自動取得とキャッシュ確保を行ってから `RankingHistory.Open()` へ進む（Issue #36。既存環境の DB は置き換えない）。週刊モードの集計ボタン押下時は事前に `WeeklyGapChecker` で抜けを自動確認し、抜けがあれば続行／中止ダイアログを出す（Issue #45。確認不能時は集計を開始する）。ポイント計算パネルの表示・書戻し（`LoadPointCalcPanel`／`SavePointCalcPanel`）は `Config` 経由のため、OFFSET節別化（Issue #39）後もコード不変でモード別表示・保存になる
  - **週間の日付自動選択と更新確認（Issue #59）**: モード選択時と集計押下時に `OldlogDateResolver.ResolveWeeklyTarget` で `weekly/{月曜}/file_name_list.json` を確認し、404 なら前週の月曜へ1段フォールバックする（フォールバック時はモード選択時も `StatusLog` に理由を出す）。自動選択中は押下時にも再確認するため、画面を開いたまま月曜の更新をまたいでも当月曜へ切り替わる。手動で選んだ過去月曜は尊重し、その月曜が未公開で前週へ書き換わった場合は自動選択へ戻して公開後の追従を再開する。自動選択の先週基準日は対象月曜の前週に連動する。確認不能時はモード選択時はログのみ、集計押下時は `ErrLog`＋ダイアログで中断する。確認・抜けチェックの await 中は `SetVacuumRunning(true)` と `tabPageOut.Enabled=false` で実行系操作・タブ切替を止める。中間モードの先週基準日はカレンダー上の今日より前の直近月曜を既定にする。`SetEnableAnalyzeDay` は日付のみで正規化し、旧 `CheckAnalyzeTime` の時刻判定は使わない
  - 週刊抜けチェック（自動・手動とも）は公開確認済みの直近対象日を `today` に渡し、未公開の当日週を期待週に含めない（Issue #59）
  - `GetModeFactory` は集計スレッドから呼ばれる。SP の各パスと仮集計フラグは `btnAnalyze_Click` がUIスレッドで退避した `SPExecuteContext` だけを参照する（タグ検索の `_tagExecuteContext` と同型。Issue #54）。退避がない場合は誤った条件で集計するより null を返して中断する。中間リアルタイム集計の ON/OFF（`chkTyukanRealtime`）も `btnAnalyze_Click` がUIスレッドで退避した `_useTyukanRealtime` を `ModeFactoryTyukan.SetUseRealtime` へ渡す（既定 OFF、起動ごとにリセット、`nicorank.xml` には保存しない）。チェックボックスは `SelectMode` で中間モード選択時のみ有効にする。なおモード判定のラジオ（`rbWeekly.Checked` 等）と週刊・中間の集計日（`dtPAnalyzeDay`／`dtPLastweekDay`）は従来どおり `GetModeFactory` から直読しており、退避対象ではない（実行中はタブ無効化で操作を封じる）
  - 集計失敗時は `RankingAnalyze` が失敗段階と理由を `nicorankerr.log` に必ず記録する（Issue #59）。`RankingAnalyze.LastFailureDetail` を `ModeFactoryBase` 経由で画面へ渡し、集計エラーのダイアログには固定文だけでなく失敗理由を表示する（中間の実効0日なら先週基準日・対象期間・404のURL/状態・対処方法）。理由が取れない失敗は従来の固定文にフォールバックする。「集計成功」のログは `AnalyzeRank` 成功時のみ。失敗ダイアログの誤字「集計時時」は修正済み
- タグ検索タブの件数確認（`btnTagSearch_Click`／`btnAnalyzeTag_Click` 内の `CheckTagCountAsync`）では、v2最新値モード（`chkUseLiveCounter` ON）の件数取得成功後に `SnapShotVersionChecker` で version を取得し、`lblTagSnapshotTime` に `MM/DD 05:00 時点のスナップショットで集計` と出す（Issue #39）。日付は `last_modified` のJST日・時刻は05:00固定（反映完了時刻との混同防止）。OFF時・未確認時・条件変更時は非表示に戻す。確認不能時は件数確認自体を失敗扱いにして集計に進めない。取得は `await Task.Run` でUIブロックしない
- タグ検索タブの「2. 絞り込み」（`grpFilter`）3行目にNG動画リスト欄（`lblNgList`／`tbNgList`／`btnNgList`）を配置した（Issue #61）。`tbNgList` は1行1動画IDのテキスト/CSVのパスで、参照ボタンは `OpenFileDialogNicoran`（`*.txt;*.csv`）。空欄ならNGなし。指定パスが存在しない場合は `TryBuildTagSearchQuery` が入力エラーを返し、件数確認・集計の両方で弾く。`tbNgList.TextChanged` は他の絞り込み欄と同じ `TagCondition_Changed` に配線済み。読み込みは `NgMovieList`、除外は `TagRankAnalyze` 側
- タブ構成: 「集計」「タグ検索集計」「メンテナンス」「システム設定」の4タブ。ポイント計算パネル（`panel3`）は実体1つを集計・タグ検索の2タブ切替で付け替えて共有する（相対配置でAutoScaleずれ対策。Issue #30）。メンテナンスタブ（Issue #32・`tabPageMaint`）とシステム設定タブ（Issue #47・`tabPageSystem`）は集計モードと無関係のため `panel3` に触らず、モード切替も行わない。ログ欄も持たず、集計タブと同様にコンソール側へ出す運用。集計タブ下部には画像DLの `grpImageDownload`（Issue #56）を絶対座標で追加した（既存コントロールの座標は変えていない）
- **Designer の DPI 注意**: `frmMain.Designer.cs` は `AutoScaleDimensions` 120DPI 前提の座標で作られている。異なる DPI 環境の Visual Studio デザイナーで保存すると全コントロールが一括再スケールされて700行規模の差分になるため、保存後は意図したコントロール以外の差分が無いか確認し、あれば元レイアウトへ戻して必要なコントロールだけを最小差分で追加する
- メンテナンスタブの内訳: `grpVacuum`（DB最適化。対象4DBのチェック既定ON・実行前後2列サイズ欄・実行ボタン・状態＋進捗・注意文。中身実装は32.2）＋ `grpFutureApiXml`（長期キャッシュ再構築の場所予約。Issue #41着手時に埋める。操作部は無効化表示）＋ `grpGapCheck`（集計抜けチェック。Issue #45。`chkGapCheckOneYear` 1年オプション・`btnGapCheckExec` 手動チェック・`lblGapCheckStatus/Result` 状態＋結果・`btnBaselineRestore` ベースライン復旧・注意文。ログ欄なし）
- `frm/frmMainImageDownload.cs`: `frmMain` の partial。集計タブ下部の「画像ダウンロード」から、EDサムネイルとユーザーアイコンをアプリ内で直接保存する（Issue #56。既存 `queue.irv` は併用）。**UIは `frmMain.Designer.cs` の `grpImageDownload` として配置する**（レイアウトを Designer で編集できるようにするため）。イベント処理だけをこの partial に置く。保存先は押下時に Windows 標準のフォルダ選択ダイアログ（`Util/FolderPicker.cs`。`IFileOpenDialog` + `FOS_PICKFOLDERS`、失敗時は `FolderBrowserDialog` にフォールバック）で選び、直前に選んだフォルダをアプリ起動中だけ記憶する。集計後は「予定: EDサムネイル N件 / ユーザーアイコン M件」を表示し、ダイアログのタイトルにも予定件数を出す。実行中は「中断」ボタンで停止でき（`CancellationToken` + `HttpWebRequest.Abort`）、失敗時はファイル名・理由・対処をダイアログに出し、`download_errors_*.txt` を保存先へ書き出す。コントロール値はUIスレッドで退避して `Task.Run` に渡し、進捗は `Progress<T>` でUIスレッドへ戻して `StatusLog` に出す。実行中・集計中・最適化中はタブごと無効化する。中間モードは `UserImageURL` が空のため両ボタン無効
- `frm/frmMesseageDialog.cs`: `RunFunction` デリゲートを `BackgroundWorker` で実行するモーダルダイアログ。`StatusLog` の出力先を TextBox に差し替え（`TextBoxWriter` は `BeginInvoke` でUIスレッドへ寄せて追記する。以前はTextBoxを無視してConsoleに書いていた。Issue #43。現在は生成箇所なし）
- `Util/FolderPicker.cs`: 保存先フォルダ選択（Issue #56）。Windows Vista 以降の `IFileOpenDialog` に `FOS_PICKFOLDERS` を指定し、エクスプローラーと同じ操作感の「フォルダーの選択」を出す。旧 `FolderBrowserDialog` のツリー表示が使いにくいため。追加パッケージは使わず、COM 呼び出しに失敗したときだけ `FolderBrowserDialog` にフォールバックする。COM インターフェースの vtable 順序は変えないこと
- システム設定タブ（Issue #47・`tabPageSystem`／`grpAppUpdate`）はアプリ自動更新の手動確認場所。「更新を確認」ボタン（24時間間引きを無視して必ず取得。`SetVacuumControlsEnabled` の抑止対象）＋状態ラベル（現状版数付き。`SetUpdateCheckStatus` に一本化）。起動時にも非同期で確認し、新版があれば更新ダイアログ（版数・サイズ・詳細リンク・現状版数、今すぐ更新／後で）を出す。確認不能時は黙って旧版のまま動かす。適用は `nicorankUpdater.exe` に置換させる（タスクファイル→本体終了→待機・置換・再起動。集計実行中は適用しない）

## nicorankUpdater（自動更新の置換担当・Issue #47）

**役割**: 本体（nicorank2019）の更新指示ファイル（`%TEMP%/nicorank2019_update_task.json`）を読み、配布 zip の取得→検証→旧版退避→置換→再起動を行う。実行中の exe は自分を置換できないための分離である。

- 起動: 引数ありなら指示ファイルパス、なしなら `%TEMP%` の既定名。本体が更新を検出→updater を起動→本体終了→updater が待機（上限60秒）・置換・再起動
- 検証は `size`・`sha256` 照合（#36 と同一）。`url` は http／https／file を許す（file はローカル検証用）
- 置換前は `backup/<yyyyMMdd_HHmmss>/` へ旧版（exe・config・`lib/` 一式）を退避し（#45 と同型）、置換失敗時は自動復元する（復元失敗時のみ手動案内）。ZipSlip 対策として配置先外への展開は拒否する。updater 自身の置換は対象外（別Issue）
- 終了コード: 0=成功 / 2=エラー（`nicorank_oldlog` と同じ規約）
- **ビルド**: .NET Framework 4.8、SDK-style。**nicorankLib を参照しない**（更新対象の欠け・版ずれの影響を受けないため）。依存は Framework 同梱の `System.Web.Extensions`（JSON読取）・`System.IO.Compression`（zip展開）のみ。Costura・SQLite なし。出力は `bin/Release/net48/` のため release.md のコピー元は `net48` 配下を指定する
- 配布は本体 zip に同梱（`nicorankUpdater.exe`＋`.config`。release.md パターンA）

**ビルド**: .NET Framework 4.8。Costura.Fody 6.2.0（単一 EXE 化）。packages.config 方式。PostBuild で「依存ファイル」を xcopy。`AnyCPU Prefer32Bit=false` で `64bit` 起動。

## nicorank_SnapShot（スナップショット取得ツール）

**役割**: 集計に使うスナップショット DB（再生/コメント/マイリスト/いいね数）をスナップショット API から取得する。

- 起動: **引数があればコンソールモード、引数なしなら UI モード**（`Program.cs`）
  - `nicorank_SnapShot.csproj /get` のように任意の引数1つ以上でコンソールモード（引数の中身は解釈されない）
- コンソールモード: `new SnapController().GetSnapShotAsync().Result` を実行
- UI モード（`Form1.cs`）: 「OK」ボタンでまず `SnapShotVersionChecker` で更新確認（Issue #38）。未更新なら日時入りのOK/キャンセル確認ダイアログ（キャンセルは取得せず終了）、確認不能ならエラーダイアログで中断。更新済み（またはダイアログでOK）の場合のみ `SnapController.GetSnapShotAsync()` を await。完了後、チェックボックス ON なら TaskDialog で 30 秒カウントダウン後に `Application.SetSuspendState`（PC サスペンド）、OFF なら即終了
- 取得は公式ガイドの同時リクエスト制限に従い直列（Issue #57）。HTTP 429は `InternetUtil`、HTTP 200 + `meta.status=429` は本文層で検知し、`Retry-After` または指数バックオフ（上限60秒）で有界リトライする。最終失敗時はDBを不完全なまま残すが、再実行を促すログを出す。直列化で全期間取得は長時間化するため、NASの月1＋週1の実行枠と、PCのタグ検索を同時実行しない運用に注意する
- **ビルド**: .NET Framework 4.8。WindowsAPICodePack-Core 1.1.2。Costura.Fody 6.2.0

## nicorank_SnapShot.Cli（スナップショット取得の Linux 版。Issue #37）

**役割**: WinForms を持たない net8.0 コンソール。NAS（Linux・x64・.NET 8 ランタイムあり）での定期取得用。取得中核は `nicorankLib/SnapShot` の `SnapController` をそのまま使う。

- 起動: `--help` / `-h` で使い方表示（終了コード 0）。それ以外（引数なし含む）は更新確認後に取得を実行する（既存コンソールモードが引数の中身を解釈しない運用に合わせた）
- 取得前に `SnapShotVersionPoller` で更新待ち（Issue #38）。未更新／確認不能の間は5分ごとに最大1時間リトライし、毎回 `last_modified` をログ出力。更新検知したら通常取得、1時間待っても更新なしなら取得せず終了コード2（`InitilizeDB` に触れない。リトライタイムアウトであることを `nicorankerr.log` に記録しNASメールで通知）
- 取得は直列で、429は有界リトライ後に失敗として終了コード2にする（Issue #57）。全期間取得は直列化で長時間化するため、月1＋週1タスクの時間枠に収まるかを実測で確認する。NASの本取得中にPCのタグ検索を同時実行すると同一公開IPで429になるため、時間帯を分ける
- 終了報告・エラー要約も `StatusLog` に一本化する（`--help` の使い方表示はログではなく引数応答のため `Console` のまま。Issue #43）
- 終了コード: 0=成功 / 2=エラー（`nicorank_oldlog` と同じ規約）。`SnapController` の catch で例外時に `false` を返すよう修正したため、例外時も 2 になる（従来は成功扱いだった）
- 依存しないもの: `nicorank.xml`・`DB/` フォルダは使わない（SnapShot 経路に参照なし）。成果物はカレント直下の `LogSnapshot_yyyyMMdd.db`、エラー時のみ `nicorankerr.log`。定期実行では出力先の `WorkingDirectory` を固定する運用が必要
- 持たないもの: 開始ボタン・サスペンド・TaskDialog（`Form1` 由来）。電源管理は cron / systemd 側の責務
- **ビルド**: net8.0、SDK-style、`PackageReference`（`Microsoft.Data.Sqlite 10.0.11` / `Newtonsoft.Json 13.0.4` は UnitTest と同版に統一。`System.Text.Encoding.CodePages 8.0.0`）。**nicorankLib（net48）を参照するハイブリッド構成**（`nicorank_oldlog` と同じ）。Costura は使わない
- 起動直後に `CodePagesEncodingProvider` を登録する（`TextUtil` の shift_jis 判別が Linux で例外にならないため。パッケージの版は `nicorank_oldlog` と同じ 8.0.0だが、登録呼び出し自体は oldlog にはなく CLI で追加した）
- SQLite ネイティブは `Microsoft.Data.Sqlite` 経由で `runtimes/linux-x64/native/libe_sqlite3.so` が出力に含まれる。Windows 用の `lib` 集約・`probing` は持ち込まない
- 配布はポータブルな framework-dependent（`dotnet publish -c Release`。`-r` を付けない）を想定し、実行は `dotnet nicorank_SnapShot.Cli.dll` とする。理由は、`-r linux-x64` 付き publish では NuGet 由来の `runtimes/linux-x64/native/libe_sqlite3.so` が出力から落ち、win 用だけが残って Linux で動かないことを確認したためである。`-r` なし publish なら `runtimes/` 全 RID が同梱され linux-x64 が含まれる。出力直下の `lib/`（win 用 DLL 群）は net48 参照元から流れ込む残骸であり、Linux では無視される
- Linux 実機での取得実行は未検証（Windows 上で `--help` 終了コード 0 とビルド・全テスト 182 件 PASS、portable publish への linux-x64 同梱まで確認）

## nicorank_oldlog（公式過去ランキング回収ツール）

**役割**: ニコニコ公式 API（nvapi.nicovideo.jp）から過去のランキング（ジャンル/定番/トレンドタグ）を JSON 化して `old-ranking/<folder>/<yyyy-MM-dd>/` に保存する。**net8.0 コンソールアプリ（top-level statements）**。

- コマンドラインオプション:
  - `/checklogin` — ログイン状態チェック（OK=0 / NG=2）。**NAS（Linux）の定期タスクから1時間ごとに実行され、セッション切れ（NG）を検知したら NAS 側の機能でメール通知する運用**（定期タスク・メール送信は NAS 側の機能）
  - 引数なし — daily + total を毎回、月曜なら weekly、1日なら monthly を自動追加
  - `/term:daily|weekly|monthly|total` — 特定ランキングのみ取得
  - `/folderappend:<文字列>` — 保存フォルダ名にサフィックス追加
  - 終了コード: 0=成功（部分取得の警告を含む） / 1=config.json か cookie.txt 不在 / 2=エラー。2 になるのは「ジャンル一覧が約1時間復旧しない」「全 term が約1時間リトライしてもデータを保存できない」「取得対象の term が 0 件（引数不正）」（Issue #51）
- フロー: `ConvertConfig.GetInstance()`（config.json）→ `NicoRankiApi.GetInstance()`（cookie.txt の user_session）→ `RankApi2JsonContoller` → term 別に `RankApi2Json` / `RankApi2JsonDaily` を並列実行 → 保存
- **障害時リトライ（Issue #51）**: ニコ動 API の 503 等で失敗したら 5 分間隔・最大 1 時間で再試行する。予算は「その実行で最初に失敗した時点」から数え、ジャンル一覧取得と term 群で共有する（`nicorankLib/Util/RetryPoller.cs`）。リトライは term 単位で、成功済み term は再取得しない（週刊の `ApiXML.db` 再取得を避ける）。全 term が失敗したときだけ exit 2、部分失敗は exit 0 で `StatusLog`／`nicorankerr.log` に要約を残す（ユーザー判断）
- **データなしマーカー（Issue #53）**: 約1時間リトライしても全 term 失敗（exit 2）したとき、対象 term の日付フォルダへ空の `file_name_list.json`（`[]`）を配置する（`OldRankingMarker.TryWrite`）。nicorank2019 はこのマーカーだけをメンテナンス日として扱う。部分失敗（exit 0）では置かない（取得済みデータを日全体のメンテナンス扱いで捨てないため）。既存データがあるフォルダは上書きしない。ジャンル一覧が復旧しない場合も同じく配置する
- `RankAPI/NicoRankiApi.cs`: シングルトン。nvapi に user_session クッキー + UA を付与して GET。GenreList / TeibanGenreList / TrendTagList / GenreRanking（hasNext まで最大20ページ）/ TeibanRanking。`meta.status` 非 200 は失敗として返す（HTTP 200＋本文 503 を取りこぼさないため）。1 リクエストのタイムアウトは 30 秒（`RequestTimeout`）。表示は進捗・状態を `StatusLog`、例外詳細を `ErrLog` に寄せ、直接Consoleには書かない（Issue #43）
- `RankApi2Json.cs`: ジャンル/定番取得（API エラー時のみ最大4回の即時試行。成功したら打ち切る）、ID 重複排除マージ、`lastweekly_all.json` / `lastmonthly_all.json` との更新チェック（更新なしなら5分ポーリング）。API エラーで取得できなかったカテゴリ数を数え、term 終了時に警告を出す。保存は書き込み失敗が 1 件でもあれば false とし、その場合は `lastweekly_all.json` / `lastmonthly_all.json` を更新しない（再試行が「更新なし待ち」に入るのを防ぐため）（Issue #51）。進捗・成否報告は `StatusLog` 経由（Issue #43）
- 週刊保存時は全ジャンルのID一覧（約26000件）で動画情報を一括取得し、日付フォルダへ `ApiXML.db` も置く（2019側の週刊集計が取り込む。取得時点固定で欠落を減らす。Issue #40。一時名で作ってから置き換え）
- `RankApi2JsonDaily.cs`: 派生クラス。トレンドタグ展開 + タグ別定番ランキング追加取得。トレンドタグ取得の失敗は警告に留めて続行する（ジャンル本体は取得できるため。Issue #51）
- **ビルド**: net8.0、SDK-style。Newtonsoft.Json / Costura.Fody。**nicorankLib（net48）を参照するハイブリッド構成**

## 設定ファイル（アプリ起動に必要）

| ファイル | 場所 | 内容 |
|---|---|---|
| `config.json` | プロジェクトルート | nicorank_oldlog 用（Ranking_Info / GenreInfo）。**リポジトリに含めない** |
| `cookie.txt` | プロジェクトルート | ニコニコのログイン cookie（user_session）。**リポジトリに含めない** |
| `nicorank.xml` | カレントディレクトリ（依存ファイル/） | nicorankLib の `Config` が読む設定（補正値・出力先等） |
