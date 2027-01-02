# 仕様（Specs）

このドキュメントは、プロジェクトの仕様（挙動の定義）を記録する。
**ドキュメント駆動開発のベース**であり、変更時は必ずここを最新化する。

- コード構造・依存関係の速読用情報は `docs/knowledge/` を参照（このファイルとは役割が異なる）。
- 変更提案は `docs/proposal.md`、設計判断は `docs/design.md`、タスクは `docs/tasks.md`。

---

## 1. 集計モード

| モード | 入力 | 特徴 |
|---|---|---|
| 週刊（Weekly） | 公式週間ランキング JSON | 週次集計の本体。先週差分・長期判定あり |
| 中間（Tyukan） | 日次ランキング JSON + Dailylog | 土日に行う仮集計。メンテ日を除外して日別集計→期間合計 |
| SP（SP） | 動画IDリスト（または仮集計でDBから抽出）+ スナップショットDB差分 | 半期/年間 SP 動画用 |
| タグ検索（TagRank） | スナップショットv2ライブ検索のID列＋4数値 + スナップショットDB差分 or v2最新値 | SP相当の出力・差分方式。前回CSV任意。v2最新値モードは集計日DB不要 |

### 中間集計のリアルタイム集計（次日行先取り・nvapi 直接取得・Issue #58）

- 中間集計のリアルタイム集計は、集計画面のチェックボックス `chkTyukanRealtime`（「中間リアルタイム集計を有効にする」）で ON/OFF する。既定は OFF で、起動ごとに OFF から始まり `nicorank.xml` には保存しない。チェックボックスは中間モード選択時のみ有効（他モードでは無効）。OFF では従来どおり実日分だけを集計し、`NvApiDailyReader` の生成・cookie 確認・API アクセスは行わない。
- ON のとき、中間集計の**末尾の実日（例: 12/19）の次日（例: 12/20）を先取り**する。`Dailylog` の実日行は前日 2:00 → 当日 2:00 の約 24 時間窓（従来の `JsonReaderDaily`）で、次日分は当日の `LogOfficial`（2:00 時点の累積値）との差分で「当日 2:00 → 実行時点」の窓を作る（`NvApiDailyReader`・`term=24h`）。次日分は `Dailylog` に登録せず、実日集計結果へ ID 単位でメモリ上で合算する（再生・コメント・マイリスト・いいねを加算し、実日に無い ID は先取り側の情報で追加）。`Dailylog` には実データだけが入るため、翌日以降の実データや当日行と衝突しない。
- 過去日と `LogOfficial` 日次更新は従来の外部 JSON 経由のまま。`Dailylog` の実日行は過去日・当日を問わず既に登録済みなら使い回し、無い日だけ `JsonReaderDaily` で取得して登録する。中間集計の開始時には、実日が今日以前しか存在しない前提に基づき「今日より未来の日付」の `Dailylog` 行を削除する（旧試作版の疑似行残骸などの異常値対策。当日・過去日に残った分は自動判定できないため pitfalls 項目32の手順で削除する）。
- 次日分の直接取得が失敗したら先取りを諦め、実日分までの（2:00 時点の）中間集計で続行する（`StatusLog` に「先取り分の取得に失敗したため、実日分のみで中間集計します」を出す）。当日分が未更新（404）なら当日を除いて前日までで続行し、過去日や前日分の取得失敗は中間集計全体を失敗にする（詳細は次節・Issue #59）。
- `cookie.txt` は exe の隣（`BaseDirectory`）を優先し、なければカレントを探す。見つかれば `user_session` を付与して r18 まで取得し、なければ cookie なしで取得する（r18 は欠ける）。不在・読込失敗・内容不正（1 行の `user_session` 値でない等）・cookie 読めたが r18 が無い場合はそれぞれ別文で `StatusLog` に出す。`meta.status=400`（セッション切れ）は即時リトライせず失敗として扱い、セッション切れの可能性を `StatusLog` に出す。
- トレンドタグ取得が失敗してもジャンル本体は取得できるため警告のみで続行する（タグ別ランキングだけ欠ける）。
- 取得はカテゴリ並列 5・各カテゴリ最大 20 ページ（`pageSize=100`・`hasNext` まで）、1 カテゴリあたり最大 4 回の即時再試行とする。1 カテゴリでも失敗したら先取り分全体を失敗にする。

### 過去ランキング JSON の更新判定と日付フォールバック（Issue #59）

- **更新有無は時刻ではなく実ファイルの取得結果で判断する**：`file_name_list.json` が HTTP 200 かつ正しい JSON 配列（`[]` のデータなしマーカーを含む）なら更新済み（Available）、404 ならまだ更新されていない（NotPublished）、通信エラー・429・壊れた JSON 等は確認不能（Failed）とする。以前の時刻判定 `CheckAnalyzeTime`（当日 1:00 前は不可）は撤去した。2:00 等の固定時刻へ変更する案も採らない（公開時刻は今後も遅れ得るため、問題を先送りするだけである）。
- **フォールバックは1段だけ**：未公開の候補（当日・当月曜）は前日・前週へ1段戻して確認・集計する。フォールバック先も 404 なら、ニコ動の長期メンテナンスは oldlog が `200 []` を置く仕様であることから oldlog 側の異常とみなし、さらに遡らず失敗にして理由を `nicorankerr.log` へ記録する。通信エラー等は未公開と区別し、フォールバックせず失敗にする。
- **中間集計**：`Dailylog` に当日行が無く、当日のデイリー JSON が 404 なら、`StatusLog` に案内（「2026/12/22 のデイリーランキングはまだ更新されていないため、この日を除いて集計します（更新後の再実行で 12/22 分も取り込まれます）」等）を出して当日を実効対象日から除き、前日までで続行する。`Dailylog` には当日の行を書かない。リアルタイム集計 ON のときは実日として除外した当日を先取り対象にできるため、実日が0日（対象日が未公開の当日のみ等）でもスキップした当日を先取り日として nvapi から直接取得し、成功すれば先取り分だけで中間集計を成功させる。通常時の先取り日は「除いた後の末尾実日 + 1日」（例: 実日 12/20 まで → 先取り 12/21）。実日0日でリアルタイム集計 OFF、または ON でも先取りに失敗した場合は失敗する。前日以前の取得失敗・当日の通信エラー等も失敗し、理由を残す。失敗理由には日付・URL・状態に加え、先週基準日・対象期間・未更新で除外した日・対処方法（先週基準日を前の月曜へ変更するか公開後に再実行、OFF ならリアルタイム集計 ON の案内）を含め、画面のエラーダイアログと `nicorankerr.log` の両方で確認できるようにする。対象日リストの組み立ては時刻判定を持たず、`TargetStartDay+1`〜カレンダー上の今日をメンテナンス日除外で列挙する。
- **週間集計**：対象候補はカレンダー上の今日以前の直近月曜。`weekly/{月曜}/file_name_list.json` が 404 なら前の月曜へ1段フォールバックする（前週も404・通信エラーは失敗＋ログ）。画面では週間モード選択時と集計ボタン押下時に更新状況を確認して日付を更新する。自動選択中は押下時にも再確認して更新後に当月曜へ切り替え、ユーザーが手動選択した過去月曜は尊重してその日付について同じ確認・フォールバックを行う。手動選択した月曜が未公開で前週へフォールバックした場合は自動選択へ戻し、次回確認時（公開後）に最新の公開済み月曜へ追従する。フォールバック時はモード選択時も `StatusLog` に理由を出す。実行押下時の確認が別の確認に置き換えられた場合は案内を出して中断する。自動選択の先週基準日は対象月曜の前の月曜に連動し、手動指定の基準日は対象日より厳密に前になるよう正規化する。確認不能時はモード選択時はログのみ、集計押下時は `ErrLog`＋ダイアログで中断する。
- **中間集計の先週基準日既定値**：カレンダー上の今日より厳密に前の直近月曜（月曜未明でも前週の月曜）。基準日は月曜のみ有効で、対象日（中間は今日、週刊は集計日）と同日・未来は1週ずつ前へ戻して正規化する。日付ピッカーの正規化は日付のみの比較で行い、時刻付き `DateTime.Now` との混在をなくす。
- **公式ランキング DB 更新**：時刻による打ち切りをやめ、カレンダー上の今日までを対象にする。当日分が 404 なら登録せず次回再取得（既存の defer 動作）。過去日の 404 は従来どおり確認ダイアログ／メンテナンス登録の対象。
- **週刊抜けチェック**：未公開の当日週を期待週に含めないよう、公開確認済みの直近対象日（週刊の対象月曜）を `today` として渡す。手動チェックも同じ更新確認を行い、確認不能時はエラーを表示してログを残す。
- **エラーログの保証**：`RankingAnalyze` は入力・前処理・後処理の失敗時に失敗段階と `InputBase.LastFailureDetail`（JSON Reader の URL・状態等）を `ErrLog` に記録してから `false` を返す。例外時の catch も記録後に `false` を返す。中間集計の日次入力・先取り入力は失敗を呼び出し側が判定して案内するため、入力失敗時のログ・エラー表示を抑止する（当日404のスキップや先取り失敗をエラー扱いにしない）。`RankingAnalyze` は直近の失敗理由を `LastFailureDetail` として公開し、`ModeFactoryBase` 経由で画面の集計エラーダイアログにも表示する。ダイアログは固定文だけでなく、取得できた失敗理由（0日失敗なら先週基準日・対象期間・未更新日の URL/状態・対処方法）を表示し、「詳細はコマンドプロンプトとnicorankerr.logを確認してください」を添える。理由が取得できない失敗は従来の固定文にフォールバックする。画面の「集計成功」ログは `AnalyzeRank` 成功時のみ出す。
- **変更範囲**：上記は oldlog の更新状況に依存する集計・画面・DB更新が対象。SP・タグ検索・Snapshot・DB最適化の保持期間の日付は変更しない。

### 週刊集計の入力分岐

- 集計日がメンテナンス日の場合、中間集計（`TyukanAnalyze`）で代替する（`RankingHistory.CheckMaintananceDay`）。
- 通常時: `JsonReaderWeekly` → 差分（`SabunReader`、基準日は設定で変更可・月曜日のみ）→ 先週順位（`LastRankReader`）→ ジャンル補完（`GenreInfoReader`）。
- 順位計算後: お気に入りタグ（`FavoriteTagReader`）→ ユーザー情報（`UserInfoReader`）→ 長期判定（`TyokiHantei`）。

### 人気タグの収集と出力（FavoriteTagReader・Issue #27）

- 収集: LogOfficial.db の `人気のタグ`（最新集計日）に加え、ApiXML.db（NicovideoThumb・最新取得日）の `lock="1"` タグを定義順に全件補完する（件数上限なし、重複除外）。行なし・Status非ok・パース失敗は素通り。対象は UserEnd 以内 or カテゴリ1位。中間集計は `isLocalOnly` のため外部取得を行わずキャッシュ参照のみ
- `Ranking.FavoriteTags` は `List<string>` で挿入順を保持する（人気タグ→タグロック定義順）
- 出力: `Ranking.GetDisplayTags()` が挿入順のままカテゴリ名と同名のタグを除外する（`Trim` 後完全一致。空カテゴリは除外なし）。ファイル別の件数制限は `NrmOutput` の上限パラメータで行う（TSV系は3件。`result(UTF8).csv`・`result_DB登録用(UTF8).json` のみ全件）。Issue #28で見直しなしを確定し全件仕様を維持する

### 動画情報キャッシュと削除判定の分離（Issue #40）

- `ApiXML.db`（NicovideoThumb）は表示用キャッシュであり、取得の成否を順位・ポイントに影響させない。`NicoApi.GetUserInfo` / `GetMovieInfo` は取得失敗・Status非ok・行なしの場合も `isDelete` を立てず、空欄・既定値のまま残して処理を続ける。除外の判断はスナップショット差分・Sabun・Hidden側に任せる
- 同一IDが複数取得日で存在する場合は最新の行を読む（`ORDER BY 取得日 DESC LIMIT 1`。タグロック取得と同一）。行選択の不定をなくすため
- `MovieInfoReader` / `GenreInfoReader` / `UserInfoReader` / `FavoriteTagReader` の補完は、確保・読取の失敗があっても集計を中断しない。取れない動画は空欄のまま残す
- 週刊の動画情報は oldlog が週刊JSONに出たID全部（約26000件）を一括取得し、日付フォルダ（`old-ranking/weekly/YYYY-MM-DD/`）へ `ApiXML.db` として置く。並列数は `config.json` の `nicoapi_thread_max` で管理する（既定6。`nicorank.xml` には依存しない）。2019側の週刊JSON取得後（`JsonReaderWeekly`）に一時置き場へ落として本地へ取り込む（IDごとに運搬側の取得日が本地より新しい場合だけ置き換え。本地にしかない貯金は残す）。運搬ファイルがなければ本地のまま流す。書きかけ配置の防止のため一時名で作ってから置き換える
- SPで動画情報が取れない場合は予備情報で補う（案B）。優先順位は ApiXML → `NicoranHistory.db` の `LastResult` 最新タイトル → `LogOfficial.db` の `Ranking` から集計期間内で初めて見かけた集計日（参考投稿日）→ 空のまま残す（除外しない）。ジャンル空欄は許容する。タグ検索は数字なし除外を維持するが、ApiXML不調だけでは除外しない
- 集計には残したが動画情報が最後まで埋まらなかった場合、タイトル欄の先頭に【集計後削除】を付ける。列の追加・順序変更はしない（ニコランWeb手動アップロード互換のため）

### 差分集計と so 新着偽造判定（SabunReader・Issue #31）

- 差分は LogOfficial.db の過去ランキングから取得する（`CheckSoMovieNeedSabun` / `GetRankingSabunDataLogOfficial`）。過去ログにデータがなければ差分なし
- `CheckSoMovieNeedSabun` は `Ranking` に見つからない場合 `SoHistory`（消えた行のうち最新の差分元）で補う。どちらにもなければ差分なし。`SoHistory` 表自体がない旧DBでも新着扱いで正常終了する。問合せは基準日以前の行だけ使う（基準日より新しい行が混ざっていても無視する）。通常の集計では基準日は直近のため、過去期間の再集計は運用外とする。読み取りは2クエリ逐次（`Ranking` 優先・なければ `SoHistory`。結合・VIEW化は見送り）
- 過去ログに差分が取れない so 動画（公式チャンネル）は ID 番号で新着判定する:
  - so + 数値が **40000000 未満 → 新着偽造**（非公開→再公開で過去にランクイン済みとみなし、`isDelete` で集計対象外）
  - **40000000 以上 → 新着**として通常集計
  - 数値に変換できない ID も新着偽造扱いで対象外（ID 採番ルール変更時は閾値とともに見直し）
- DB エラー等で差分判定できなかった場合も対象外にする（全除外が発生した時点で問題に気づけるようにする意図）

### 順位計算の種類

- 総合順位（PointTotal 降順）/ 再生順位 / コメント順位 / マイリスト順位 / いいね順位 / カテゴリ順位
- 6 種類の計算は `Task.Run` で並列実行（`RankingAnalyze.calcRanking`）。
- 同点時は動画IDの数値認識順で決定的にする（Issue #34）。IDを種別（先頭の非数字部。sm/so等）→数字部の順に比べ、数字化できないIDは全体の辞書式（Ordinal）にフォールバックする。最終段も辞書式のため常に決定的になる。順位値は連番のまま（同順位スキップはしない）。
- なぜIDか：投稿日・再生数も同点があり得るため、重複なしのIDだけが単一の第二キーで完全決定的になる。辞書式ではなく数値認識にするのは、辞書式では桁違いのID順が数値順と一致しないため（例：sm199 が sm20 より先になる）。IDの大小を割り当て順と直感的に一致させる。

### タグ検索集計の入力（TagRank・Issue #30 / 条件式は #55）

- タグ条件式は `タグ1 タグ2|タグ3*` 形式。**空白は AND（優先）**・`|` は OR・括弧なし。`*` は**語尾にあるときだけ** `tags` 部分一致（`*` 自体は除去）、それ以外の位置の `*` はタグの文字で `tagsExact` 完全一致。空条件・空ORグループ（`A|` `|A` `A||B` など）は入力エラー
- `&` は AND 演算子ではなく**タグの文字**として扱う。ニコニコのタグ名には `Akira,Jeans&Chinpo` のように `&` を含むものがあり、AND 演算子にすると検索できないため（Issue #55）。AND を空白にするのは公式のタグ検索仕様（検索ワード間の半角スペースでAND）に合わせたもので、ニコニコのタグ名はスペースを含められない
- 区切りは半角スペースのほか、全角スペース・タブなどの空白文字を AND として扱う（全角スペースは半角へ正規化。IME の混入対策）。連続する空白は1区切り
- 例: `Akira,Jeans&Chinpo` は1つの完全一致タグ、`DECO*27` も1つの完全一致タグ（途中の `*` は文字）、`A B` は A AND B、`A B|C*` は (A AND B) OR (C の部分一致)
- 既知の制限: `|` を含むタグ、末尾が `*` のタグ、全角スペースを含むタグは検索できない（区切り・部分一致マーカーと衝突するため）。2026-11-03 のタグ9,077件サンプルではいずれも0件。実在が判明した場合は別Issueでエスケープ手段を検討する
- タグ条件は `jsonFilter`（`equal` / `and` / `or`）に変換する。数値下限4種（再生/マイリス/いいね/コメント）・投稿日範囲・種別（long/short）は `filters[]` の実証済み記法で指定する。`q` は空・`targets` は不使用
- 数値下限の 0・空欄、日付フィルタOFF、種別「指定なし」はいずれも「指定なし」。日付フィルタOFF時は中立期間（2000-01-01〜2100-01-01）で検索する
- 件数取得（`_limit=0`）でヒット件数を確認し、5万件超過時は集計せず「検索結果が多すぎます。(xxx件) 50000件以下になるように条件を追加して下さい」と通知する。取得は100件ページングを直列で行い、IDは重複除去・ID順にする（Issue #57。公式ガイドの同時リクエスト制限に従う）
- 前回結果CSVは任意。未指定なら前回順位なし、指定ありならSP同様に前回順位を付与する
- 基準日DBは任意。未指定なら差分なしで集計日DBの累積値をそのまま集計値にする（`Count = Total`）。指定ありならSP同様に差分計算する。基準なし時の `BaseDay` は `TargetDay` と同値にする
- v2最新値モード（UIの「検索APIから直接集計する」ON・`TagSearchQuery.UseLiveCounter`）では集計日DBを使わない。ライブ検索で得た4数値を累積値として採用する（`Count = Total`）。基準日DBありならライブ値から基準値を引いて差分計算する（新着救済の基準-7日を含む考え方はSnapshotDB差分と同一）。集計日は実行日とし、基準なし時は `BaseDay = TargetDay = 実行日`、基準あり時は `TargetDay = 実行日・BaseDay = 基準日DBのDBVersion.集計日` とする。DBVersionを読まないためSnapshotDBの取得待ちが不要になる。低再生の古動画（SnapshotDBの1000再生足切りに該当）はSnapshotDB版に含まれず1件程度の出入りがあり得る（2026-09検証で1件確認）
- v2最新値モードの件数確認時（`btnTagSearch_Click`／`btnAnalyzeTag_Click` 内の `CheckTagCountAsync`）はデータ時点ラベルを表示する（Issue #39）。文言は `MM/DD 05:00 時点のスナップショットで集計` とし、日付部は versionエンドポイントの `last_modified` をJST化した日付、時刻は `05:00` 固定とする。時刻を固定にするのは、`last_modified` の時刻がDB反映完了時刻であり仕様上のデータ時点（5:00）と異なるため、完了時刻を出すと誤解されるからである。`UseLiveCounter=OFF`（DB使用モード）では表示せず非表示のままとする。取得は件数確認のたびに `SnapShotVersionChecker` で行い（タブ滞在中の使い回しはしない）、`await Task.Run` でUIスレッドをブロックしない。確認不能時（取得失敗・パース失敗）は件数確認自体を失敗扱いにして集計に進めない（不明な時点のまま集計させないため）
- NG動画リスト（`TagSearchQuery.NgListPath`・Issue #61）を指定すると、検索で取得した動画のうちリストに載っているIDを集計対象から除外する。リストは1行1動画IDのテキスト/CSVで、前後空白除去・空行無視・重複無視・大文字小文字区別（SPの動画IDリストと同じ正規化）。空欄ならNGなし。存在しないファイルは入力エラー、読み込み失敗は集計失敗とする（除外できないまま結果を出さないため）
- NG除外は検索結果の取得後に `TagRankAnalyze` 内で行い、`LiveCounters` にも入れない。件数確認と5万件上限判定はAPIヒット件数（除外前）のまま。NGリスト指定時は読み込み件数と除外件数（集計対象件数）を `StatusLog` に出す
- 出力はSPと同一（履歴登録・長期判定なしの7種。上書き）

### SP集計の仮集計（動画IDリスト省略・Issue #54）

- SPモードの「仮集計」チェック（`chkSPKariSyukei`）をONにすると、動画IDリストのファイルを使わず、`DB/NicoranHistory.db` の `LastResult` から候補IDを抽出する。OFFなら従来どおり動画IDリストを使う
- 抽出条件は「種別=Weekly・総合ランク300位以内・集計日が基準日以降」。`SELECT DISTINCT ID ... ORDER BY ID` で重複を除き、ID順に並べる。基準日は基準日DBの `DBVersion.集計日`（SPの集計期間開始日）を使う
- 上限300はニコランWebのSP対象（週刊・月刊TOP300）に合わせた値。**本システムは月間集計DBを持たない**ため月刊分は週刊で代用する近似であり、月刊だけの上位動画は漏れ得る。上限は `SPKariMovieListProvider.DefaultRankLimit` で変更できる
- 基準日直後の週刊は基準日より前の期間を含むが、候補が増える方向にしか働かない。実際のポイントはスナップショット差分（基準日DB→集計日DB）で決まるため、基準日より前の活動しかない動画は上位に来ない。境界は `集計日 >= 基準日` とする
- 抽出が0件、DBが開けない、表がない、例外のときは集計を中断する。空のまま出力すると空の結果ファイルができ、誤って公開しかねないためである
- 前回結果CSVは任意。空欄なら前回順位なしで集計する。指定があれば従来どおり前回順位を付ける
- ONのときは動画IDリスト欄を無効化する（使われないことを見た目で分かるようにするため）
- 集計は別スレッドで動くため、チェック状態と各パスはボタン押下時にUIスレッドで退避し、集計スレッドは退避値だけを参照する
- `StatusLog` に次を出す: 仮集計であること・抽出件数・基準日・参照した週刊結果の最新集計日・近似である旨。最新集計日を出すのは、最新週の週刊集計が未了だとその週の新着が候補に入らないため、どこまでの結果を使ったか分かるようにするためである

### 紹介枠（GetRank）

- 紹介順位 = `Config.Rank`（既定 20 位）+ 長期動画（門番）の数だけ拡張
- ED枠: 紹介枠の次から `RankED` までをサムネイル形式で紹介（情報提供は `rankED.txt`）

### モードごとの出力（frmMainSyukei.AnalyzeAsync が 11 種を順次 Execute）

| 出力 | 週刊（Weekly） | 中間（Tyukan） | SP（SP） |
|---|---|---|---|
| `CreateHistory()`（NicoranHistory.db 登録） | ✅ ResultHistory | —（null） | —（null） |
| `TyokiHantei`（長期動画判定・リスト出力） | ✅ | —（null） | —（null） |
| `CreateNRMRank()`（`rank.txt`） | ✅ 0〜GetRank()・タグ最大3件 | ✅ | ✅ |
| `CreateNRMRank1000()`（`rank{UserNum}.txt` / `rank1000.txt`） | ✅ rank{UserNum}.txt・タグ最大3件 | ✅ **rank1000.txt（固定0〜1000）・タグ最大3件** | ✅ rank{UserNum}.txt・タグ最大3件 |
| `CreateNRMRankED()`（`rankED.txt`） | ✅ タグ最大3件 | ✅ | ✅ |
| `CreateOutputCSV()`（result CSV） | ✅ result(UTF8).csv のみ | ✅ | ✅ |
| `CreateOutputHTML()` | **未実装（null）** | 未実装（null） | 未実装（null） |
| `CreateOutputMovieIconGet()`（`queue.irv`） | ✅ | —（null） | ✅ |
| `CreateOutputUserIconGet()`（`queue_UserIcon.irv`） | ✅ | —（null） | ✅ |
| `CreateOutputWORK()` | **未実装（null）** | 未実装（null） | 未実装（null） |
| `CreateOutputJson_rankDB()`（DB登録用 JSON） | ✅ | —（null） | ✅ |

- 実効出力は **週刊 9 種 / 中間 4 種（NRM×3 + CSV）/ SP 7 種**（HTML・WORK は未実装のまま。null を除く実数）
- SP は `ModeFactoryWeekly` 継承。履歴登録・長期判定なし（`CreateHistory` は override で null）
- タグ検索は `ModeFactoryTagRank`（`ModeFactoryWeekly` 継承・SP相当）。出力はSPと同一7種で上書き。履歴登録・長期判定なし。前回CSVは任意
- 中間の `CreateNRMRank1000` は `rank1000.txt` に固定 1000 位（週刊/SP は `rank{UserNum}.txt`）
- `result(SJIS).csv` / `result_DB登録用(UTF8).csv` / `result_DB登録用(SJIS).csv` は生成停止（他システム連携は `result_DB登録用(UTF8).json` に一本化したため。Issue #27）

### 画像の直接ダウンロード（Issue #56）

既存の `queue.irv` / `queue_UserIcon.irv` は Irvine などの外部ツール向けに残したまま、集計タブからアプリ内で直接画像を保存できる。

**UI と有効条件（集計タブ下部の「画像ダウンロード」）**

| コントロール | 内容 |
|---|---|
| `EDサムネイルDL` | 紹介枠＋ED枠（`GetRank() + RankED`）の動画サムネイルを保存する |
| `ユーザーアイコンDL` | `UserInfo.Num` の範囲（総合順位が `UserNum` 以内、またはカテゴリ1位）の動画に登場するユーザーを保存する（UserIDで重複排除）。`UserNum=0` なら全件 |
| `予定件数` | 集計後に「EDサムネイル N件 / ユーザーアイコン M件」を表示する。既存ファイルのスキップは実行後に確定するため、ここでは対象件数を出す |
| `中断` | 実行中だけ押せる。次のリクエストの区切りで停止する（実行中の通信は Abort する） |
| `可能であれば高画質(1280x720)` | 動画サムネイルのみ対象。既定OFF |
| `既存ファイルはスキップ` / `上書き` | 既定はスキップ。両ボタンに適用 |

- 起動直後・集計前・集計実行中・DL実行中・最適化等の実行中は両ボタンを無効にする。ただし中断ボタンを押せるよう、DL中も集計タブ自体は無効化しない（他のタブと実行系ボタンだけを止める）。
- 中間モードは `UserImageURL` が取得されず、EDサムネイルも `queue.irv` を出さないため、**両ボタンを無効**にする。
- 週刊・SP・タグ検索の集計成功後に有効になる。
- 「UserInfo/Icon/Tagsを取得する動画数」を変更すると、**予定件数と直接DLの対象は即時更新**される（`Config.UserNum` を書き換え、再集計不要）。`queue_UserIcon.irv` は集計時に生成されるため、変更後に `.irv` も更新するには再集計が必要。
- 入力が0以上の整数でない間は、ユーザーアイコンDLだけを無効にし、予定件数欄に不正である旨を出す（EDサムネイルDLは影響しない）。
- `0` は全件（旧動作）。ただし集計時の `UserInfoReader` も全件取得になるため、数千〜数万件のAPIリクエストになる点に注意する。
- 保存先はボタン押下時に Windows 標準のフォルダ選択ダイアログ（`IFileOpenDialog` + `FOS_PICKFOLDERS`。`nicorank2019/Util/FolderPicker.cs`）で選ぶ。COM 呼び出しに失敗した環境では従来の `FolderBrowserDialog` にフォールバックする。キャンセル時は何もしない。直前に選んだフォルダを次回の初期値にするが、`nicorank.xml` には保存しない。ダイアログのタイトルにも予定件数を出す。

**ファイル名（既存 `.irv` と同一）**

| 対象 | ファイル名 |
|---|---|
| 動画サムネイル | `{RankTotal}.jpg` |
| ユーザーアイコン | `{UserID}.jpg` / チャンネル（so）は `ch{UserID}.jpg` |

- `rank.txt` 等（`NrmOutput`）と `result(UTF8).csv`（`ResultCsv`）のユーザーアイコン欄も同じ `ImageFileNaming.GetUserIconFileName` を使う。旧 `NrmOutput` の `NoImage.jpg`（UserID が3文字未満）は廃止し、直接DLと同じ `{UserID}.jpg` に統一した（一覧・CSVと実ファイルのリンク不一致を防ぐため）。

**URL解決**

`base = ThumbnailURL の末尾 .L / .M を剥がしたもの`（SP・タグの getthumbinfo 由来。付与前に正規化する）

| 対象 | 候補順（上から順に試す） |
|---|---|
| 動画・既定（通常URL） | `base.L`（360x270） → `base`（130x100） |
| 動画・既定（キー付きURL） | キー付きURLそのもの（例: 640x360） → 動画IDから作る通常CDNの `.L` → 通常CDNの base |
| 動画・高画質ON | `short`（ショートのみ 405x720） → `ogp`（1280x720） → `player`（960x540） → 上記の既定候補 |
| ユーザーアイコン | `UserImageURL` のみ |

- 週刊ランキングの `ThumbnailURL` は、動画によって `https://img.cdn.nimg.jp/s/nicovideo/thumbnails/{n}/{n}.original/r640x360l?key=...` のような**キー付きURL**になる。キーはパスとサイズに署名されているため、クエリを落としたり `.L` を足したりすると 400 になる。キー付きURLはそのまま使う。
- キー付きURLが使えなかった場合に備え、動画IDから `https://nicovideo.cdn.nimg.jp/thumbnails/{n}/{n}.L` → `{n}` をフォールバックに持つ。キー付き候補が 403/429/5xx を返した場合は次の候補へ進み、最終的にこの通常CDNを試す（高画質時はサイズ違いのキー付き候補を経る）。非キーURLの 403/429 は従来どおり即見送り。
- `short` / `ogp` / `player` は視聴ページHTMLの `server-response` から取得する（Cookie不要）。
- 高画質ONでも視聴ページ取得に失敗した場合は既定候補で保存を続ける（高画質だけを諦める）。
- `ThumbnailURL` が空、または `/video_deleted` を含む動画は対象外（スキップ）。

**通信と失敗時の扱い**

- 順次処理。HTTPリクエスト間は `DownloadIntervalMs = 200`（0.2秒）。
- 400/404/410 は「この候補が無効」として次の候補へ進む。403/429 は再試行せず、その画像を見送る（失敗件数に数える）。ただしキー付き候補が403/429/5xxを返した場合は次の候補へ進む（高画質時はサイズ違いのキー付き候補を経て、最終的に動画IDから作る通常CDNを試す）。
- タイムアウト・5xx は `RetryCount = 2`（初回＋2回）まで再試行し、だめなら見送る。
- 1件失敗しても全体は止めない。最後に対象・成功・スキップ・失敗件数を表示する。
- 失敗があった場合は、**どのファイルが・なぜ失敗したか**（404/403/429/5xx/通信エラー/保存失敗）と、次に何をすればよいかをダイアログに出す。
  - 通信エラー・5xx: 一時的な可能性があるため、既存スキップで再実行するよう案内する。
  - 403/429: 時間を置いて再実行するよう案内する。
  - 404/400: 再実行しても改善しない可能性があることを伝える。
  - 保存失敗: 空き容量・権限・ファイル使用中を確認するよう案内する。
- 保存先に `download_errors_yyyyMMdd_HHmmss.txt` を書き出し、失敗ファイル名・種類・メッセージ・最後に試したURLと、既存以外のスキップ理由を残す。
- 中断ボタンは次のリクエストの区切りで停止する。実行中の通信は `HttpWebRequest.Abort()` で中断する。中断時もそれまでの成功・スキップ・失敗件数を表示する。
- 上書き時は一時ファイル（`.tmp`）へ保存してから置き換える。途中失敗で既存ファイルを壊さない。

---

## 2. ポイント計算仕様（Ranking.CalcPoint）

集計順位（総合順位）は以下の合計で計算される。削除動画（isDelete）は 0。

| 項目 | 計算 | 補正モード |
|---|---|---|
| マイリスト | マイリスト数 × CalcMyList | `CalcMyListKind`: 1=弱 / 2=強（上限 = 再生数÷倍率、比で補正） |
| 再生 | 再生数 × CalcPlay × HoseiPlay | `CalcPlayKind`: 1=マイリスト率0.1%未満は率×1000（下限0.01倍）/ 2=いいね対応（(コメ+マイリス+いいね)÷再生×1000、1.0超は1.0、下限0.01） |
| コメント | コメント数 × CalcComment | `CalcCommentKind`: 0=補正なし / 1=補正あり / 2=等価コメント（再生とコメントの小さい方を等価とし、CalcCommentUnderLimit 下限・四捨五入）/ 3=√コメント×100×倍率 |
| いいね | いいね数 × CalcLike | — |

### 全体補正（HOSEI_POINT_ALL）

- `POINTALL_OFFSET` でモード切替。VCOLE2023:
  - `D = 2.5 × (コメント数 / 再生数) × 100` を **0.25 ≦ D ≦ 1.0 にクランプ**（有効桁下2桁切り捨て）し、全体ポイントに乗算
  - 再生数 0 なら D = 1.0
  - **位置づけ: ボカコレ2023 対策の一時的な補正として追加された。現在はオフ（Mode=0）で、必要な時期のみ設定で有効化する**
- 補正結果はキャッシュされる（`PointCalcReset()` で破棄。差分計算後に呼ばれる前提）。

### 現在の設定値（nicorank.xml デフォルト）

| 設定 | 週間 | SP | 意味 |
|---|---|---|---|
| `COMMENT_OFFSET Mode` | 2（等価） | — | コメント補正モード（UnderLimit=0.01） |
| `MYLIST_OFFSET Mode` | 1（弱） | — | マイリスト補正モード |
| `PLAY_OFFSET Mode` | 2（いいね対応） | — | 再生補正モード（判定閾値は 0.1% = 0.001） |
| `POINTALL_OFFSET Mode` | 0（オフ） | — | 全体補正モード（1=VCOLE2023） |
| `CALC_MYLIST` | 40 | 20 | マイリスト倍率 |
| `CALC_PLAY` | 1 | 1 | 再生倍率 |
| `CALC_COMMENT` | 1 | 1 | コメント倍率 |
| `CALC_LIKE` | 10 | 20 | いいね倍率 |
| `RANK Num` | 20 | 100 | 紹介枠数（Tyouki=1 で門番拡張あり） |
| `RANKED Num` | 200 | 400 | ED枠数 |

### nicorank.xml の全設定項目

`nicorank.xml` は `Config`（シングルトン）が読み込む唯一の設定ファイル。カレントディレクトリに配置（ビルド時は「依存ファイル/」からコピー）。SP モード時は `SP` 節、タグ検索モード時は `TAGRANK` 節の値に切り替わる（節がなければ週間設定を使う）。

| 要素 | 属性 | 現在値 | 意味 |
|---|---|---|---|
| `RANK` | `Num` / `Tyouki` | 週間 20/1、SP 100/0 | 紹介枠数。Tyouki=1 なら門番拡張あり |
| `RANKED` | `Num` | 週間 200、SP 400 | ED枠の紹介数 |
| `UserInfo` | `Num` | 1000 | ユーザー情報/アイコン取得数 |
| `ICONDL_PATH` | — | ローカル設定 | ED用アイコン DL 先 |
| `POINT` | `CALC_MYLIST` / `CALC_PLAY` / `CALC_COMMENT` / `CALC_LIKE` | 40/1/1/10（SP 20/1/1/20） | 各ポイント倍率 |
| `SP.CheckDateOver` | — | 20170701 | lastresultSP.csv チェック用（前回 SP の集計日） |
| `TAGRANK`（POINT/RANK/RANKED/UserInfo/CheckDateOver/OFFSET4種） | — | RANK 30/Tyouki 0・RANKED 200・POINTはSP同値・UserInfo 1000・CheckDateOverは未使用（空）・OFFSET4種は配布既定すべて0（補正なし。いずれも任意。なければ共通を使う） | タグ検索モード専用設定。節がなければ週間設定を使う。OFFSET系はIssue #39で節別化し、読み取りは節内に対応要素がなければ共通にフォールバックする（項目単位）。ポイント計算パネルの保存はモード別の節へ書き、なければ共通値を初期値に生成する |
| `COMMENT_OFFSET` | `Mode` / `UnderLimit` | 2 / 0.01 | コメント補正モード・下限。SP／TAGRANK節内にあれば節内値を使う（Issue #39） |
| `MYLIST_OFFSET` | `Mode` | 1 | マイリスト補正モード。SP／TAGRANK節内にあれば節内値を使う（Issue #39） |
| `PLAY_OFFSET` | `Mode` | 2 | 再生補正モード。SP／TAGRANK節内にあれば節内値を使う（Issue #39） |
| `POINTALL_OFFSET` | `Mode` | 0 | 全体補正モード（1=VCOLE2023）。SP／TAGRANK節内にあれば節内値を使う（Issue #39） |
| `SYSTEM.ResultCsv` | `Code` | 0 | result.csv の文字コード（0=shift-jis / 1=Unicode） |
| `SYSTEM.Thread` | `Max` | 16 | マルチスレッドの最大スレッド数 |
| `SYSTEM.Download.NicoAPI` | `Retry` | 20 | NicoApi 取得のリトライ回数（SP に影響） |
| `SYSTEM.Download.UserIcon` | `Retry` | 1 | ユーザーアイコン取得のリトライ回数 |
| `SYSTEM.URL_JSON_TARGET` | `Url` | （自前運用の互換サイト） | 過去ランキング JSON の取得元（`{0}`=種別、`{1}`=日付）。**URL は公開しない** |

- 旧設定 `<NicoChart Mode="..." />`（ニコチャート取得）は廃止済み（#23）。nicorank.xml に残っていてもデシリアライズ時に無視される

---

## 3. 出力ファイル仕様

出力先: `Output/`（カレントディレクトリ相対・固定）

| ファイル | クラス | 内容 |
|---|---|---|
| `rank.txt` / `rankED.txt` / `rank{UserNum}.txt` / `rank1000.txt` | NrmOutput（タグ最大3件） | 紹介枠 TSV（ID/投稿日/タイトル/再生時間/総合ランク/ポイント/カテゴリ/各ランク・数/前回ランク/補正値/ユーザー情報/人気タグ）。TSV・クォートなし。全件タグは `result(UTF8).csv`・`result_DB登録用(UTF8).json` のみ |
| `result(UTF8).csv` | ResultCsv | 集計結果全件 CSV。ヘッダー30列（ID/投稿日/タイトル/人気のタグ/再生時間/総合ランク/ポイント/カテゴリランク/カテゴリ/再生ランク/再生数/コメントランク/コメント数/マイリストランク/登録数/いいねランク/いいね数/前回ランク/前回ポイント/ユーザーID/ユーザー名/ユーザーアイコン/マイリストポイント/コメント補正/コメントポイント/マイリスト補正/再生補正/再生ポイント/いいねポイント/ポイント全体補正）。人気のタグは4列目・全件カンマ結合。文字列は `"` 囲み、`"`→`”` 置換 |
| `result_DB登録用(UTF8).json` | ResultJsonRankDB | DB 登録用 JSON（Newtonsoft.Json シリアライズ、Formatting.None。変更なし） |
| `queue.irv` | ResultImagegetMovieIcon | 動画アイコン DL キュー（ED枠まで） |
| `queue_UserIcon.irv` | ResultImagegetUserIcon | ユーザーアイコン DL キュー（`UserInfo.Num` の範囲＝上位＋カテゴリ1位。`UserNum=0` なら全件） |
| `長期動画リスト.txt` | TyokiHantei | 長期動画（ランキングN回目）一覧 |
| `DB/NicoranHistory.db` | ResultHistory | 集計履歴（History / LastResult / LastResultInfo） |

---

## 4. DB テーブル仕様

### 主要 DB 一覧

| DB ファイル | 定数 | 用途 |
|---|---|---|
| `DB/LogOfficial.db` | `LOG_OFFICEIAL` | 公式過去ランキング（Ranking / RankingDate / SoHistory） |
| `DB/NicoranHistory.db` | `NiCORAN_HISTORY` | 集計履歴（History / LastResult / LastResultInfo） |
| `DB/ApiXML.db` | — | NicoApi キャッシュ（NicovideoThumb） |
| `DB/Dailylog.db` | — | 中間集計の日別キャッシュ（Dailylog） |
| `LogSnapshot{yyyyMMdd}.db` | `LOG_SNAPSHOT` | スナップショット DB（Ranking / DBVersion）。nicorank_SnapShot が日次作成 |

### Ranking テーブル（LogOfficial.db・Issue #31）

列: `ID`（動画ID）/ `集計日`（INTEGER・yyyyMMdd）/ `再生数` / `コメント数` / `マイリスト数` / `いいね数` / `人気のタグ`（JSON文字列）
- 集計日は主キーの一部（同一動画の日別履歴を持つ）
- いいね数は ALTER TABLE で自動追加される（ない場合のみ）
- 直近の保持期間分だけ残し、それより古い日は日次更新時に削除する（境界当日は残す）。境界はDB内の最新集計日を起点にさかのぼって決める
- `集計日` の索引を持ち、日付削除に使う

### SoHistory テーブル（LogOfficial.db・Issue #31）

列: `ID`（so動画ID・主キー）/ `集計日`（INTEGER・yyyyMMdd）/ `再生数` / `コメント数` / `マイリスト数` / `いいね数`
- `Ranking` から消えた行のうち最新のものだけ保持する差分元。消す直前に拾い、入っている日付より新しい消去行だけ置き換える。当日分は `Ranking` に残るため拾わない
- 日次更新時に消去行を拾い、Ver1移行時に保持境界より古い行の最新を初期退避する（境界当日以降は退避しない）

### Movie テーブル（LogOfficial.db・Issue #31で廃止）

- Ver1移行で `DROP TABLE IF EXISTS` により廃止する。読み手（`GenreAnalyze`）は呼出元なし、日次更新での書込みも行わない
- 廃止後に表が残っていても読み書きされない

### RankingDate テーブル（LogOfficial.db）

`集計日` / `Ver` 等。メンテナンス日判定（`CheckMaintananceDay`）に使用。初期値 20190610。

### 過去ランキングの取得不可日とデータなしマーカー（Issue #53）

- `UpdateOfficialRankingDB()` は `RankingDate` の最大集計日+1 から今日までを日別に取得し、次の4区分で扱う。
  - **成功**: daily が取得でき、1件以上ある → 他のtermは取れた分だけマージして `Ranking` に登録
  - **データなし（マーカー）**: `daily/{yyyy-MM-dd}/file_name_list.json` が 200 かつ `[]` → メンテナンス日として `RankingDate` に登録し、続行する（当日でも同じ）
  - **未提供（404）**: 当日以降なら登録せずスキップして集計を続行する（後から公開されたデータを取り込めるようにするため）。過去日なら確認ダイアログを出し、OK=メンテナンス日として登録して続行、キャンセル=中断する
  - **失敗**: 通信エラー・5xx・タイムアウト・200だが0件 → メンテナンス日と誤認せず中断する
- daily が取れていない日は、total 等にデータがあっても登録しない。total だけ登録すると累積値と日別値が混ざるうえ、`RankingDate` が進んで daily を二度と取得できなくなるためである。
- daily が取れていれば、total/weekly/monthly は取れた分だけマージする（部分データを許容）。total の欠落は翌日以降の累積データで実質補完されるが、weekly（月曜のみ）・monthly（1日のみ）が欠落した場合は自動では回収されない。
- 404 は再試行しない（`InternetUtil.TxtDownLoad` の `retryOnNotFound: false`）。404 からの自動メンテナンス判定は行わない。
- マーカーは daily の1ファイルでよい。daily が `[]` なら total/weekly/monthly は取得しない。
- 空の `file_name_list.json` を置くのは oldlog の役割。oldlog は約1時間リトライしても全term失敗（exit 2）したときだけ、対象termの日付フォルダへ `[]` を配置する。部分失敗（exit 0）では置かない。既存データがあるフォルダは上書きしない。`/folderappend` 付きの検証実行では本番パスへの誤登録を避けるため置かない。

### DB構成バージョン管理（Issue #28）

- 対象は `LogOfficial.db` / `NicoranHistory.db` の2DBのみ（ニコ動仕様変更で構成が変わり得るDB）。各DBに `DBVersion` テーブル（`Ver` INTEGER）を持ち、旧DB（テーブルなし）はVer0扱いとする
- 集計開始時（`frmMainSyukei.AnalyzeAsync`・DBオープン直後・公式DB更新前）に `DbMigrationCoordinator` が各DB担当クラスに更新を指示する。1件でも失敗したら集計を中断する
- Ver0の内容：いいね列追加＋旧SP種別行の削除（`LastResult` / `LastResultInfo`。旧SP集計の残骸。SPはCSV経路でDBを使わない）＋JSON列DROP＋VACUUM。DROP失敗時はフォールバックなしで集計中断する
- Ver1の内容（LogOfficialのみ。現行バージョンは1）：SoHistory作成＋保持境界より古い行の最新を初期退避（条件付き置換で冪等）＋境界以降の混入行清掃＋古いRanking削除＋Movie廃止＋初回のみVACUUM。以後は日次更新時にprune駆動で維持する（VACUUMなし）
- `Dailylog.db` / `ApiXML.db` はキャッシュ扱い（最悪作り直し）のためバージョン管理の対象外とする
- `result_DB登録用(UTF8).json` の FavoriteTag は見直しなし（全件仕様を維持）

### Dailylog テーブル（Dailylog.db）

中間集計用の日別集計結果。`集計日` / `種別` 等。いいね関連フィールドが無ければ ALTER TABLE で自動追加。

### History / LastResult / LastResultInfo（NicoranHistory.db）

- `History`: 動画ごとの過去ランクイン履歴（長期動画判定の材料）
- `LastResult`: 前回の集計結果（種別=モード名、集計日。JSON列はVer0移行でDROP済み。読み側は総合ランク・ポイントのみ参照のため動作不変）
- `LastResultInfo`: 前回集計時の設定 XML（`Config.GetXMLString()`）
- `DBVersion`: DB構成バージョン（`Ver` INTEGER。旧DBはテーブルなし→Ver0扱い。初回更新時にVer=0で1行追加。以後の構成変更時は+1）

### SnapShot DB（LogSnapshot{yyyyMMdd}.db）

- `Ranking`（ID 主キー / 再生数 / コメント数 / マイリスト数 / いいね数）— `INSERT OR IGNORE` で追記
- `DBVersion`（集計日 / Ver 1.0.1.0）

### 手動DB最適化（メンテナンスタブ・Issue #32）

- メンテナンスタブの「DBの最適化を実行」で、チェックされたDBを壁打ち準拠の手順で最適化する。順序はDROP→DELETE→VACUUM
- `DB/ApiXML.db`：未使用の `IDConvert` を `DROP TABLE IF EXISTS` で落とし、`NicovideoThumb` の1年以上未更新行（`取得日 < 1年前`）を削除してからVACUUMする。削除行は再取得で自己回復する
- `DB/Dailylog.db`：中間集計の日別キャッシュを全行削除してからVACUUMする（`DROP TABLE`禁止。本番コードに`CREATE`経路がないため。再集計で自己回復する）
- `DB/NicoranHistory.db`：`LastResult` のWeekly・総合ランク1001位以下・1年以上前（`集計日 <= 1年前`）だけ削除してからVACUUMする。SP削除はしない（Ver0移行で削除済み）。`LastResultInfo`には触れない
- `DB/LogOfficial.db`：VACUUMのみ（#31の日次pruneと住み分け）
- 1年前境界は実行日起点のローリング計算（yyyyMMdd整数比較）。1000位ちょうどは残し、1年前当日を含む
- ファイル不在のDBはスキップし、サイズ欄に「なし」と出す（Dailylog.db等は未実行モードでは存在しないのが正常のため、失敗にしない）
- 実行前後のサイズ欄には `.db` 本体のみのサイズを出す（`-wal` / `-shm` の合算はしない。接続クローズ時のチェックポイント後に測るため前後比較が成立する）
- prune＋VACUUMの失敗時はそのDBだけ「失敗」とし、残りを続ける。理由は `nicorankerr.log` に残し、最後に件数サマリを通知する
- 数十分かかりうるため非同期で実行し、実行中は実行系ボタン（最適化・各集計）を無効化する（集計との同時実行によるDBロック競合を防ぐ。VACUUM自体は原子性があるため、最悪でも失敗に留まり破損しない）
- 実行ログは集計タブと同様にコンソール側へ出す（タブ内にログ欄は持たない）

### ベースラインDB配布と不在時自動取得（Issue #36）

- 配布するのは `LogOfficial.db`（Ver1・直近1年＋SoHistory）と `NicoranHistory.db`（全期間）の2種。DBごとにzip分離する（部分欠損対応の所有分離を守るため）。`ApiXML.db`・`Dailylog.db` はキャッシュ扱いのため配布しない
- 配布場所は NAS の Web 公開配下（`\\ds224\web\nicorank\baseline\` → `https://2daime.myds.me/nicorank/baseline/`）。最新ポインタは `baseline.json`（UTF-8。日付・ファイル名・サイズ・sha256を必須とし、配布スクリプト `tools/make-baseline.ps1` が自動作成する）。zip名は固定（`LogOfficial.zip`／`NicoranHistory.zip`）とし、改名作業はしない。日付は `baseline.json` の中にだけ持つ。更新は3〜6か月ごと、単一最新の運用とし世代は残さない（世代を残したい場合は人間が事前に退避する）
- 配布スクリプトは配布フォルダに置いたまま使う（出力はスクリプト自身の場所、DBフォルダは `-DbDir` で指定し省略時はカレント。実行場所に依存させないため。2GB級の圧縮中は進捗バーを出さず開始と完了だけ表示する）
- 参照先は `nicorank.xml` の `SYSTEM/URL_BASELINE`（任意。なければ `https://2daime.myds.me/nicorank/baseline/baseline.json` を使う）
- 集計開始時（`RankingHistory.Open` の前）に本地の不足を検出したら自動取得する。不在の DB だけ落とし、サイズ・sha256 照合後に展開して `DB/` へ配置し、`EnsureMigrated()` へ進む。既存環境の DB は置き換えない。取得失敗時は中断する（fail-fast 維持）
- `ApiXML.db` がなければ空ファイル＋`NicovideoThumb` 表確保、`Dailylog.db` がなければ空ファイル＋`Dailylog` 表確保を行い、集計を続ける（キャッシュのため中断しない）
- 案内表示は `StatusLog`、詳細は `ErrLog` に出す（§7 の経路分離に従う）

### 集計抜けチェックとベースライン復旧（Issue #45）

- 担当制で自分の担当週だけ集計する運用のため、長期の空きで長期動画判定（`History` の連続記録）が切れても気づけない問題がある。短期の空きは前回順位で気づけるが、長期の空きは前回順位の集計しなおしでは直せないため、システム側で検出と復旧フォローを用意する
- 抜けの判定材料は `NicoranHistory.db` の `LastResult（種別=Weekly）` の `集計日` 一覧とする（集計実行の存在証明として最も直接的だから）。`LogOfficial.Ranking` は公式取得の記録であり自前の集計実行とは一致しない場合があるため副資料に留める
- 期待週は直近の月曜日から過去3か月分（約13週・定数 `WeeklyGapChecker.DefaultLookbackWeeks`）の月曜日とする。チェックボックスONでは直近1年分（52週・定数 `WeeklyGapChecker.YearLookbackWeeks`）に広げる。1年より古い抜けは `LogOfficial` の1年保持の関係で再集計も復旧も効かず、検出だけしても対処不能になるため、全期間モードは持たない。なお52週の走査幅は357日のため、境界の1週は対象外になり得る
- `LogOfficial.db` の `RankingDate` でメンテと記録された週は期待週から除外する（集計不能が正常だから）。メンテ週に週刊モードが中間ロジックで代替した場合は `ModeFactoryWeekly.CreateHistory()` が `ResultHistory(Weekly)` を返すため `LastResult` が残り、抜けにならない。土日の中間タブ（`ModeFactoryTyukan`）は `CreateHistory()` が null で `LastResult` を残さないが、期待週（月曜）とは別物のため対象外とする
- UIは手動と自動の両方を用意する。メンテナンスタブの「抜けをチェック」ボタン（1年オプション付き）が先行し、週刊集計開始時の自動警告（抜けあり時に続行／中止ダイアログ）を追加する。自動警告は週刊モードのみ（抜けの害が週刊に限られるため）。集計対象日は抜けに数えない（対象週の結果はこの実行で初めて書かれるため、数えると毎回必ず警告になる）。確認不能時（DB不在等）は集計を止めない（DB不在は #36 の自動取得で解消できる正常系であり、初回利用者が詰むため）
- 抜け週リスト（例：2026-09-21）は `StatusLog` とダイアログの両方に出す（長期判定の欠けは画面上では気づきにくいため日付の列挙が必須だから）
- ベースラインDBによる復旧はメンテタブの「ベースラインDBで復旧...」ボタンから行う。復旧対象は `NicoranHistory.db` のみである（`LogOfficial.db` は毎回の日次更新で自己回復するため対象外）。配布日を確認後に既存DBを `DB/backup/<yyyyMMdd_HHmmss>/元名` へ自動退避（`-wal`／`-shm` があれば一緒に運ぶ）してから上書きする（誤上書きで最新の自前集計を消す事故を防ぐため）。サイズ・sha256 照合は #36 と同一
- 配布中のベースラインが本地より古い場合（配布日 < 本地の `LastResult(Weekly)` 最大日）は警告して中断する（必須仕様。古い配布を被せると逆に抜けを増やすから）。上書き前には一時展開したDBの内容日でも比較する（manifest の日付は梱包日のため、休止後の梱包では内容だけ古くなる場合がある）。内容が読めない場合も中断する。本地の最新日が確認できない場合（表なし・破損等）も安全側に倒して中断する。ベースライン自体が古い場合は回収集計している人に相談する人間運用でカバーする

### アプリ自動更新の確認と適用（Issue #47）

- 手作業上書きによる `lib/` 欠け事故を構造で防ぐ。第一段は通知＋ワンクリックの任意適用とし、月曜直前の強制更新はしない（強制更新は集計事故になるため）。互換断絶版の必須化は将来Issueへ分離する
- 検出は NAS 上の `version.json` を参照する。GitHub API を叩かないためレート制限の心配がなく、公開の一時停止や段階展開も `version.json` の更新有無で制御できる。`version.json` は `schema`（形式版数）＋`apps.nicorank2019`（`tag`／比較専用の数値 `version`／完全URL `url`／`sha256`／`size`／詳細リンク `notes`）を持つ。updater 側に組み立てロジックを持たせない（URL もハッシュも全部書く）。将来の命名変更で更新機構自体が壊れるためである。`url` は http／https に加え file を許す（NAS・GitHub 配置前のローカル検証のため。照合は適用される）
- `schema` が対応上限を超える場合は未知の形式として更新せず旧版のまま動かす。更新要否の判定には `schema` を使わない
- 版数比較は `version` の数値形式だけに寄せる（`System.Version` で比較。タグ文字列の大小比較は将来の命名変更で壊れるため）。exe 側にも同じ形式の版数を刻む（Assembly。`version.json` の `2026.10.03` に対し `2026.10.3.0`）
- 確認は起動時に行い、最終確認から24時間未満なら再取得しない（起動のたびに待たせないため）。日付比較はJST日に寄せる。取得は更新確認専用の短いリトライ（3回・5秒タイムアウト）とし、InternetUtil の20回再試行は使わない（起動時・ボタン操作で数分待たせないため。一過性の失敗は次回確認で拾う）。確認不能時（取得失敗・解析失敗・未知形式）は黙って旧版のまま動かす
- 同一版の再通知は1日1回までとする（最終確認日の記録で実現する。翌日は再通知する）。記録は `%TEMP%/nicorank2019_update_check.json`（最終確認JST日＋最終通知版）に置く。削除・クリアされても確認し直すだけで安全であり、カレントを汚さないためである
- 参照先は `nicorank.xml` の `SYSTEM/URL_APPUPDATE`（任意。なければ `https://2daime.myds.me/nicorank/update/version.json` を使う）
- メンテナンスタブの「更新を確認」ボタンでは間引きを無視して必ず取得する。押したのに何も起きない操作にしないためである
- 更新案内ダイアログは新版の版数・サイズ・詳細リンクを示し、今すぐ更新か後でかを選ぶ。ダイアログ表示後は通知済み版を記録する
- 適用は分離 updater（`nicorankUpdater.exe`。本体 zip に同梱）に置換させる。本体が更新を検出→updater を起動→本体終了→updater が待機・置換・再起動する。置換前は旧版を退避する（`backup/<yyyyMMdd_HHmmss>/`。#45 の DB 退避と同型）。置換に失敗した場合は退避先から自動復元し、新旧混成を残さない。自動復元は旧版ファイルの復元であり、配布にしか存在しない新規ファイルは残り得る。復元も失敗した場合のみ退避先からの手動復元を案内する。置換対象は exe・config・`lib/` 一式とし、部分欠けを構造的に起こせなくする。updater 自身の置換は対象外とする（実行中の自分は置換できないため。別Issueで対応）。集計・最適化の実行中は適用しない（実行中プロセスを殺さないため）
- `size`・`sha256` 照合は #36 と同一。照合失敗時は旧版のまま残す

### SQLite 接続設定（SQLiteCtrl.Open）

- 接続文字列: `Pooling=False` / `JournalMode=Wal` / `DefaultTimeout=30`
- PRAGMA: `journal_mode=WAL` / `synchronous=NORMAL` / `temp_store=MEMORY` / `cache_size=-8000`
- PRAGMA 設定失敗時も接続は継続（グレースフルフォールバック）

---

## 5. API 仕様

### NicoApi（nicorankLib/api/NicoApi.cs）

- `https://ext.nicovideo.jp/api/getthumbinfo/` — 動画情報 XML 取得。キャッシュは `DB/ApiXML.db` の `NicovideoThumb`（取得日ごとに管理）。同一IDは最新の行を読む
- `GetUserInfo` / `GetMovieInfo` は表示補完だけを行い、取得失敗・Status非ok・行なしでも除外（`isDelete`）せず集計を続ける（Issue #40）
- 週刊の日付フォルダには oldlog が用意した `ApiXML.db` が置かれる。2019側は `ApiXmlCacheImporter` で取り込む（新しい取得日だけ置き換え。失敗時は本地継続）
- `https://api.ce.nicovideo.jp/nicoapi/v1/video.info?v=` — video.info（現在 `convertMovieID` は未使用）
- 取得は `Parallel.ForEach`（`Config.ThreadMax` 並列）。失敗時は**全スレッド一時停止 + 指数バックオフ**（403 対策。後述の pitfalls 参照）

### スナップショット API（nicorankLib/SnapShot/SnapShotAnalyze.cs）

- 公式ガイド: https://site.nicovideo.jp/search-api-docs/snapshot（2026-12-03 時点の仕様を反映）
- エンドポイント: `https://snapshot.search.nicovideo.jp/api/v2/snapshot/video/contents/search`
- **リクエスト形式は GET クエリパラメータのみ**（JSON ボディの POST は公式仕様に存在しない）
- データ更新は毎日 AM5:00（JST）。切り替え日時は `https://snapshot.search.nicovideo.jp/api/v2/snapshot/version` で取得可能

**クエリパラメータ**

| パラメータ | 必須 | 説明 |
|---|---|---|
| `q` | 必須 | 検索キーワード。**空文字でも可**（キーワード無し検索。`q=` 自体の省略は不可） |
| `targets` | 条件付き | キーワード検索対象フィールド（カンマ区切り）。キーワード無し検索では省略可 |
| `fields` | 任意 | レスポンスに含めるフィールド（カンマ区切り）。例: `contentId,title,viewCounter` |
| `filters` | 任意 | 絞り込み条件。ブラケット記法: `filters[field][gte]=val` / `filters[field][lt]=val` / `filters[field][0]=val`（一致） |
| `jsonFilter` | 任意 | OR/AND/NOT の入れ子など複雑な条件に使用。**URL エンコードした JSON 文字列**を渡す（JSON 構造は `{type: equal/range/or/and/not, ...}`） |
| `_sort` | 必須 | ソート順。`-viewCounter` など方向記号 + フィールド名 |
| `_offset` | 任意 | 取得オフセット。**最大 100,000** |
| `_limit` | 任意 | 取得件数。**最大 100** |
| `_context` | 必須 | サービス/アプリケーション名（最大 40 文字） |

**レスポンス**: `meta.status`（200 成功）・`meta.totalCount`（ヒット件数）・`data[]`。`status: 400` はパラメータ不正、`429` は同一IPからの同時リクエスト数超過（`TOO_MANY_REQUESTS`。待機して再試行）、`503` は高負荷/メンテ（5 分以上間隔を空けてリトライ）

**利用上の注意**

- **User-Agent にサービス名/アプリケーション名の指定が必須**
- **同一IPアドレスからの同時リクエスト数が制限され、超過時は HTTP 429 が返る。リクエストは並列にせず、前のリクエストのレスポンスを受け取ってから次のリクエストを送る**（2026/12/03 の仕様変更）
- 繰り返しリクエスト時は前回レスポンス時間と同等の待機を推奨
- 検索に 1 秒以上かかる場合はフィルタで分割して取得する

**本プログラムの実装**

- `SnapShotRequest`（型付きリクエスト）で URL 生成。キーは公式のブラケット記法のまま、値は `EscapeDataString` でエンコード。必須の `_context`（`WeeklyNicoranProgram`）を送信
- 1000再生以上フィルタ（直近1年以外）。5万件を超える期間は 1日ずつ狭めて再取得
- 100件ページングを **直列**で取得（offset昇順・重複なし）。`":null"` は `":0"` に置換してからデシリアライズ（カウンタが `long` 直結のため置換が必須。回帰テストで担保。Issue #19 で検証済み）
- HTTP 429 は `Retry-After` を優先し、無ければ5秒起点の指数バックオフ（上限60秒）で最大5回試行する（429検知後、再試行を含めて合計5回）。HTTP 200 + `meta.status=429` も本文層で同じポリシーの有界リトライを行う。`errorCode=TOO_MANY_REQUESTS` はログでの特定用で、リトライ判定は `meta.status` 非200で行う（Issue #57）
- ページ取得の最終失敗は `AnalyzeRank` から `false` を返して `SnapController` が中断する（CLIは終了コード2）。部分DBは削除せず残すが、不完全であることをログに明記して再実行を促す。無限ループや無言のデータ欠落は行わない

### スナップショット API の更新チェック（Issue #38）

- データ更新は毎日 AM5:00（JST）時点だが参照可能になる時刻は後ろ倒し傾向のため、取得前に `https://snapshot.search.nicovideo.jp/api/v2/snapshot/version` の `last_modified` で更新有無を判定する
- 判定: `last_modified` のJST日付 == 実行日のJST日付 → 更新済み。両方をJSTに寄せて比べる（NASのTZがJSTでない場合の日付境界ずれを防ぐ）。取得失敗・パース失敗は「確認不能」
- 取得開始時に `last_modified` の生値と判定結果を `StatusLog` に出力する（CLIではNASメールの実行ログに残り、更新時刻と9時タスクとの余裕を追跡できる）
- WinForm（`Form1`）: 未更新時はOK/キャンセル確認ダイアログ（実行日 `YYYY/MM/DD`＋`last_modified` の `YYYY/MM/DD HH:mm` を表示）。キャンセルは取得せず終了、OKは取得。確認不能時はエラーダイアログで中断
- CLI（`nicorank_SnapShot.Cli` のみ。Windowsコンソールモードは対象外）: 未更新／確認不能の間は5分ごとに最大1時間リトライ（簡易待機でよく精度不要。毎回ログ出力）。リトライ中に更新検知したら通常通り取得（終了コード0）。1時間待っても更新なしなら取得せず終了コード2（`SnapShotDB.InitilizeDB` には触れない。DBエラーではなくリトライタイムアウトであることを `nicorankerr.log` に記録し、NASのエラーメールで9時枠見直しのトリガーにする）
- 実測（2026-09-20〜23・versionと実データ件数の同時測定）: 切替時刻は 07:08／07:14／07:09／07:07 と日々バラつく（単調な長期化ではない）。いずれも実データの可視化ステップと一致し、`last_modified` は信用できる。将来の遅延判断の比較基準にする

### ニコ動 nvapi（nicorank_oldlog/RankAPI/NicoRankiApi.cs）

- `nvapi.nicovideo.jp` — ジャンル/定番/トレンドタグのランキング取得。user_session クッキー + UA 付与
- クエリは辞書受け＋エンコードで組み立て（`_frontendId` 自動付与）。`tag` は `term=24h/hour` の場合のみ送信（公式仕様の制約）
- ページングは hasNext まで最大 20 ページ
- **API 仕様は koizuka 氏の公開メモを参照**（ニコニコ動画 ランキングAPI仕様）:
  - https://gist.github.com/koizuka/2c927c36504cde2f70685e361f9a4678
  - 共通仕様の要点: User-Agent（自身のツール名を識別可能な形で指定）・`user_session` クッキー・クエリパラメータ `_frontendId=6` が必須
  - **user_session クッキーの実態（メモの記述は正確ではない）**: 認証は「R18 コンテンツの取得」にのみ必要（正確には、R18 表示を設定で有効にしているアカウントでの認証が必要）。R18 以外のランキングは認証なしでも取得できる。

### nicorank_oldlog の障害時リトライと終了コード（Issue #51）

- ニコ動 API の 503 等で取得に失敗した場合、**5 分間隔・最大 1 時間**で再試行する（公式ガイドの「503 は 5 分以上空けてリトライ」と定期タスク 1 枠に合わせる）。値は `nicorankLib/Util/RetryPoller.cs` の `RetryInterval` / `Timeout`。
- 予算の起点は**その実行で最初に失敗した時点**。実行開始から数えないのは、週刊の更新待ちのように正常系で長時間かかる処理の後でも、障害には 1 時間の猶予を与えるため。ジャンル一覧取得とランキング取得で**1 つの予算を共有**する（それぞれ 1 時間だと最悪 2 時間になるため）。
- リトライは **term（daily/weekly/monthly/total）単位**。成功済みの term は再取得しない（週刊の `ApiXML.db` 約 26000 件の再取得を避ける）。再試行のたびに `RankApi2Json` を作り直す（`RankApi2JsonDaily` のトレンドタグ展開でジャンル一覧が重複しないようにするため）。
- term の成功判定は「取得データがあり、全てのファイルを書き込めたか」。`SaveOldRankingData` の書き込み失敗は失敗として扱う。
- API エラー（`result == false`）で取得できなかったカテゴリは数えて、term 終了時に `StatusLog` と `nicorankerr.log` へ要約を残す。ヒット 0 件は API 正常なので失敗に数えない（空のトレンドタグで誤検知しないため）。
- 終了コード: 0=成功（部分取得の警告を含む）/ 1=config.json・cookie.txt 不在 / 2=エラー。
  - 2 になるのは「ジャンル一覧が 1 時間復旧しない」「全 term が 1 時間リトライしてもデータを保存できない」「取得対象の term が 0 件（引数不正）」。
  - **部分失敗は 0 のまま**とする（ユーザー判断）。1 カテゴリの一時的な失敗で NAS のエラーメールを出し続けないため。欠損は実行ログと `nicorankerr.log` の要約で確認する。全 term が失敗したときだけ 2 にして NAS のエラーメールを出す。
  - 予期しない例外（実装不具合など）はリトライせず即 2。取得失敗は各 API 実装が `false` を返す契約であり、例外まで 1 時間リトライするとバグを隠すため。
  - リトライしても直らない失敗（`lastweekly_all.json` / `lastmonthly_all.json` の書式不正、保存先の権限不良など）も「失敗」として扱うため、約 1 時間リトライした後に 2 になる。外部障害の復旧待ちと同じ扱いにしているのは、失敗の種類をコード側で確実に見分ける手段がなく、誤って早期に打ち切ると一時的な障害を欠損として確定させてしまうためである。
- 週刊/月次の「更新待ち」5 分ポーリング（正常系の待機）はこのリトライの対象外で、従来どおり。上限がない件は Issue #52 で扱う。
- 全 term 失敗（exit 2）またはジャンル一覧の復旧失敗時は、対象 term の日付フォルダへ空の `file_name_list.json`（`[]`）を配置する（Issue #53）。nicorank2019 はこれをメンテナンス日の明示マーカーとして扱う。部分失敗（exit 0）では配置しない。

### 過去ランキング JSON（自前運用の互換サイト）

- `Config.URL_JSON_TARGET` で指定したベース URL の `{0}/{1}/file_name_list.json`（`{0}`=種別、`{1}`=日付）でジャンル一覧を取得し、ジャンル別 JSON を並列ダウンロード
- 取得元は自前運用の互換サイト（個人 NAS 上。URL は公開しない）
- 種別: daily / weekly / monthly / total
- `file_name_list.json` が 200 かつ `[]` の日は「データなし（メンテナンス）」の明示マーカーとして扱う（Issue #53）。404 は未提供として扱い、自動ではメンテナンス日にしない

---

## 6. 移行仕様（実施済み 2026-08-29）

> タスクは `docs/tasks.md` の「SQLite ライブラリ移行」を参照。Microsoft.Data.Sqlite 10.0.11 + SQLitePCLRaw 2.1.12 への移行で本仕様を満たすことを検証済み（`dotnet test` 69件 PASS、`lib` 集約で `e_sqlite3` は `bin/lib/runtimes` に配置）。

### System.Data.SQLite → Microsoft.Data.Sqlite 移行

- nicorankLib の全 SQLite アクセスは System.Data.SQLite から Microsoft.Data.Sqlite に移行しなければならない。移行後も既存の全機能・振る舞いが維持されること。
- **ビルド成功**: 全ファイルの置き換え完了後、ビルドエラーが発生しないこと。
- **PRAGMA 維持**: `SQLiteCtrl.Open()` で `PRAGMA journal_mode = WAL` / `synchronous = NORMAL` / `temp_store = MEMORY` / `cache_size = -8000` が従来通り実行されること。
- **接続文字列**: `Data Source=<dbFilePath>;Pooling=False;Default Timeout=30` の単純な接続文字列を使用し、`SqliteConnectionStringBuilder` に依存しないこと。
- **パラメータ再利用**: `SqliteParameter` はループ外で一度生成し、ループ内では `.Value` プロパティのみを更新すること（10,000件以上の大量データ挿入時も新たな `AddWithValue` 呼び出しを行わないこと）。
- **プロジェクト設定**: nicorankLib.csproj / packages.config / app.config の各設定ファイルを移行に合わせて更新すること（Reference 置換、パッケージ置換、DbProviderFactories 削除）。

---

## 7. 表示・ログの経路（Issue #43）

ライブラリ層（nicorankLib・oldlog/RankAPI）は直接Consoleに書かず、表示は `StatusLog`・記録は `ErrLog` 経由にする。WinForm呼び出し・Linux CLI運用・ログリダイレクト時の振る舞いを一定にするため。

- 進捗・状態通知・成否報告（取得中・検出・保存しました・リトライします・集計終了・ログインチェック結果）は `StatusLog` へ出す。各エントリポイントの受け手（コンソール／TextBox）が描画するため、文面は変えず経路だけ寄せる
- 例外の詳細は `ErrLog`（`nicorankerr.log`）へ残す。呼び出し側が黙って `false` を返す経路ではコンソールの可視性が失われるため、その場合に限り `StatusLog` との両書きにする
- CLIの使い方表示（`--help`）と終了コード規約（0=成功／1=設定不在／2=エラー）は変えない。使い方表示はログではなく引数応答であり、受け手の有無に依存させないため
- `UIConfig.GetWch` は常時既定値を返し、入力待ち（`Console.ReadLine`）しない。非コンソール環境でのブロックを防ぐため
