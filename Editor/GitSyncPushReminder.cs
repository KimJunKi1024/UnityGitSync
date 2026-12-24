using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace KimJunKee.GitSync.Editor
{
    /// <summary>
    /// 커밋 창을 열지 않아도 동작하는 푸시 알림.<br/>
    /// - 푸시 차례: 카운트가 푸시 주기를 넘기고 올릴 커밋이 있으면 알림 창을 띄웁니다 (카운트마다 한 번, '나중에'는 10분 뒤 다시).<br/>
    /// - 끌 때 확인: Unity를 끌 때 올리지 않은 커밋이 있으면 묻습니다.<br/>
    /// 둘 다 설정 화면의 '이 PC만의 에디터 설정'에서 끌 수 있습니다.
    /// </summary>
    /// <remarks>작성일: 2026-12-23</remarks>
    [InitializeOnLoad]
    public static class GitSyncPushReminder
    {
        #region [ 확인 결과 (Pending Info) ]

        /// <summary>
        /// 올리지 않은 커밋 수와 올릴 곳.
        /// </summary>
        public struct PendingInfo
        {
            /// <summary>원격 브랜치에 없는 로컬 커밋 수.</summary>
            public int Count;

            /// <summary>올릴 곳 (예: origin/main).</summary>
            public string Target;
        }

        #endregion

        #region [ 상수 (Constants) ]

        /// <summary>'나중에'를 누르면 다시 알릴 때까지의 시간 (분).</summary>
        public const int SNOOZE_MINUTES = 10;

        private const double CHECK_INTERVAL_SECONDS = 30d;
        private const double RETRY_AFTER_FAILURE_SECONDS = 300d;
        private const string NOTIFIED_KEY = "GitSync.Reminder.NotifiedTimer";
        private const string SNOOZE_KEY = "GitSync.Reminder.SnoozeUntil";

        #endregion

        #region [ 내부 상태 (Internal State) ]

        private static double _nextCheckTime;
        private static GitSyncSettings _settings;
        private static DateTime _sharedStamp;
        private static DateTime _localStamp;

        // 파이썬 도구가 쓰는 카운트 상태 파일 (Library/GitSync/push_state.json)
        [Serializable]
        private class PushStateData
        {
            public string last_push;
            public string timer_start;
        }

        #endregion

        #region [ 초기화 (Initialization) ]

        static GitSyncPushReminder()
        {
            if (Application.isBatchMode)
                return;
            EditorApplication.update += OnUpdate;
            EditorApplication.wantsToQuit += OnWantsToQuit;
        }

        #endregion

        #region [ 공개 메서드 (Public Methods) ]

        /// <summary>
        /// 카운트 시작 시각을 읽습니다. 카운트가 멈춰 있거나 읽지 못하면 false.
        /// </summary>
        /// <param name="start">카운트 시작 시각 (이 PC 시각)</param>
        /// <param name="raw">파일에 적힌 값 (카운트를 구분하는 데 씀)</param>
        public static bool TryGetTimerStart(out DateTime start, out string raw)
        {
            start = DateTime.MinValue;
            raw = string.Empty;
            string path = Path.Combine(GitSyncSettings.ProjectRoot, "Library", "GitSync", "push_state.json");
            if (!File.Exists(path))
                return false;

            try
            {
                PushStateData data = JsonUtility.FromJson<PushStateData>(File.ReadAllText(path, Encoding.UTF8));
                raw = data == null ? string.Empty : data.timer_start ?? string.Empty;
            }
            catch (Exception)
            {
                return false; // 파이썬 도구가 쓰는 중일 수 있음: 다음 확인 때 다시 읽음
            }
            return raw.Length > 0 && DateTime.TryParse(raw, out start);
        }

        /// <summary>
        /// 원격 브랜치에 없는 로컬 커밋 수를 셉니다 (원격에 접속하지 않음). 원격이 없거나 확인하지 못하면 false.
        /// </summary>
        public static bool TryCountPendingCommits(GitSyncSettings settings, out PendingInfo info)
        {
            info = new PendingInfo { Count = 0, Target = settings.Remote + "/" + settings.Branch };
            string root = GitSyncSettings.ProjectRoot;
            string dir = string.IsNullOrEmpty(settings.Repo) ? root : Path.GetFullPath(Path.Combine(root, settings.Repo));
            if (!Directory.Exists(dir))
                return false;

            string git = GitSyncTools.FindGit();
            string output, error;
            if (GitSyncTools.RunProcess(git, "remote", dir, out output, out error) != 0 || !HasLine(output, settings.Remote))
                return false;

            string remoteRef = "refs/remotes/" + settings.Remote + "/" + settings.Branch;
            bool hasRemoteBranch = GitSyncTools.RunProcess(git, "rev-parse --verify -q " + GitSyncTools.Quote(remoteRef), dir, out output, out error) == 0;
            string range = hasRemoteBranch ? remoteRef + "..HEAD" : "HEAD";
            if (GitSyncTools.RunProcess(git, "rev-list --count " + GitSyncTools.Quote(range), dir, out output, out error) != 0)
                return false;
            return int.TryParse(output.Trim(), out info.Count);
        }

        /// <summary>
        /// 이번 카운트의 알림을 <see cref="SNOOZE_MINUTES"/>분 뒤로 미룹니다.
        /// </summary>
        public static void Snooze()
        {
            SessionState.SetString(SNOOZE_KEY, DateTime.Now.AddMinutes(SNOOZE_MINUTES).Ticks.ToString());
            SessionState.EraseString(NOTIFIED_KEY);
        }

        #endregion

        #region [ 푸시 차례 알림 (Push Reminder) ]

        private static void OnUpdate()
        {
            double time = EditorApplication.timeSinceStartup;
            if (time < _nextCheckTime)
                return;
            _nextCheckTime = time + CHECK_INTERVAL_SECONDS;

            if (!GitSyncPrefs.PushReminder || EditorApplication.isPlayingOrWillChangePlaymode
                || EditorApplication.isCompiling || EditorApplication.isUpdating)
                return;

            DateTime start;
            string raw;
            if (!TryGetTimerStart(out start, out raw) || SessionState.GetString(NOTIFIED_KEY, string.Empty) == raw)
                return;

            long snoozeUntil;
            if (long.TryParse(SessionState.GetString(SNOOZE_KEY, string.Empty), out snoozeUntil) && DateTime.Now.Ticks < snoozeUntil)
                return;

            GitSyncSettings settings = GetSettings();
            int elapsed = (int)(DateTime.Now - start).TotalMinutes;
            if (elapsed < settings.PushIntervalMinutes)
                return;

            PendingInfo pending;
            if (!TryCountPendingCommits(settings, out pending))
            {
                _nextCheckTime = time + RETRY_AFTER_FAILURE_SECONDS;
                return;
            }
            if (pending.Count == 0)
                return;

            SessionState.SetString(NOTIFIED_KEY, raw);
            Debug.Log($"[Git Sync] 푸시할 차례입니다 (카운트 {elapsed}분 / {settings.PushIntervalMinutes}분, 올릴 커밋 {pending.Count}개). Tools → Git → 커밋 창에서 푸시하세요.");
            GitSyncPushReminderWindow.Open(elapsed, settings.PushIntervalMinutes, pending);
        }

        // 30초마다 파일을 다시 읽지 않도록, 설정 파일이 바뀌었을 때만 다시 읽음
        private static GitSyncSettings GetSettings()
        {
            DateTime shared = GetStamp(GitSyncSettings.FilePath);
            DateTime local = GetStamp(GitSyncSettings.LocalFilePath);
            if (_settings == null || shared != _sharedStamp || local != _localStamp)
            {
                _settings = GitSyncSettings.Load();
                _sharedStamp = shared;
                _localStamp = local;
            }
            return _settings;
        }

        #endregion

        #region [ 끌 때 확인 (Quit Check) ]

        private static bool OnWantsToQuit()
        {
            if (!GitSyncPrefs.QuitCheck)
                return true;

            PendingInfo pending;
            if (!TryCountPendingCommits(GitSyncSettings.Load(), out pending) || pending.Count == 0)
                return true;

            bool openWindow = EditorUtility.DisplayDialog("Git Sync: 푸시하지 않은 커밋",
                $"{pending.Target}에 올리지 않은 로컬 커밋이 {pending.Count}개 있습니다.\n"
                + "이 PC에만 있어서 다른 PC나 팀원은 받을 수 없습니다.\n\n"
                + "지금 푸시하려면 [커밋 창 열기]를 누르세요.",
                "커밋 창 열기", "그냥 끄기");
            if (!openWindow)
                return true;

            EditorApplication.delayCall += GitCommitWindow.Open;
            return false;
        }

        #endregion

        #region [ 내부 도우미 (Helpers) ]

        private static DateTime GetStamp(string path)
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        }

        private static bool HasLine(string output, string value)
        {
            foreach (string line in (output ?? string.Empty).Split('\n'))
            {
                if (line.Trim() == value)
                    return true;
            }
            return false;
        }

        #endregion
    }
}
