using nicorankLib.Util.Text;
using System;
using System.Collections.Generic;

namespace nicorankLib.Analyze.Input
{
    /// <summary>
    /// タグ検索集計から除外するNG動画リスト（Issue #61）。
    /// 1行1動画IDのテキスト/CSVを読み込み、IDの集合にする。
    /// SPの動画IDリスト（SPAnalyze）と同じ正規化（前後空白除去・空行無視）に揃え、
    /// 重複IDは集合で1件にまとめる。大文字小文字は区別する（ニコ動の動画ID表記をそのまま使う）。
    /// </summary>
    public static class NgMovieList
    {
        /// <summary>
        /// ファイルからNG動画IDを読み込む。読み込み失敗時は false と理由を返す。
        /// なぜ失敗を呼び出し側に返すか: NGリストを適用できないまま集計を続けると、
        /// 除外されない結果を正常な集計結果として出力してしまうため、集計を中断させる必要がある。
        /// </summary>
        public static bool TryLoad(string path, out HashSet<string> ids, out string error)
        {
            ids = new HashSet<string>(StringComparer.Ordinal);
            error = null;
            if (!TextUtil.ReadText(path, out string text))
            {
                error = $"NG動画リストを読み込めませんでした: {path}";
                return false;
            }
            ids = Parse(text);
            return true;
        }

        /// <summary>
        /// テキストを行単位の動画ID集合にする。空行と前後空白だけの行は無視する。
        /// CRLF の "\r" は Trim で落ちる。
        /// </summary>
        public static HashSet<string> Parse(string text)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text))
            {
                return ids;
            }
            foreach (string line in text.Split(new string[] { "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                string id = line.Trim();
                if (id.Length > 0)
                {
                    ids.Add(id);
                }
            }
            return ids;
        }
    }
}
