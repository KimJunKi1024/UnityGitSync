using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Kimjunkee.GitSync.Editor
{
    /// <summary>
    /// 같은 저장소를 다른 패키지 이름으로 가리키는 <c>Packages/manifest.json</c> 항목을 지웁니다.<br/>
    /// 2.0.0에서 패키지 이름이 바뀌어, 예전 버전의 [업데이트]로 설치하면 예전 이름 항목이 남아 도구가 두 벌 설치되기 때문입니다.
    /// </summary>
    /// <remarks>작성일: 2026-12-23 (2.0.0 패키지 이름 변경)</remarks>
    [InitializeOnLoad]
    public static class GitSyncDuplicateCleanup
    {
        #region [ 상수 (Constants) ]

        private const string GIT_PLUS = "git+";
        private const string GIT_SUFFIX = ".git";
        private const string DEPENDENCIES_KEY = "\"dependencies\"";
        private static readonly Regex ENTRY = new Regex("\"([^\"]+)\"\\s*:\\s*\"([^\"]*)\"");

        #endregion

        #region [ 내부 상태 (Internal State) ]

        private static RemoveRequest _request;
        private static string _removing = string.Empty;

        #endregion

        #region [ 초기화 (Initialization) ]

        static GitSyncDuplicateCleanup()
        {
            if (Application.isBatchMode)
                return;
            EditorApplication.delayCall += Run;
        }

        #endregion

        #region [ 공개 메서드 (Public Methods) ]

        /// <summary>
        /// manifest 내용에서 <paramref name="installUrl"/>과 같은 저장소를 가리키지만 이름이 <paramref name="packageName"/>이 아닌 항목 이름들을 찾습니다.
        /// </summary>
        public static List<string> FindDuplicates(string manifestText, string packageName, string installUrl)
        {
            var result = new List<string>();
            string self = NormalizeUrl(installUrl);
            if (self.Length == 0 || string.IsNullOrEmpty(manifestText))
                return result;

            // dependencies 값은 모두 문자열이라 첫 '}'가 묶음의 끝
            int key = manifestText.IndexOf(DEPENDENCIES_KEY, StringComparison.Ordinal);
            int open = key < 0 ? -1 : manifestText.IndexOf('{', key);
            int close = open < 0 ? -1 : manifestText.IndexOf('}', open);
            if (close < 0)
                return result;

            string block = manifestText.Substring(open + 1, close - open - 1);
            foreach (Match match in ENTRY.Matches(block))
            {
                string name = match.Groups[1].Value;
                if (name != packageName && NormalizeUrl(match.Groups[2].Value) == self)
                    result.Add(name);
            }
            return result;
        }

        /// <summary>
        /// 비교용 저장소 주소: <c>#태그</c>·<c>git+</c>·끝의 <c>.git</c>·<c>/</c>를 빼고 소문자로.
        /// </summary>
        public static string NormalizeUrl(string url)
        {
            string value = (url ?? string.Empty).Trim();
            int hash = value.IndexOf('#');
            if (hash >= 0)
                value = value.Substring(0, hash);
            if (value.StartsWith(GIT_PLUS, StringComparison.OrdinalIgnoreCase))
                value = value.Substring(GIT_PLUS.Length);
            value = value.TrimEnd('/');
            if (value.EndsWith(GIT_SUFFIX, StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0, value.Length - GIT_SUFFIX.Length);
            return value.TrimEnd('/').ToLowerInvariant();
        }

        #endregion

        #region [ 정리 흐름 (Cleanup Flow) ]

        // 한 번에 한 항목씩 지움. 지우면 도메인 리로드 뒤 다시 실행돼 남은 항목을 이어서 지움
        private static void Run()
        {
            if (_request != null)
                return;

            PackageInfo package = PackageInfo.FindForAssembly(typeof(GitSyncDuplicateCleanup).Assembly);
            if (package == null || package.source != PackageSource.Git)
                return;

            string installUrl;
            if (!GitSyncUpdateChecker.TryParseGitPackageId(package.packageId, package.name, out installUrl))
                return;

            string manifestPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Packages", "manifest.json"));
            string manifestText;
            try
            {
                manifestText = File.ReadAllText(manifestPath);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Git Sync] Packages/manifest.json을 읽지 못해 중복 항목을 확인하지 못했습니다: " + exception.Message);
                return;
            }

            List<string> duplicates = FindDuplicates(manifestText, package.name, installUrl);
            if (duplicates.Count == 0)
                return;

            _removing = duplicates[0];
            _request = Client.Remove(_removing);
            EditorApplication.update += Poll;
        }

        private static void Poll()
        {
            if (_request == null || !_request.IsCompleted)
                return;

            EditorApplication.update -= Poll;
            if (_request.Status == StatusCode.Success)
                Debug.Log($"[Git Sync] 같은 저장소를 예전 패키지 이름으로 가리키던 '{_removing}' 항목을 Packages/manifest.json에서 지웠습니다. manifest.json·packages-lock.json 변경을 커밋하세요.");
            else
                Debug.LogWarning($"[Git Sync] 중복 항목 '{_removing}'을 지우지 못했습니다: " + (_request.Error != null ? _request.Error.message : "알 수 없는 오류") + "\nPackages/manifest.json에서 그 줄을 직접 지우세요.");
            _request = null;
        }

        #endregion
    }
}
