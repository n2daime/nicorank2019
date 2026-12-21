using nicorank2019.frm;
using nicorankLib.Analyze.Json;
using nicorankLib.Analyze.model;
using nicorankLib.Analyze.Official;
using nicorankLib.Common;
using nicorankLib.Factory;
using nicorankLib.output;
using nicorankLib.Util;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace nicorank2019.frm
{
    public partial class frmMain
    {

        /// <summary>
        /// 集計モードを選択する
        /// </summary>
        private void SelectMode()
        {
            var config = Config.GetInstance();
            config.IsSP = false;
            if (rbWeekly.Checked)
            {
                this.dtPAnalyzeDay.Enabled = true;
                this.dtPLastweekDay.Enabled = true;
            }
            else if (rbTyukan.Checked)
            {
                this.dtPAnalyzeDay.Enabled = false;
                this.dtPLastweekDay.Enabled = true;
                // 中間集計の先週基準日はカレンダー上の今日より前の直近月曜。
                // 当日分の更新有無で日付を変えずに済む（月曜未明でも前週の月曜になる。Issue #59）
                SetAnalyzeDayPickerSilently(dtPLastweekDay, OldlogDateResolver.GetMondayBefore(DateTime.Today));
                _weeklyBaseManual = false;
            }
            else if (rbSP.Checked)
            {
                this.dtPAnalyzeDay.Enabled = false;
                this.dtPLastweekDay.Enabled = false;

                config.IsSP = true;
            }
            else
            {
                //サポートしていない
                return;
            }
            LoadPointCalcPanel();

            panelSP.Enabled = config.IsSP;
            // 仮集計チェックの状態を欄の有効・無効へ反映する（SP⇔他モードの切替でも見た目を揃える）
            UpdateSPKariControls();
            // 中間リアルタイム集計は中間モードのときだけ有効にする（既定はOFF）
            chkTyukanRealtime.Enabled = rbTyukan.Checked;

            SetEnableAnalyzeDay();

            // 週刊は選択時に実際の公開状況を確認し、未更新なら前週へフォールバックする（Issue #59）。
            // UIスレッドをブロックしないよう非同期で行い、結果は await 復帰後に UI スレッドで反映する。
            if (rbWeekly.Checked)
            {
                _ = RefreshWeeklyTargetAsync(forExecution: false);
            }

            // モード切替で中間になった場合は画像DLを無効化する（Issue #56）。
            UpdateImageDownloadButtons();

        }

        /// <summary>
        /// 週間ランキングの公開状況を確認し、集計日と先週基準日を更新する（Issue #59）。
        /// 自動選択中はカレンダー上の今日以前の直近月曜、手動選択中は選択中の月曜を候補にし、
        /// file_name_list.json が 404 なら1週前へフォールバックする。
        /// </summary>
        /// <param name="forExecution">集計ボタン押下時なら true。確認不能時にダイアログを出して中断する</param>
        /// <returns>集計を続行してよければ true</returns>
        private async Task<bool> RefreshWeeklyTargetAsync(bool forExecution)
        {
            if (!rbWeekly.Checked)
            {
                return true;
            }

            int version = ++_weeklyDateResolveVersion;
            DateTime candidateDate = _weeklyTargetManual ? dtPAnalyzeDay.Value.Date : DateTime.Today;
            if (forExecution)
            {
                StatusLog.WriteLine("週間ランキングの更新状況を確認しています...");
            }

            WeeklyTargetResolution resolution;
            try
            {
                resolution = await Task.Run(() =>
                    OldlogDateResolver.ResolveWeeklyTarget(
                        candidateDate,
                        d => new OldlogAvailabilityChecker().CheckWeekly(d)));
            }
            catch (Exception ex)
            {
                resolution = new WeeklyTargetResolution
                {
                    Success = false,
                    ErrorDetail = $"更新確認で例外が発生しました（{ex.Message}）",
                };
            }

            if (version != _weeklyDateResolveVersion)
            {
                // 新しい確認に置き換えられた。集計実行側は新しい方に任せて中断する
                if (forExecution)
                {
                    StatusLog.WriteLine("週間ランキングの更新確認が別の確認に置き換えられたため、集計を中断しました。再実行してください。");
                }
                return !forExecution;
            }
            if (IsDisposed || Disposing)
            {
                return true;
            }
            if (!rbWeekly.Checked)
            {
                // 実行中にモードが変わっていたら、週間以外のモードで続行させない
                return !forExecution;
            }
            if (!resolution.Success)
            {
                string message = "週間ランキングの更新状況を確認できませんでした: " + resolution.ErrorDetail;
                StatusLog.WriteLine(message);
                if (forExecution)
                {
                    ErrLog.GetInstance().Write(message);
                    MessageBox.Show(
                        message + "\n時間をおいて再実行してください。",
                        "週間ランキング確認エラー",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return false;
                }
                // モード選択時の確認失敗ではモーダルを出さず、押下時に再確認する
                return true;
            }

            if (resolution.FellBack)
            {
                // モード選択時も日付が前週へ変わる理由を残す（実行時は集計前の確認案内として出す）
                StatusLog.WriteLine(resolution.Message);
                if (_weeklyTargetManual)
                {
                    // 手動選択した月曜が未公開で前週へ書き換わった場合は、公開後の再実行で
                    // 当月曜へ自動追従できるよう自動選択へ戻す。公開済みの過去週を選んだ場合は
                    // FellBack にならないため手動選択のまま尊重される。
                    _weeklyTargetManual = false;
                }
            }
            ApplyWeeklyTarget(resolution.TargetDay);
            return true;
        }

        /// <summary>
        /// 解決した週間集計日に日付ピッカーを合わせる。
        /// 先週基準日は手動指定が無ければ「対象月曜の前の月曜」に連動させ、手動指定時も対象日より前へ正規化する。
        /// </summary>
        private void ApplyWeeklyTarget(DateTime targetDay)
        {
            DateTime baseDay = _weeklyBaseManual
                ? OldlogDateResolver.NormalizeMondayBefore(dtPLastweekDay.Value, targetDay)
                : OldlogDateResolver.GetMondayBefore(targetDay);
            SetAnalyzeDayPickerSilently(dtPAnalyzeDay, targetDay);
            SetAnalyzeDayPickerSilently(dtPLastweekDay, baseDay);
        }

        /// <summary>
        /// タグ検索モードを選択する（タグタブ表示時）
        /// </summary>
        private void SelectTagMode()
        {
            var config = Config.GetInstance();
            config.IsSP = false;
            config.IsTagRank = true;
            LoadPointCalcPanel();
            // タグ集計の結果でも画像DLできるため、タブ切替時に状態を反映する（Issue #56）。
            UpdateImageDownloadButtons();
        }

        /// <summary>
        /// 集計タブのモードに戻す（ラジオボタンに従う）
        /// </summary>
        private void SelectSyukeiMode()
        {
            Config.GetInstance().IsTagRank = false;
            SelectMode();
        }

        /// <summary>
        /// ポイント計算パネルの表示値を現在のモード設定から読み込む
        /// </summary>
        private void LoadPointCalcPanel()
        {
            var config = Config.GetInstance();
            tbCalcMylist.Text = config.CalcMyList.ToString();
            tbCalcPlay.Text = config.CalcPlay.ToString();
            tbCalcComment.Text = config.CalcComment.ToString();
            tbCalcLike.Text = config.CalcLike.ToString();

            cmbHoseiMylist.SelectedIndex = config.CalcMyListKind;
            cmbHoseiPlay.SelectedIndex = config.CalcPlayKind;
            cmbHoseiComment.SelectedIndex = config.CalcCommentKind;
            tbHoseiCommentUnderLimit.Text = config.CalcCommentUnderLimit.ToString();
            cmbHoseiPointAll.SelectedIndex = config.CalcPointAllKind;

            tbUserInfoNum.Text = config.UserNum.ToString();
        }

        /// <summary>
        /// ポイント計算パネルの入力値を現在のモード設定に書き戻す
        /// </summary>
        /// <returns>入力値がすべて有効なら true</returns>
        private bool SavePointCalcPanel()
        {
            var config = Config.GetInstance();

            if (!double.TryParse(tbCalcMylist.Text, out double calcMylist)) { return false; }
            if (!double.TryParse(tbCalcPlay.Text, out double calcPlay)) { return false; }
            if (!double.TryParse(tbCalcComment.Text, out double calcComment)) { return false; }
            if (!double.TryParse(tbCalcLike.Text, out double calcLike)) { return false; }
            if (!double.TryParse(tbHoseiCommentUnderLimit.Text, out double underLimit)) { return false; }
            if (!int.TryParse(tbUserInfoNum.Text, out int userNum)) { return false; }
            if (cmbHoseiMylist.SelectedIndex < 0 || cmbHoseiPlay.SelectedIndex < 0
                || cmbHoseiComment.SelectedIndex < 0 || cmbHoseiPointAll.SelectedIndex < 0) { return false; }

            config.CalcMyList = calcMylist;
            config.CalcPlay = calcPlay;
            config.CalcComment = calcComment;
            config.CalcLike = calcLike;

            config.CalcMyListKind = cmbHoseiMylist.SelectedIndex;
            config.CalcPlayKind = cmbHoseiPlay.SelectedIndex;
            config.CalcCommentKind = cmbHoseiComment.SelectedIndex;
            config.CalcCommentUnderLimit = underLimit;
            config.CalcPointAllKind = cmbHoseiPointAll.SelectedIndex;

            config.UserNum = userNum;
            return true;
        }

        /// <summary>
        /// 適切なモードファクトリーを取得する
        /// </summary>
        /// <returns></returns>
        private ModeFactoryBase GetModeFactory()
        {
            // 集計スレッドから呼ばれるためコントロールには触れない。実行ボタンが退避した条件を使う
            if (_tagExecuteContext != null)
            {
                var tagFactory = new ModeFactoryTagRank();
                tagFactory.SetInputFile(
                    _tagExecuteContext.AnalyzeDB
                    ,_tagExecuteContext.BaseDB
                    ,_tagExecuteContext.Query
                    ,_tagExecuteContext.LastResult);
                return tagFactory;
            }
            else if (rbWeekly.Checked)
            {
                var factory = new ModeFactoryWeekly();
                factory.SetTargetTime(dtPAnalyzeDay.Value);
                factory.SeBaseTime(dtPLastweekDay.Value.Date);
                return factory;
            }
            else if (rbTyukan.Checked)
            {
                var factory = new ModeFactoryTyukan();
                factory.SetLastWeekDay(dtPLastweekDay.Value.Date);
                factory.SetUseRealtime(_useTyukanRealtime);
                return factory;
            }
            else if (rbSP.Checked)
            {
                // 条件値（パスと仮集計フラグ）はUIスレッドで退避済みのものだけを使う。
                // モード判定のラジオ自体は従来どおり直読だが、集計中のタブ無効化で切替は封じられている。
                // 退避がない場合は呼び出し経路の不備であり、誤った条件で集計するより中断する。
                var context = _spExecuteContext;
                if (context == null)
                {
                    return null;
                }
                var factory = new ModeFactroySP();
                factory.SetInputFile(
                    context.AnalyzeDB
                    ,context.BaseDB
                    ,context.MovieList
                    ,context.LastResult
                    ,context.UseKariSyukei);
                return factory;
            }
            else
            {
                return null;
            }
        }

        /// <summary>
        /// ランキングを集計する
        /// </summary>
        /// <returns></returns>
        private async Task<bool> AnalyzeAsync()
        {
            _lastAnalyzeFailureDetail = null;
            bool returnVal = true;
            // 失敗理由は集計スレッド内のローカルに退避し、await 復帰後に UI スレッドで使う。
            // ダイアログで「エラーログを確認してください」だけを出さず、原因を表示するため（Issue #59）。
            string failureDetail = null;
            await Task.Run(() =>
            {
                // ベースラインDBの不足時は配布場所から自動取得する（Issue #36）。
                // なぜここか：RankingHistory.Open はファイル不在で失敗し、その後の EnsureMigrated まで到達しないため、
                // 開く前に不足を解消する必要がある。キャッシュDB（ApiXML／Dailylog）の確保も同時に行う。
                // 集計スレッドからコントロールには触れない（取得はネットワークとファイルのみ）。
                // 取得失敗時は明示的に落とす。LogOfficial 不在は後の Open でも止まるが、
                // NicoranHistory 不在（長期判定に効く）の失敗を見逃さないためである（reviewer指摘対応）。
                var baseline = new BaselineDownloader();
                baseline.EnsureCacheFiles();
                if (!baseline.EnsureBaseline())
                {
                    returnVal = false;
                    failureDetail = "ベースラインDBの取得・更新に失敗しました。";
                }
                else
                {
                    using (var history = new RankingHistory())
                    {
                        if (!history.Open())
                        {
                            StatusLog.WriteLine("データベースがOpenできません");
                            returnVal = false;
                            failureDetail = "データベースがOpenできません。";
                        }
                        else
                        {
                            // 集計開始時に各DBの更新確認を指示する（失敗時は中断）
                            var migrationCoordinator = new DbMigrationCoordinator(new List<IDbMigratable>
                            {
                                history,
                                // モードは移行処理に無関係のためWeeklyを仮指定する。将来の移行処理もMode依存禁止
                                new ResultHistory(EAnalyzeMode.Weekly)
                            });
                            if (!migrationCoordinator.EnsureAllAtAnalyzeStart())
                            {
                                returnVal = false;
                                failureDetail = "DBの移行・更新に失敗しました。";
                            }
                            else if (!history.UpdateOfficialRankingDB())
                            {
                                returnVal = false;
                                failureDetail = "公式ランキングDBの更新に失敗しました。";
                            }
                            else
                            {
                                // 前回集計の Factory が残っていれば付け替え前に破棄する。
                                // なぜここか: 同一プロセスでの再集計時に旧接続が積み上がるのが本 Issue の主犯であり、
                                // 付け替え前に閉じることで、失敗経路（CreateAnalyzer 失敗等）でも漏らさないため。
                                // MainFactory の破棄は RankingList に触れないため、出力処理への影響はない。
                                this.MainFactory?.Dispose();
                                this.MainFactory = null;
                                this.MainFactory = GetModeFactory();
                                if (this.MainFactory == null)
                                {
                                    StatusLog.WriteLine("集計モードを特定できません");
                                    returnVal = false;
                                    failureDetail = "集計モードを特定できません。";
                                }
                                else if (!this.MainFactory.CreateAnalyzer())
                                {
                                    StatusLog.WriteLine("集計の準備に失敗しました");
                                    returnVal = false;
                                    failureDetail = "集計の準備に失敗しました。";
                                }
                                else if (!MainFactory.AnalyzeRank())
                                {
                                    returnVal = false;
                                    failureDetail = MainFactory.LastFailureDetail;
                                    if (string.IsNullOrWhiteSpace(failureDetail))
                                    {
                                        failureDetail = "集計処理に失敗しました（詳細はログを確認してください）。";
                                    }
                                }
                                else
                                {
                                    // 失敗時は出力処理へ進まないため、成功ログも成功時だけ出す（Issue #59）
                                    StatusLog.WriteLine("集計成功");
                                }
                            }
                        }
                        history.Close();
                    }
                }

                // 集計終了後に Factory（ひいては Reader 群の接続）を破棄する。成功・失敗・出力中例外のいずれでも実行する。
                // なぜ try-finally か: 出力処理の途中で例外が出ても接続を残さないため。
                // 破棄は RankingAnalyze のみを対象とし、RankingList 自体は残すため出力後の参照に影響しない。
                // 次回集計時の付け替え前にも破棄するため、二重破棄になるが冪等であり問題ない。
                try
                {
                    if (returnVal)
                    {
                        var outputList = new List<OutputBase>()
                        {
                            MainFactory.CreateHistory(),
                            MainFactory.TyokiHantei,
                            MainFactory.CreateNRMRank(),
                            MainFactory.CreateNRMRank1000(),
                            MainFactory.CreateNRMRankED(),
                            MainFactory.CreateOutputCSV(),
                            MainFactory.CreateOutputHTML(),
                            MainFactory.CreateOutputMovieIconGet(),
                            MainFactory.CreateOutputUserIconGet(),
                            MainFactory.CreateOutputWORK(),
                            MainFactory.CreateOutputJson_rankDB()
                         };

                        foreach (var output in outputList)
                        {
                            output?.Execute(MainFactory.RankingList);
                        }
                    }
                }
                finally
                {
                    try
                    {
                        MainFactory?.Dispose();
                    }
                    catch (Exception ex)
                    {
                        ErrLog.GetInstance().Write(ex);
                    }
                }
            });
            _lastAnalyzeFailureDetail = returnVal ? null : failureDetail;
            return returnVal;
        }

    }
}
