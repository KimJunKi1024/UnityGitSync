# -*- coding: utf-8 -*-
"""Git Sync 공용 모듈: 설정 읽기, 저장소 찾기, git 실행, 커밋 설명 형식.

커밋 설명 형식 (고정, 이 밖의 내용은 적지 않음):

    2026-11-11 PM 5:24

    작업 내용
    - 튜토리얼 대사 고치기

    파일: 추가 1, 수정 2
    총 작업한 내용: 3개
"""
import datetime
import json
import os
import subprocess
import sys
import tempfile
import time

SETTINGS_FILE = os.path.join("ProjectSettings", "GitSyncSettings.json")          # 공용 (Git에 올라감)
LOCAL_SETTINGS_FILE = os.path.join("UserSettings", "GitSyncLocalSettings.json")  # 이 PC만 (Git에서 빠짐)
LOCAL_KEYS = ("repo", "autoSummary")  # PC마다 다른 값: 개인 파일 → (키가 없으면) 공용 파일의 옛 값 → 기본값
DEFAULT_SETTINGS = {
    "repo": "",                  # 비우면 프로젝트 폴더가 들어 있는 Git 저장소
    "branch": "main",
    "remote": "origin",
    "pushIntervalMinutes": 60,
    "bundleCommit": True,
    "workLogEntriesDir": "",     # 비우면 작업 기록 연동 끔 (프로젝트 폴더 기준 상대 경로)
    "autoSummary": "off",        # off | claude
}
WORK_HEADER = "작업 내용"
MIB = 1024 * 1024
LARGE_FILE_WARN_BYTES = 50 * MIB     # GitHub가 경고하는 크기
LARGE_FILE_LIMIT_BYTES = 100 * MIB   # GitHub가 받지 않는 크기 (푸시가 거절됨)


def fail(message):
    """오류 메시지를 표준 오류로 보내고 종료 코드 1로 끝냅니다."""
    sys.stdout.flush()
    print(message, file=sys.stderr)
    sys.exit(1)


def setup_console():
    """Windows 콘솔·파이프에서도 한글이 깨지지 않게 표준 출력을 UTF-8로 맞춥니다."""
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8", errors="replace")
        except (AttributeError, ValueError):
            pass


def read_settings_file(path):
    """설정 JSON 파일을 dict로 읽습니다. 파일이 없으면 빈 dict, 읽지 못하면 오류 종료."""
    if not os.path.isfile(path):
        return {}
    try:
        with open(path, encoding="utf-8-sig") as f:
            data = json.load(f)
    except (OSError, ValueError) as e:
        fail(f"설정 파일을 읽지 못했습니다: {path}\n{e}")
    if not isinstance(data, dict):
        fail(f"설정 파일을 읽지 못했습니다: {path}\nJSON 객체가 아닙니다.")
    return data


def load_settings(project):
    """설정을 읽어 기본값과 합칩니다. C# GitSyncSettings.Load와 같은 규칙.

    공용 값은 ProjectSettings/GitSyncSettings.json에서, PC마다 다른 값(repo·autoSummary)은
    UserSettings/GitSyncLocalSettings.json에서 읽습니다. 개인 파일에 그 키가 없으면 공용 파일의 옛 값(1.6.0 이하)을 씁니다.
    """
    settings = dict(DEFAULT_SETTINGS)
    shared = read_settings_file(os.path.join(project, SETTINGS_FILE))
    local = read_settings_file(os.path.join(project, LOCAL_SETTINGS_FILE))
    for key in DEFAULT_SETTINGS:
        if key in LOCAL_KEYS and local.get(key) is not None:
            settings[key] = local[key]
        elif shared.get(key) is not None:
            settings[key] = shared[key]
    # 경로 값은 앞뒤 공백·따옴표를 뺌 (탐색기에서 '경로로 복사'한 값은 따옴표가 붙어 옴). C# GitSyncSettings.CleanPath와 같은 규칙
    for key in ("repo", "workLogEntriesDir"):
        settings[key] = str(settings.get(key) or "").strip().strip("\"'").strip()
    return settings


# ───────── 푸시 카운트 상태 (<프로젝트>/Library/GitSync/push_state.json, PC마다 따로, Git에 안 올라감) ─────────

def push_state_path(project):
    return os.path.join(project, "Library", "GitSync", "push_state.json")


def load_push_state(project):
    path = push_state_path(project)
    if os.path.isfile(path):
        try:
            with open(path, encoding="utf-8") as f:
                data = json.load(f)
            return {"last_push": data.get("last_push"), "timer_start": data.get("timer_start")}
        except (OSError, ValueError, AttributeError):
            pass
    return {"last_push": None, "timer_start": None}


def save_push_state(project, state):
    path = push_state_path(project)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(state, f, ensure_ascii=False, indent=2)


def now():
    return datetime.datetime.now().replace(microsecond=0)


def start_timer_if_stopped(project):
    """푸시 카운트가 멈춰 있으면 지금부터 셉니다. 시작했으면 시작 시각(ISO), 이미 세는 중이면 빈 문자열."""
    state = load_push_state(project)
    if state["timer_start"]:
        return ""
    state["timer_start"] = now().isoformat()
    save_push_state(project, state)
    return state["timer_start"]


def run_git(repo, *args, check=True, input_text=None):
    """git 명령을 실행하고 표준 출력을 돌려줍니다. check면 실패 시 종료."""
    r = subprocess.run(["git", "-c", "core.quotepath=false", "-C", repo, *args],
                       capture_output=True, text=True, encoding="utf-8", errors="replace",
                       input=input_text)
    if check and r.returncode != 0:
        fail(f"git {' '.join(args)} 실패:\n{r.stderr.strip()}")
    return r.stdout


def resolve_paths(project_arg, settings, repo_arg=""):
    """(프로젝트 폴더, 저장소 폴더, 저장소 안에서 프로젝트 폴더의 상대 경로)를 돌려줍니다.

    저장소 순서: --repo → 설정 repo(프로젝트 기준 상대 경로 가능) → 프로젝트 폴더가 들어 있는 저장소.
    """
    project = os.path.abspath(project_arg or os.getcwd())
    repo = repo_arg or settings.get("repo") or ""
    if repo:
        repo = repo if os.path.isabs(repo) else os.path.join(project, repo)
    else:
        r = subprocess.run(["git", "-C", project, "rev-parse", "--show-toplevel"],
                           capture_output=True, text=True, encoding="utf-8", errors="replace")
        if r.returncode != 0:
            fail(f"Git 저장소를 찾지 못했습니다: {project}\n프로젝트 폴더를 저장소 안에 두거나 설정의 repo를 지정하세요.")
        repo = r.stdout.strip()
    repo = os.path.abspath(repo)
    if not os.path.isdir(repo):
        fail(f"저장소 폴더가 없습니다: {repo}")
    prefix = os.path.relpath(project, repo).replace("\\", "/")
    if prefix == ".":
        prefix = ""
    elif prefix.startswith(".."):
        prefix = ""  # 프로젝트가 저장소 밖에 있음 (경로 핑만 안 됨)
    return project, repo, prefix


# ───────── 큰 파일 ─────────

def format_size(size):
    return f"{size / MIB:.1f}MB"


def blob_sizes(repo, shas):
    """{blob 해시: 크기}. blob이 아니거나 없는 해시는 빠짐."""
    shas = [s for s in dict.fromkeys(shas) if s]
    if not shas:
        return {}
    r = subprocess.run(["git", "-C", repo, "cat-file", "--batch-check"], input="\n".join(shas) + "\n",
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    sizes = {}
    for line in r.stdout.splitlines():
        parts = line.split()
        if len(parts) == 3 and parts[1] == "blob" and parts[2].isdigit():
            sizes[parts[0]] = int(parts[2])
    return sizes


def changed_blobs(repo, *diff_args, env=None):
    """`git diff --raw <diff_args>`에서 새 내용의 [(경로, 크기)] (삭제 제외).

    Git에 실제로 들어가는 내용의 크기라, Git LFS로 관리하는 파일은 작은 포인터 크기로 나옵니다.
    """
    r = subprocess.run(["git", "-c", "core.quotepath=false", "-C", repo, "diff", "--raw", "-z", "--no-renames", "--no-abbrev", *diff_args],
                       capture_output=True, text=True, encoding="utf-8", errors="replace", env=env)
    if r.returncode != 0:
        fail(f"git diff {' '.join(diff_args)} 실패:\n{r.stderr.strip()}")
    tokens = r.stdout.split("\0")
    entries = []
    for i in range(0, len(tokens) - 1, 2):
        fields = tokens[i].lstrip(":").split()
        if len(fields) < 5 or fields[4].startswith("D") or not fields[3].strip("0"):
            continue
        entries.append((tokens[i + 1], fields[3]))
    sizes = blob_sizes(repo, [sha for _, sha in entries])
    return [(path, sizes.get(sha, 0)) for path, sha in entries]


def history_blobs(repo, *rev_args):
    """`git rev-list --objects <rev_args>`에 들어 있는 파일 내용의 [(경로, 크기)]."""
    rows = []
    for line in run_git(repo, "rev-list", "--objects", *rev_args).splitlines():
        sha, _, path = line.partition(" ")
        if path:
            rows.append((path, sha))
    sizes = blob_sizes(repo, [sha for _, sha in rows])
    return [(path, sizes[sha]) for path, sha in rows if sha in sizes]


def lfs_tracked(repo, paths):
    """paths 중 .gitattributes로 Git LFS 관리(filter=lfs)인 경로."""
    if not paths:
        return set()
    r = subprocess.run(["git", "-c", "core.quotepath=false", "-C", repo, "check-attr", "-z", "--stdin", "filter"],
                       input="\0".join(paths) + "\0", capture_output=True, text=True, encoding="utf-8", errors="replace")
    tokens = r.stdout.split("\0")
    return {tokens[i] for i in range(0, len(tokens) - 2, 3) if tokens[i + 2] == "lfs"}


def large_files_text(files):
    return "\n".join(f"  - {path} ({format_size(size)})" for path, size in files)


def oversized_message(files):
    """100MB가 넘어 GitHub가 받지 않는 파일 안내."""
    return (f"GitHub는 {LARGE_FILE_LIMIT_BYTES // MIB}MB가 넘는 파일을 받지 않습니다:\n" + large_files_text(files)
            + "\n→ 커밋에서 빼고 .gitignore에 넣거나, 꼭 올려야 하면 Git LFS로 관리하세요 (git lfs track \"*.확장자\").")


def has_head(repo):
    """첫 커밋이 있는지."""
    r = subprocess.run(["git", "-C", repo, "rev-parse", "--verify", "-q", "HEAD"], capture_output=True)
    return r.returncode == 0


def current_branch(repo):
    """지금 있는 브랜치 이름. 브랜치가 아닌 곳(detached HEAD)이면 빈 문자열. 첫 커밋 전이어도 이름은 나옴."""
    r = subprocess.run(["git", "-C", repo, "symbolic-ref", "--short", "-q", "HEAD"],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    return r.stdout.strip() if r.returncode == 0 else ""


# 진행 중인 Git 작업 표시 파일 → 이름 (이 상태에서 커밋·푸시하면 병합·리베이스가 엉킴)
IN_PROGRESS_MARKERS = [
    ("MERGE_HEAD", "병합(merge)", "git merge --continue / --abort"),
    ("rebase-merge", "리베이스(rebase)", "git rebase --continue / --abort"),
    ("rebase-apply", "리베이스(rebase)·am", "git rebase --continue / --abort (am이면 git am --continue / --abort)"),
    ("CHERRY_PICK_HEAD", "체리픽(cherry-pick)", "git cherry-pick --continue / --abort"),
    ("REVERT_HEAD", "되돌리기(revert)", "git revert --continue / --abort"),
    ("BISECT_LOG", "이분 탐색(bisect)", "git bisect reset"),
]


def find_operation(repo):
    """진행 중인 병합·리베이스 등이 있으면 (이름, 끝내는 명령), 없으면 None."""
    for marker, name, hint in IN_PROGRESS_MARKERS:
        path = run_git(repo, "rev-parse", "--git-path", marker, check=False).strip()
        if path and os.path.exists(path if os.path.isabs(path) else os.path.join(repo, path)):
            return name, hint
    return None


def operation_in_progress(repo):
    """진행 중인 병합·리베이스 등이 있으면 그 이름, 없으면 빈 문자열."""
    found = find_operation(repo)
    return found[0] if found else ""


def fail_if_in_progress(repo, action):
    """병합·리베이스 등이 끝나지 않았으면 멈춤."""
    found = find_operation(repo)
    if found:
        fail(f"{found[0]}이(가) 아직 끝나지 않았습니다. 마무리하거나 취소한 뒤 {action}하세요. ({action}하지 않음)\n  {found[1]}")


def fail_if_detached(repo, action):
    """브랜치가 아닌 커밋(detached HEAD)이면 멈춤: 여기서 만든 커밋은 브랜치를 옮기는 순간 어디에도 속하지 않게 됨."""
    if not current_branch(repo):
        fail(f"지금 브랜치가 아닌 커밋(detached HEAD)에 있습니다. {action}하지 않습니다.\n"
             "  브랜치로 돌아가거나(git checkout main) 여기서 새 브랜치를 만드세요(git checkout -b 새이름).")


def run_quiet(args, timeout):
    """출력을 받지 않고 실행해 종료 코드를 돌려줍니다. 시간이 지나면 하위 프로세스까지 끝내고 None.

    출력을 파이프로 받으면 Windows에서는 시간 초과 뒤에도 git-remote-https·자격 증명 관리자 같은
    하위 프로세스가 파이프를 쥐고 있어 끝없이 기다릴 수 있으므로 출력은 버립니다.
    """
    proc = subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        return proc.wait(timeout=timeout)
    except subprocess.TimeoutExpired:
        kill_tree(proc)
        return None


def run_quiet_with_error(args, timeout, allow_login=False):
    """run_quiet과 같지만 표준 오류를 임시 파일로 받아 (종료 코드, 오류 내용)을 돌려줍니다. 시간 초과면 코드는 None.

    파이프 대신 파일로 받으므로 하위 프로세스가 남아 있어도 기다리다 멈추지 않습니다.
    allow_login이면 1.0.1처럼 입력을 물려주고 GIT_TERMINAL_PROMPT를 빼서, 자격 증명 관리자가 저장된 로그인을 쓰거나
    로그인 창을 띄울 수 있게 합니다 (Unity에서 실행하면 입력을 끊은 상태로는 비공개 저장소 로그인을 못 받는 경우가 있음).
    """
    env = None
    stdin = subprocess.DEVNULL
    if allow_login:
        env = dict(os.environ)
        env.pop("GIT_TERMINAL_PROMPT", None)
        stdin = None
    with tempfile.TemporaryFile() as err:
        proc = subprocess.Popen(args, stdin=stdin, stdout=subprocess.DEVNULL, stderr=err, env=env)
        try:
            code = proc.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            kill_tree(proc)
            code = None
        err.seek(0)
        text = err.read().decode("utf-8", errors="replace").strip()
    return code, text


NETWORK_RETRY_DELAY_SECONDS = 3


def run_network(args, timeout):
    """원격에 접속하는 git 명령(fetch 등)을 실행합니다. (종료 코드, 표준 오류) — 시간 초과면 코드는 None.

    - 로그인 허용(run_quiet_with_error의 allow_login): Unity에서 실행해도 저장된 GitHub 로그인을 쓰거나 로그인 창을 띄움.
      1.2.0~1.5.0은 입력을 끊고 GIT_TERMINAL_PROMPT=0으로 실행해 Unity에서 비공개 저장소 로그인을 받지 못했음.
    - 제한 시간: 로그인을 기다리다 끝없이 멈추지 않도록. 시간이 지나면 하위 프로세스까지 끝냄.
    - 실패하면 3초 뒤 한 번 더: GitHub Desktop이 같은 순간에 fetch해 잠금 충돌로 실패하는 경우.
    여러 번 실행해도 결과가 같은 명령(fetch·ls-remote)에만 씁니다. push는 push_ref처럼 결과를 확인해서 처리합니다.
    """
    code, error = run_quiet_with_error(args, timeout, allow_login=True)
    if code in (0, None):
        return code, error
    time.sleep(NETWORK_RETRY_DELAY_SECONDS)
    retry_code, retry_error = run_quiet_with_error(args, timeout, allow_login=True)
    return retry_code, (retry_error or error)


def network_failure_message(remote, failed, error_text, code):
    """원격 접속 실패를 '무엇을 못 했는지 → 할 일 → git 오류' 순서의 안내로 만듭니다. failed 예: "원격(origin)을 확인하지 못했습니다"."""
    hint = explain_remote_error(remote, error_text)
    lines = [line.strip() for line in (error_text or "").splitlines() if line.strip()]
    detail = " / ".join(lines[-3:]) if lines else "(git이 오류 내용을 남기지 않았습니다)"
    return (f"{failed}. 푸시하지 않습니다.\n"
            + (f"→ {hint}\n" if hint else "→ 잠시 뒤 다시 푸시해 보고, 같으면 아래 git 오류를 알려 주세요.\n")
            + f"git 오류(종료 코드 {code}): {detail}")


def explain_remote_error(remote, error_text):
    """원격 접속(fetch·push) 실패 원인을 개발자가 아니어도 알 수 있는 말로 바꿉니다. 모르는 오류면 빈 문자열."""
    text = (error_text or "").lower()
    if "[rejected]" in text or "fetch first" in text or "non-fast-forward" in text:
        return "원격에 이 PC에 없는 커밋이 생겼습니다. GitHub Desktop에서 먼저 받아서(Pull) 합친 뒤 다시 푸시하세요."
    if "cannot lock ref" in text or ".lock" in text:
        return ("GitHub Desktop 같은 다른 프로그램이 같은 순간에 원격을 확인하고 있었습니다. "
                "잠시 뒤 다시 푸시하면 됩니다.")
    if ("authentication failed" in text or "error: 403" in text or "permission" in text or "denied" in text
            or "could not read username" in text or "terminal prompts disabled" in text):
        return ("GitHub 로그인이나 저장소 권한 문제입니다. GitHub Desktop에서 로그인돼 있는지(File → Options → Accounts), "
                "팀 저장소에 초대돼 있는지 확인하세요.")
    if "repository not found" in text or "does not appear to be a git repository" in text:
        return (f"원격({remote})의 저장소를 찾지 못했습니다. 팀 저장소에 초대돼 있는지, "
                "설정의 '원격 이름'이 origin인지 확인하세요.")
    if ("could not resolve host" in text or "failed to connect" in text or "timed out" in text
            or "unable to access" in text):
        return "인터넷에 연결돼 있는지 확인한 뒤 다시 푸시하세요."
    return ""


def kill_tree(proc):
    """프로세스와 그 하위 프로세스를 함께 끝냅니다 (Windows는 .cmd·git이 띄운 프로세스까지)."""
    if os.name == "nt":
        subprocess.run(["taskkill", "/PID", str(proc.pid), "/T", "/F"], capture_output=True)
    else:
        proc.kill()
    try:
        proc.communicate(timeout=5)
    except (subprocess.TimeoutExpired, ValueError):
        pass


def summary_line(now=None):
    """커밋 요약 줄: "2026-11-11 PM 5:24"."""
    now = now or datetime.datetime.now()
    hour = now.hour % 12 or 12
    return f"{now:%Y-%m-%d} {'AM' if now.hour < 12 else 'PM'} {hour}:{now:%M}"


def count_kinds(name_status):
    """git --name-status 줄 목록 → {"A": n, "M": n, "D": n, "R": n}."""
    counts = {}
    for row in name_status:
        kind = row.split("\t")[0][:1]
        if kind in ("C", "T", "U", "X", "B", ""):
            kind = "M"
        counts[kind] = counts.get(kind, 0) + 1
    return counts


def file_count_lines(name_status):
    """"파일: 추가 1, 수정 2\\n총 작업한 내용: 3개" (0인 종류는 뺌)."""
    order = [("A", "추가"), ("M", "수정"), ("D", "삭제"), ("R", "이동")]
    counts = count_kinds(name_status)
    parts = [f"{name} {counts[k]}" for k, name in order if counts.get(k)]
    return "파일: " + ", ".join(parts) + f"\n총 작업한 내용: {sum(counts.values())}개"


def build_message(work_items, name_status, now=None):
    """작업 내용 목록과 파일 수로 커밋 설명 전체를 만듭니다."""
    lines = [summary_line(now), "", WORK_HEADER]
    lines += [f"- {item}" for item in work_items]
    lines += ["", file_count_lines(name_status)]
    return "\n".join(lines) + "\n"


def parse_work_items(message):
    """커밋 설명에서 "작업 내용" 아래 "- " 줄들을 꺼냅니다(빈 줄에서 끝)."""
    items, inside = [], False
    for line in message.splitlines():
        text = line.strip()
        if text == WORK_HEADER:
            inside = True
            continue
        if inside:
            if not text:
                break
            if text.startswith("- "):
                items.append(text[2:].strip())
    return items


RULE_CATEGORIES = [
    ("스크립트", (".cs",)),
    ("씬", (".unity",)),
    ("프리팹", (".prefab",)),
    ("이미지", (".png", ".jpg", ".jpeg", ".psd", ".tga", ".gif", ".bmp", ".tif", ".tiff", ".svg", ".webp", ".exr", ".hdr")),
]
KIND_VERBS = {"A": "추가", "M": "수정", "D": "삭제", "R": "이동"}
MAX_NAMES = 3


def rule_summary(name_status):
    """파일 종류·이름으로 만든 한 줄 요약. 예: "스크립트 2개 수정: A, B / 씬 Village 수정"."""
    groups = {}   # 분류 이름 → [(종류, 표시 이름)]
    metas = []
    for row in name_status:
        cols = row.split("\t")
        kind = cols[0][:1]
        kind = kind if kind in KIND_VERBS else "M"
        path = cols[-1]
        base = os.path.basename(path)
        if base.endswith(".meta"):
            metas.append(kind)
            continue
        ext = os.path.splitext(base)[1].lower()
        category = next((name for name, exts in RULE_CATEGORIES if ext in exts), "기타")
        shown = base if category == "기타" else os.path.splitext(base)[0]
        groups.setdefault(category, []).append((kind, shown))

    def verb(kinds):
        unique = set(kinds)
        return KIND_VERBS[unique.pop()] if len(unique) == 1 else "변경"

    parts = []
    for category in [c for c, _ in RULE_CATEGORIES] + ["기타"]:
        items = groups.get(category)
        if not items:
            continue
        v = verb(k for k, _ in items)
        names = sorted(dict.fromkeys(n for _, n in items))
        if len(items) == 1:
            parts.append(f"{category} {names[0]} {v}")
        else:
            text = ", ".join(names[:MAX_NAMES]) + (f" 외 {len(names) - MAX_NAMES}개" if len(names) > MAX_NAMES else "")
            parts.append(f"{category} {len(items)}개 {v}: {text}")
    if not parts and metas:
        parts.append(f"메타 파일 {len(metas)}개 {verb(metas)}")
    return " / ".join(parts) if parts else "바뀐 파일 없음"
