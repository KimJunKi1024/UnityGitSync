using System;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;

namespace KimJunKee.GitSync.Editor.Tests
{
    /// <summary>
    /// Git Sync C# 순수 로직 EditMode 시험 (버전 비교, 중복 패키지 정리, 경로 정리, 인자 따옴표, diff 도우미).
    /// </summary>
    public class GitSyncEditorTests
    {
        #region [ 업데이트 확인 (GitSyncUpdateChecker) ]

        [Test]
        public void TryParseGitPackageId_StripsTagAndKeepsGitPlus()
        {
            string url;
            Assert.IsTrue(GitSyncUpdateChecker.TryParseGitPackageId(
                "com.kimjunkee.gitsync@https://github.com/KimJunKi1024/UnityGitSync.git#v2.0.1",
                "com.kimjunkee.gitsync",
                out url));
            Assert.AreEqual("https://github.com/KimJunKi1024/UnityGitSync.git", url);

            Assert.IsTrue(GitSyncUpdateChecker.TryParseGitPackageId(
                "com.kimjunkee.gitsync@git+https://github.com/KimJunKi1024/UnityGitSync.git#v2.0.1",
                "com.kimjunkee.gitsync",
                out url));
            Assert.AreEqual("git+https://github.com/KimJunKi1024/UnityGitSync.git", url);

            Assert.IsFalse(GitSyncUpdateChecker.TryParseGitPackageId(
                "other.pkg@https://example.com/repo.git",
                "com.kimjunkee.gitsync",
                out url));
        }

        [Test]
        public void FindLatestTag_PicksHighestSemverAndIgnoresPrereleaseAndAnnotated()
        {
            string lsRemote = string.Join("\n", new[]
            {
                "aaa\trefs/tags/v1.7.0",
                "bbb\trefs/tags/v1.10.0",
                "ccc\trefs/tags/v2.0.1",
                "ddd\trefs/tags/v2.0.1^{}",
                "eee\trefs/tags/v3.0.0-preview",
                "fff\trefs/tags/not-a-version",
            });
            Assert.AreEqual("v2.0.1", GitSyncUpdateChecker.FindLatestTag(lsRemote));
            Assert.AreEqual(string.Empty, GitSyncUpdateChecker.FindLatestTag(string.Empty));
        }

        [Test]
        public void IsNewer_ComparesVersionsCorrectly()
        {
            Assert.IsTrue(GitSyncUpdateChecker.IsNewer("v2.1.0", "2.0.1"));
            Assert.IsTrue(GitSyncUpdateChecker.IsNewer("v1.10.0", "1.9.9"));
            Assert.IsFalse(GitSyncUpdateChecker.IsNewer("v2.0.1", "2.0.1"));
            Assert.IsFalse(GitSyncUpdateChecker.IsNewer("v1.7.1", "2.0.0"));
            Assert.IsFalse(GitSyncUpdateChecker.IsNewer("v2.0.0-beta", "1.0.0"));
        }

        [Test]
        public void GetChangelogUrl_BuildsGithubBlobLink()
        {
            var info = new GitSyncUpdateChecker.UpdateInfo
            {
                RemoteUrl = "https://github.com/KimJunKi1024/UnityGitSync.git",
                LatestTag = "v2.1.0",
            };
            Assert.AreEqual(
                "https://github.com/KimJunKi1024/UnityGitSync/blob/v2.1.0/CHANGELOG.md",
                GitSyncUpdateChecker.GetChangelogUrl(info));

            info.RemoteUrl = "https://gitlab.com/user/repo.git";
            Assert.AreEqual(string.Empty, GitSyncUpdateChecker.GetChangelogUrl(info));
        }

        #endregion

        #region [ 중복 패키지 정리 (GitSyncDuplicateCleanup) ]

        [Test]
        public void NormalizeUrl_NormalizesSchemeSuffixTagAndCase()
        {
            string expected = "https://github.com/kimjunki1024/unitygitsync";
            Assert.AreEqual(expected, GitSyncDuplicateCleanup.NormalizeUrl("https://github.com/KimJunKi1024/UnityGitSync.git#v1.7.1"));
            Assert.AreEqual(expected, GitSyncDuplicateCleanup.NormalizeUrl("git+https://github.com/KimJunKi1024/UnityGitSync.git/"));
            Assert.AreEqual(expected, GitSyncDuplicateCleanup.NormalizeUrl("  https://github.com/KimJunKi1024/UnityGitSync  "));
        }

        [Test]
        public void FindDuplicates_FindsOldPackagePointingToSameRepo()
        {
            string manifest = "{\n"
                + "  \"dependencies\": {\n"
                + "    \"com.oldname.gitsync\": \"https://github.com/KimJunKi1024/UnityGitSync.git#v1.7.1\",\n"
                + "    \"com.kimjunkee.gitsync\": \"https://github.com/KimJunKi1024/UnityGitSync.git#v2.0.1\",\n"
                + "    \"com.kimjunkee.sheetlink\": \"https://github.com/KimJunKi1024/SheetLink.git\",\n"
                + "    \"com.unity.ugui\": \"1.0.0\"\n"
                + "  }\n"
                + "}\n";

            List<string> found = GitSyncDuplicateCleanup.FindDuplicates(
                manifest,
                "com.kimjunkee.gitsync",
                "https://github.com/KimJunKi1024/UnityGitSync.git");

            Assert.AreEqual(1, found.Count);
            Assert.AreEqual("com.oldname.gitsync", found[0]);
        }

        #endregion

        #region [ 설정·도구·Diff 도우미 (Settings, Tools, Diff) ]

        [Test]
        public void CleanPath_TrimsWhitespaceAndQuotes()
        {
            Assert.AreEqual(@"C:\Repo\MyGame", GitSyncSettings.CleanPath("  \"C:\\Repo\\MyGame\"  "));
            Assert.AreEqual("Assets/WorkLog", GitSyncSettings.CleanPath("'Assets/WorkLog'"));
            Assert.AreEqual(string.Empty, GitSyncSettings.CleanPath(null));
        }

        [Test]
        public void Quote_EscapesQuotesAndTrailingBackslash()
        {
            Assert.AreEqual("\"hello world\"", GitSyncTools.Quote("hello world"));
            Assert.AreEqual("\"a\\\"b\"", GitSyncTools.Quote("a\"b"));
            Assert.AreEqual("\"C:\\path\\\\\"", GitSyncTools.Quote(@"C:\path\"));
        }

        [Test]
        public void DiffHelpers_DetectBinaryAndSliceLines()
        {
            byte[] text = Encoding.UTF8.GetBytes("hello\nworld\n");
            byte[] bin = { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x01 };
            Assert.IsFalse(GitSyncDiffWindow.LooksBinary(text, text.Length));
            Assert.IsTrue(GitSyncDiffWindow.LooksBinary(bin, bin.Length));

            bool truncated;
            string[] lines = GitSyncDiffWindow.SliceLines("a\r\nb\nc\nd", 2, out truncated);
            Assert.IsTrue(truncated);
            Assert.AreEqual(2, lines.Length);
            Assert.AreEqual("a", lines[0]);
            Assert.AreEqual("b", lines[1]);

            string[] shortLines = GitSyncDiffWindow.SliceLines("x\ny", 5, out truncated);
            Assert.IsFalse(truncated);
            Assert.AreEqual(2, shortLines.Length);
        }

        #endregion
    }
}
