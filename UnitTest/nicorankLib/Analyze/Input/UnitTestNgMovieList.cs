using Microsoft.VisualStudio.TestTools.UnitTesting;
using nicorankLib.Analyze.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace UnitTest.nicorankLib.Analyze.Input
{
    [TestClass]
    public class UnitTestNgMovieList
    {
        [TestMethod]
        public void Parse_TrimsLinesAndIgnoresEmptyAndDuplicates()
        {
            var ids = NgMovieList.Parse("sm1\r\n  sm2  \r\n\r\nsm1\n\t\nsm3");

            Assert.AreEqual(3, ids.Count);
            Assert.IsTrue(ids.Contains("sm1"));
            Assert.IsTrue(ids.Contains("sm2"));
            Assert.IsTrue(ids.Contains("sm3"));
        }

        [TestMethod]
        public void Parse_NullOrEmpty_ReturnsEmpty()
        {
            Assert.AreEqual(0, NgMovieList.Parse(null).Count);
            Assert.AreEqual(0, NgMovieList.Parse("").Count);
            Assert.AreEqual(0, NgMovieList.Parse("\r\n \n").Count);
        }

        [TestMethod]
        public void Parse_CaseSensitive_KeepsIdsDistinct()
        {
            // ニコ動の動画ID表記をそのまま使うため、大文字小文字は区別する
            var ids = NgMovieList.Parse("sm1\nSM1");

            Assert.AreEqual(2, ids.Count);
            Assert.IsTrue(ids.Contains("sm1"));
            Assert.IsTrue(ids.Contains("SM1"));
        }

        [TestMethod]
        public void TryLoad_MissingFile_ReturnsFalse()
        {
            string path = Path.Combine(Path.GetTempPath(), "nicorank_t061_missing_" + Guid.NewGuid().ToString("N") + ".txt");

            bool ok = NgMovieList.TryLoad(path, out HashSet<string> ids, out string error);

            Assert.IsFalse(ok);
            Assert.AreEqual(0, ids.Count);
            Assert.IsFalse(string.IsNullOrEmpty(error));
        }

        [TestMethod]
        public void TryLoad_ReadsTextFileAndKeepsIds()
        {
            string path = Path.Combine(Path.GetTempPath(), "nicorank_t061_" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                // 日本語コメントを含むNGリストでも TextUtil の文字コード判別で読めること
                File.WriteAllText(path, "sm1\r\nsm2\r\n", Encoding.UTF8);

                bool ok = NgMovieList.TryLoad(path, out HashSet<string> ids, out string error);

                Assert.IsTrue(ok, error);
                Assert.AreEqual(2, ids.Count);
                Assert.IsTrue(ids.Contains("sm1"));
                Assert.IsTrue(ids.Contains("sm2"));
            }
            finally
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }
}
