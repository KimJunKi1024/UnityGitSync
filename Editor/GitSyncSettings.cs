using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace TeamElarin.GitSync.Editor
{
    /// <summary>
    /// Git Sync 설정. 두 파일에 나눠 저장합니다.<br/>
    /// - 공용 설정 <c>ProjectSettings/GitSyncSettings.json</c> (Git에 올려 팀이 같이 씀): 원격·브랜치·푸시 주기·묶음 커밋·작업 기록 폴더<br/>
    /// - 이 PC만의 설정 <c>UserSettings/GitSyncLocalSettings.json</c> (Git에 올리지 않음): 저장소 폴더·자동 요약<br/>
    /// 파이썬 도구(<c>Tools~/gitsync_common.py</c>)도 같은 파일·같은 키·같은 순서로 읽습니다.
    /// </summary>
    /// <remarks>작성일: 2026-11-11<br/>수정일: 2026-11-11 (설정 파일 위치를 프로젝트 루트에서 ProjectSettings로)<br/>수정일: 2026-11-12 (경로 값의 따옴표 제거)<br/>수정일: 2026-11-24 (PC마다 다른 저장소 폴더·자동 요약을 UserSettings의 개인 설정 파일로 분리)</remarks>
    public class GitSyncSettings
    {
        #region [ 공개 프로퍼티 (Public Properties) ]

        /// <summary>Git 저장소 폴더 (이 PC만). 비우면 프로젝트 폴더가 들어 있는 저장소. 상대 경로는 프로젝트 폴더 기준.</summary>
        public string Repo { get; set; } = string.Empty;

        /// <summary>푸시할 브랜치 이름.</summary>
        public string Branch { get; set; } = "main";

        /// <summary>푸시할 원격 이름.</summary>
        public string Remote { get; set; } = "origin";

        /// <summary>푸시 주기(분). 다음 작업을 시작한 순간부터 셉니다.</summary>
        public int PushIntervalMinutes { get; set; } = 60;

        /// <summary>푸시할 때 개별 커밋을 작업 내용·파일 수를 합산한 묶음 커밋 1개로 합쳐 그것만 올릴지.</summary>
        public bool BundleCommit { get; set; } = true;

        /// <summary>작업 기록 항목(entryNNN.md) 폴더. 비우면 작업 기록 연동을 끕니다. 상대 경로는 프로젝트 폴더 기준.</summary>
        public string WorkLogEntriesDir { get; set; } = string.Empty;

        /// <summary>작업 내용을 claude로 자동 요약할지 (<c>off</c> / <c>claude</c>, 이 PC만).</summary>
        public string AutoSummary { get; set; } = AUTO_SUMMARY_OFF;

        /// <summary>공용 설정 파일에 1.6.0 이하의 저장소 폴더·자동 요약 값이 남아 있는지. 저장하면 개인 설정으로 옮기고 공용 파일에서 뺍니다.</summary>
        public bool HasLegacySharedValues { get; private set; }

        /// <summary>저장소 폴더 값을 개인 설정이 아닌 공용 설정 파일의 옛 값에서 읽었는지.</summary>
        public bool IsRepoFromSharedFile { get; private set; }

        /// <summary>
        /// 저장소 폴더가 공용 설정 파일의 옛 값 그대로이고, 이 PC에 없는 절대 경로인지 (다른 PC가 넣은 경로).<br/>
        /// 이때 저장하면 이 값은 개인 설정으로 옮기지 않고 비웁니다 (비우면 프로젝트가 들어 있는 저장소를 자동으로 찾음).
        /// </summary>
        public bool IsMissingLegacyRepo => IsRepoFromSharedFile
                                           && Repo == _legacySharedRepo
                                           && Path.IsPathRooted(Repo)
                                           && !Directory.Exists(Repo);

        /// <summary>공용 설정 파일 전체 경로.</summary>
        public static string FilePath => Path.Combine(ProjectRoot, "ProjectSettings", FILE_NAME);

        /// <summary>이 PC만의 설정 파일 전체 경로.</summary>
        public static string LocalFilePath => Path.Combine(ProjectRoot, "UserSettings", LOCAL_FILE_NAME);

        /// <summary>Unity 프로젝트 폴더 (Assets의 부모).</summary>
        public static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;

        #endregion

        #region [ 상수 (Constants) ]

        /// <summary>자동 요약 끔.</summary>
        public const string AUTO_SUMMARY_OFF = "off";

        /// <summary>claude 명령으로 자동 요약.</summary>
        public const string AUTO_SUMMARY_CLAUDE = "claude";

        /// <summary>공용 설정 파일의 프로젝트 기준 경로 (안내 문구용).</summary>
        public const string FILE_DISPLAY_PATH = "ProjectSettings/" + FILE_NAME;

        /// <summary>이 PC만의 설정 파일의 프로젝트 기준 경로 (안내 문구용).</summary>
        public const string LOCAL_FILE_DISPLAY_PATH = "UserSettings/" + LOCAL_FILE_NAME;

        private const string FILE_NAME = "GitSyncSettings.json";
        private const string LOCAL_FILE_NAME = "GitSyncLocalSettings.json";
        private const string KEY_REPO = "repo";
        private const string KEY_AUTO_SUMMARY = "autoSummary";

        #endregion

        #region [ 내부 상태 (Internal State) ]

        // 공용 설정 파일에서 읽은 옛 저장소 폴더 값 (사용자가 설정 화면에서 고쳤는지 비교용)
        private string _legacySharedRepo;

        #endregion

        #region [ JSON 형식 (JSON Shape) ]

        // 파이썬 도구와 키 이름을 맞추기 위한 저장 형식 (JsonUtility는 필드 이름을 그대로 키로 씀)

        // 공용 설정 파일. 1.6.0 이하 파일의 repo·autoSummary는 LocalFileData로 따로 읽음
        [Serializable]
        private class SharedFileData
        {
            public string branch = "main";
            public string remote = "origin";
            public int pushIntervalMinutes = 60;
            public bool bundleCommit = true;
            public string workLogEntriesDir = string.Empty;
        }

        // 이 PC만의 설정 파일
        [Serializable]
        private class LocalFileData
        {
            public string repo = string.Empty;
            public string autoSummary = AUTO_SUMMARY_OFF;
        }

        #endregion

        #region [ 공개 메서드 (Public Methods) ]

        /// <summary>
        /// 설정을 읽습니다. 파일이 없거나 읽지 못한 값은 기본값을 씁니다.<br/>
        /// 저장소 폴더·자동 요약은 개인 설정 파일 → (그 키가 없으면) 공용 설정 파일의 옛 값 → 기본값 순서입니다.
        /// </summary>
        public static GitSyncSettings Load()
        {
            var settings = new GitSyncSettings();
            settings.ReadSharedFile();
            settings.ReadLocalFile();
            return settings;
        }

        /// <summary>
        /// 공용 설정과 이 PC만의 설정을 각 파일에 저장합니다 (UTF-8, BOM 없음).<br/>
        /// 공용 파일에는 저장소 폴더·자동 요약을 쓰지 않으므로 1.6.0 이하의 옛 값은 이때 빠집니다.<br/>
        /// 옛 저장소 폴더가 이 PC에 없는 절대 경로(<see cref="IsMissingLegacyRepo"/>)면 옮기지 않고 비웁니다.
        /// 개인 파일을 먼저 쓰므로, 쓰기에 실패해도 공용 파일의 옛 값은 남습니다 (실패하면 예외).
        /// </summary>
        public void Save()
        {
            if (IsMissingLegacyRepo)
                Repo = string.Empty;

            var shared = new SharedFileData
            {
                branch = Branch.Trim(),
                remote = Remote.Trim(),
                pushIntervalMinutes = Mathf.Max(1, PushIntervalMinutes),
                bundleCommit = BundleCommit,
                workLogEntriesDir = CleanPath(WorkLogEntriesDir),
            };
            var local = new LocalFileData
            {
                repo = CleanPath(Repo),
                autoSummary = AutoSummary,
            };

            WriteJson(LocalFilePath, JsonUtility.ToJson(local, true));
            WriteJson(FilePath, JsonUtility.ToJson(shared, true));
            HasLegacySharedValues = false;
            IsRepoFromSharedFile = false;
            _legacySharedRepo = null;
        }

        /// <summary>
        /// 경로 값을 정리합니다: 앞뒤 공백과 따옴표를 뺍니다 (탐색기에서 '경로로 복사'한 값은 따옴표가 붙어 옴).
        /// </summary>
        public static string CleanPath(string value)
        {
            return string.IsNullOrEmpty(value) ? string.Empty : value.Trim().Trim('"', '\'').Trim();
        }

        #endregion

        #region [ 내부 도우미 (Helpers) ]

        private void ReadSharedFile()
        {
            if (!File.Exists(FilePath))
                return;

            try
            {
                string json = File.ReadAllText(FilePath, Encoding.UTF8);
                SharedFileData data = JsonUtility.FromJson<SharedFileData>(json);
                if (data == null)
                    return;

                Branch = string.IsNullOrWhiteSpace(data.branch) ? "main" : data.branch;
                Remote = string.IsNullOrWhiteSpace(data.remote) ? "origin" : data.remote;
                PushIntervalMinutes = data.pushIntervalMinutes > 0 ? data.pushIntervalMinutes : 60;
                BundleCommit = data.bundleCommit;
                WorkLogEntriesDir = CleanPath(data.workLogEntriesDir);

                // 1.6.0 이하는 저장소 폴더·자동 요약도 공용 파일에 있었음: 개인 파일에 값이 없을 때 쓰도록 먼저 읽어 둠
                bool hasRepo = HasKey(json, KEY_REPO);
                bool hasAutoSummary = HasKey(json, KEY_AUTO_SUMMARY);
                HasLegacySharedValues = hasRepo || hasAutoSummary;
                if (HasLegacySharedValues)
                    ApplyLocalValues(json, hasRepo, hasAutoSummary);
                IsRepoFromSharedFile = hasRepo;
                _legacySharedRepo = hasRepo ? Repo : null;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Git Sync] 공용 설정 파일을 읽지 못해 기본값을 씁니다: " + e.Message);
            }
        }

        private void ReadLocalFile()
        {
            if (!File.Exists(LocalFilePath))
                return;

            try
            {
                string json = File.ReadAllText(LocalFilePath, Encoding.UTF8);
                bool hasRepo = HasKey(json, KEY_REPO);
                ApplyLocalValues(json, hasRepo, HasKey(json, KEY_AUTO_SUMMARY));
                if (hasRepo)
                    IsRepoFromSharedFile = false;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Git Sync] 이 PC만의 설정 파일을 읽지 못해 공용 설정의 옛 값이나 기본값을 씁니다: " + e.Message);
            }
        }

        // JSON에 들어 있는 키만 덮어씀 (없는 키는 앞서 읽은 값을 그대로 둠)
        private void ApplyLocalValues(string json, bool hasRepo, bool hasAutoSummary)
        {
            LocalFileData data = JsonUtility.FromJson<LocalFileData>(json);
            if (data == null)
                return;

            if (hasRepo)
                Repo = CleanPath(data.repo);
            if (hasAutoSummary)
                AutoSummary = string.IsNullOrWhiteSpace(data.autoSummary) ? AUTO_SUMMARY_OFF : data.autoSummary;
        }

        // JsonUtility는 없는 키와 기본값을 구분하지 못하므로 키가 null이 아닌 값으로 들어 있는지 직접 봄 (파이썬 도구와 같은 기준)
        // 공백은 원자 그룹 (?>\s*)로 먹어야 함: 그냥 \s*면 공백을 덜 먹는 쪽으로 되돌아가 "key": null 을 값이 있다고 잘못 봄
        private static bool HasKey(string json, string key)
        {
            return Regex.IsMatch(json, "\"" + Regex.Escape(key) + "\"\\s*:(?>\\s*)(?!null\\b)");
        }

        private static void WriteJson(string path, string json)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, json + "\n", new UTF8Encoding(false));
        }

        #endregion
    }
}
