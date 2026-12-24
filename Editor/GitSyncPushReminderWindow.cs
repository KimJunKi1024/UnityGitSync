using UnityEditor;
using UnityEngine;
using PendingInfo = KimJunKee.GitSync.Editor.GitSyncPushReminder.PendingInfo;

namespace KimJunKee.GitSync.Editor
{
    /// <summary>
    /// 푸시 차례 알림 창. [커밋 창 열기]로 바로 푸시하러 가고, [나중에]는 10분 뒤 다시 알립니다.
    /// </summary>
    /// <remarks>작성일: 2026-12-23</remarks>
    public class GitSyncPushReminderWindow : EditorWindow
    {
        #region [ 상수 (Constants) ]

        private static readonly Vector2 WINDOW_SIZE = new Vector2(420f, 140f);

        #endregion

        #region [ 내부 상태 (Internal State) ]

        private string _message = string.Empty;

        #endregion

        #region [ 유니티 생명주기 (Unity Lifecycle) ]

        private void OnGUI()
        {
            if (string.IsNullOrEmpty(_message))
            {
                // 도메인 리로드 뒤에는 내용이 없으므로 닫음 (아직 차례면 다음 확인 때 다시 뜸)
                Close();
                return;
            }

            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("푸시할 차례입니다", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(_message, EditorStyles.wordWrappedLabel);

            GUILayout.FlexibleSpace();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent($"나중에 ({GitSyncPushReminder.SNOOZE_MINUTES}분 뒤)", "작업을 마저 끝내고 푸시할 때"), GUILayout.Height(24f)))
                {
                    GitSyncPushReminder.Snooze();
                    Close();
                }
                if (GUILayout.Button(new GUIContent("닫기", "이번 카운트에는 다시 알리지 않습니다"), GUILayout.Height(24f)))
                    Close();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("커밋 창 열기", GUILayout.Width(110f), GUILayout.Height(24f)))
                {
                    Close();
                    GitCommitWindow.Open();
                }
            }
            EditorGUILayout.Space(8f);
        }

        #endregion

        #region [ 공개 메서드 (Public Methods) ]

        /// <summary>
        /// 알림 창을 엽니다. 이미 열려 있으면 내용만 바꿉니다.
        /// </summary>
        public static void Open(int elapsedMinutes, int intervalMinutes, PendingInfo pending)
        {
            GitSyncPushReminderWindow window = HasOpenInstances<GitSyncPushReminderWindow>()
                ? GetWindow<GitSyncPushReminderWindow>()
                : CreateInstance<GitSyncPushReminderWindow>();
            window.titleContent = new GUIContent("Git Sync 푸시");
            window._message = $"카운트를 시작한 지 {elapsedMinutes}분 지났습니다 (푸시 주기 {intervalMinutes}분).\n"
                              + $"{pending.Target}에 올릴 커밋이 {pending.Count}개 있습니다. 지금 작업을 끝낸 뒤 푸시하세요.";
            window.minSize = WINDOW_SIZE;
            window.maxSize = WINDOW_SIZE;
            window.ShowUtility();
            Rect main = EditorGUIUtility.GetMainWindowPosition();
            window.position = new Rect(main.x + (main.width - WINDOW_SIZE.x) * 0.5f, main.y + (main.height - WINDOW_SIZE.y) * 0.5f, WINDOW_SIZE.x, WINDOW_SIZE.y);
            window.Repaint();
        }

        #endregion
    }
}
