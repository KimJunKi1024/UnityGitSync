using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace KimJunKee.GitSync.Editor
{
    /// <summary>
    /// 커밋 창에서 고른 파일의 변경 내용(diff)을 미리 보는 창.<br/>
    /// 텍스트 파일만 표시하며, 바이너리 파일이나 너무 긴 파일은 안내와 함께 앞부분만 보여 줍니다.
    /// </summary>
    /// <remarks>작성일: 2026-12-24</remarks>
    public class GitSyncDiffWindow : EditorWindow
    {
        #region [ 상수 (Constants) ]

        private const int MAX_FILE_READ_BYTES = 128 * 1024;
        private const int MAX_DISPLAY_LINES = 600;
        private const int BINARY_SAMPLE_BYTES = 8192;
        private const int DIFF_TIMEOUT_MS = 15000;

        #endregion

        #region [ 내부 상태 (Internal State) ]

        private string _repo = string.Empty;
        private string _path = string.Empty;
        private string _kind = string.Empty;
        private Action _onDiscard;

        private string _rawText = string.Empty;
        private string[] _lines = Array.Empty<string>();
        private string _notice = string.Empty;
        private bool _isTruncated;
        private Vector2 _scroll;
        private Task<DiffResult> _loadTask;

        private GUIStyle _normalStyle;
        private GUIStyle _addStyle;
        private GUIStyle _delStyle;
        private GUIStyle _hunkStyle;
        private GUIStyle _metaStyle;

        private struct DiffResult
        {
            public string RawText;
            public string Notice;
            public bool Truncated;
        }

        #endregion

        #region [ 공개 메서드 (Public Methods) ]

        /// <summary>
        /// 지정한 파일의 변경 내용 창을 엽니다.
        /// </summary>
        public static void Open(string repo, string path, string kind, Action onDiscard = null)
        {
            GitSyncDiffWindow window = GetWindow<GitSyncDiffWindow>("변경 내용 보기");
            window.minSize = new Vector2(560f, 400f);
            window._repo = repo ?? string.Empty;
            window._path = path ?? string.Empty;
            window._kind = kind ?? string.Empty;
            window._onDiscard = onDiscard;
            window.Reload();
            window.Focus();
        }

        /// <summary>
        /// 바이트 배열이 바이너리 파일처럼 보이는지(NUL 바이트 포함) 판별합니다.
        /// </summary>
        public static bool LooksBinary(byte[] data, int length)
        {
            if (data == null || length <= 0)
                return false;
            int limit = Math.Min(length, BINARY_SAMPLE_BYTES);
            for (int i = 0; i < limit; i++)
            {
                if (data[i] == 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// diff 출력 줄 배열을 최대 줄 수까지 자릅니다.
        /// </summary>
        public static string[] SliceLines(string text, int maxLines, out bool truncated)
        {
            truncated = false;
            if (string.IsNullOrEmpty(text))
                return Array.Empty<string>();

            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] all = normalized.Split('\n');
            if (all.Length <= maxLines)
                return all;

            truncated = true;
            var sliced = new string[maxLines];
            Array.Copy(all, sliced, maxLines);
            return sliced;
        }

        #endregion

        #region [ 유니티 생명주기 (Unity Lifecycle) ]

        private void Update()
        {
            if (_loadTask == null || !_loadTask.IsCompleted)
                return;

            if (_loadTask.IsFaulted)
            {
                _rawText = string.Empty;
                _lines = Array.Empty<string>();
                _notice = "변경 내용을 읽지 못했습니다: " + _loadTask.Exception.GetBaseException().Message;
                _isTruncated = false;
            }
            else
            {
                DiffResult res = _loadTask.Result;
                _rawText = res.RawText ?? string.Empty;
                _notice = res.Notice ?? string.Empty;
                bool slicedTruncated;
                _lines = SliceLines(_rawText, MAX_DISPLAY_LINES, out slicedTruncated);
                _isTruncated = res.Truncated || slicedTruncated;
            }

            _loadTask = null;
            Repaint();
        }

        private void OnGUI()
        {
            InitStyles();
            bool isBusy = _loadTask != null;

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                using (new EditorGUI.DisabledScope(isBusy || string.IsNullOrEmpty(_path)))
                {
                    if (GUILayout.Button("새로 고침", EditorStyles.toolbarButton, GUILayout.Width(70f)))
                        Reload();
                    using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_rawText)))
                    {
                        if (GUILayout.Button("내용 복사", EditorStyles.toolbarButton, GUILayout.Width(70f)))
                            EditorGUIUtility.systemCopyBuffer = _rawText;
                    }
                }
                GUILayout.FlexibleSpace();
                if (isBusy)
                    GUILayout.Label("읽는 중…", GUILayout.Width(60f));
                if (_onDiscard != null)
                {
                    using (new EditorGUI.DisabledScope(isBusy))
                    {
                        if (GUILayout.Button("이 파일 되돌리기", EditorStyles.toolbarButton, GUILayout.Width(105f)))
                            _onDiscard.Invoke();
                    }
                }
            }

            if (string.IsNullOrEmpty(_path))
            {
                EditorGUILayout.HelpBox("커밋 창에서 파일의 [보기] 버튼을 눌러 변경 내용을 확인하세요.", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField(_path, EditorStyles.boldLabel);
            if (!string.IsNullOrEmpty(_notice))
                EditorGUILayout.HelpBox(_notice, MessageType.Info);

            using (var scroll = new EditorGUILayout.ScrollViewScope(_scroll))
            {
                _scroll = scroll.scrollPosition;
                for (int i = 0; i < _lines.Length; i++)
                {
                    string line = _lines[i];
                    EditorGUILayout.LabelField(line, GetLineStyle(line));
                }
                if (_isTruncated)
                    EditorGUILayout.HelpBox($"내용이 길어 앞 {MAX_DISPLAY_LINES}줄(최대 {MAX_FILE_READ_BYTES / 1024}KB)만 표시했습니다.", MessageType.None);
            }
        }

        #endregion

        #region [ 불러오기 (Loading) ]

        private void Reload()
        {
            if (string.IsNullOrEmpty(_repo) || string.IsNullOrEmpty(_path))
                return;

            string repo = _repo;
            string path = _path;
            string kind = _kind;
            string git = GitSyncTools.FindGit();
            _scroll = Vector2.zero;
            _notice = string.Empty;
            _loadTask = Task.Run(() => LoadDiff(git, repo, path, kind));
        }

        private static DiffResult LoadDiff(string git, string repo, string path, string kind)
        {
            if (kind == "untracked")
            {
                return new DiffResult
                {
                    Notice = "추적 해제(git rm --cached)된 파일입니다. 파일은 PC에 그대로 남고 Git 기록에서만 빠집니다.",
                };
            }

            if (kind == "added")
                return LoadAddedFile(repo, path);

            string quoted = GitSyncTools.Quote(path);
            string output, error;
            int code = GitSyncTools.RunProcess(git, "-c core.quotepath=false diff -- " + quoted, repo, out output, out error, DIFF_TIMEOUT_MS);
            if (code == 0 && string.IsNullOrWhiteSpace(output))
                code = GitSyncTools.RunProcess(git, "-c core.quotepath=false diff --cached -- " + quoted, repo, out output, out error, DIFF_TIMEOUT_MS);

            if (code != 0)
                return new DiffResult { Notice = "git diff 실행 실패: " + error.Trim() };
            if (string.IsNullOrWhiteSpace(output))
                return new DiffResult { Notice = "표시할 텍스트 변경이 없습니다." };

            if (output.IndexOf("Binary files ", StringComparison.Ordinal) >= 0 && output.IndexOf(" differ", StringComparison.Ordinal) >= 0)
                return new DiffResult { Notice = "바이너리 파일이라 텍스트로 변경 내용을 표시할 수 없습니다." };

            bool truncated = output.Length > MAX_FILE_READ_BYTES;
            string raw = truncated ? output.Substring(0, MAX_FILE_READ_BYTES) : output;
            return new DiffResult { RawText = raw, Truncated = truncated };
        }

        private static DiffResult LoadAddedFile(string repo, string path)
        {
            string fullPath = Path.Combine(repo, path);
            if (!File.Exists(fullPath))
                return new DiffResult { Notice = "파일을 찾지 못했습니다: " + path };

            try
            {
                var info = new FileInfo(fullPath);
                int toRead = (int)Math.Min(info.Length, MAX_FILE_READ_BYTES);
                byte[] buffer = new byte[toRead];
                int read = 0;
                using (FileStream fs = File.OpenRead(fullPath))
                {
                    while (read < toRead)
                    {
                        int n = fs.Read(buffer, read, toRead - read);
                        if (n <= 0)
                            break;
                        read += n;
                    }
                }

                if (LooksBinary(buffer, read))
                    return new DiffResult { Notice = $"새 바이너리 파일이라 텍스트 미리보기를 지원하지 않습니다 (크기: {info.Length / 1024.0:0.0}KB)." };

                string text = Encoding.UTF8.GetString(buffer, 0, read);
                var sb = new StringBuilder(text.Length + 256);
                foreach (string line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                    sb.Append("+ ").Append(line).Append('\n');
                return new DiffResult
                {
                    RawText = sb.ToString(),
                    Notice = "새로 추가된 파일입니다.",
                    Truncated = info.Length > MAX_FILE_READ_BYTES,
                };
            }
            catch (Exception e)
            {
                return new DiffResult { Notice = "파일을 읽지 못했습니다: " + e.Message };
            }
        }

        #endregion

        #region [ 스타일 (Styles) ]

        private void InitStyles()
        {
            if (_normalStyle != null)
                return;

            _normalStyle = new GUIStyle(EditorStyles.label) { wordWrap = false };
            _addStyle = new GUIStyle(_normalStyle) { normal = { textColor = new Color(0.35f, 0.8f, 0.4f) } };
            _delStyle = new GUIStyle(_normalStyle) { normal = { textColor = new Color(0.95f, 0.4f, 0.4f) } };
            _hunkStyle = new GUIStyle(_normalStyle) { normal = { textColor = new Color(0.45f, 0.75f, 0.95f) } };
            _metaStyle = new GUIStyle(_normalStyle) { normal = { textColor = new Color(0.6f, 0.6f, 0.6f) } };
        }

        private GUIStyle GetLineStyle(string line)
        {
            if (string.IsNullOrEmpty(line))
                return _normalStyle;
            if (line.StartsWith("@@", StringComparison.Ordinal))
                return _hunkStyle;
            if (line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal)
                || line.StartsWith("diff --git ", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal))
                return _metaStyle;
            if (line.StartsWith("+", StringComparison.Ordinal))
                return _addStyle;
            if (line.StartsWith("-", StringComparison.Ordinal))
                return _delStyle;
            return _normalStyle;
        }

        #endregion
    }
}
