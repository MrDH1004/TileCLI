# TileCLI

윈도우 데스크톱에 떠 있는 **터미널 창들을 골라 한 번에 자동 정렬**하는 단일 포터블 유틸리티.
tmux/wmux 같은 "한 창 안 패널 분할"이 아니라 **실제 OS 창을 이동·리사이즈**해서 화면에 타일링한다.
Claude Code·GPT CLI·Gemini CLI를 여러 개 띄워 쓰는 작업 환경을 한 번에 정돈하는 데 특화됐다.

C# / .NET 9 / WinForms · 자체포함 단일 exe(win-x64). 창 제목에 버전 표시(`TileCLI vX.Y.Z`), **GitHub 릴리스 기반 자동 업데이트** 내장.

---

## 주요 기능

### 창 탐지 · 분류
- **자동 탐지 + 수동 체크**: 실행 중인 터미널(Windows Terminal·cmd·PowerShell·Git Bash 등)을 콘솔 창 휴리스틱으로 폭넓게 탐지해 목록으로 보여주고, 체크박스로 정렬 대상을 고른다(아무것도 체크 안 하면 전체 대상).
- **Claude / GPT / Gemini / 서버 구분**: 각 터미널이 Claude(`claude`)·GPT CLI(`codex` 등)·Gemini CLI(`gemini`)·일반 콘솔 중 무엇인지 "종류" 열에 표시(Claude=주황, GPT=초록, Gemini=파랑 강조). 2단계 판별 —
  1. **창 제목 접두 마커**(창별 정확): 제목이 `✳`로 시작→Claude, `codex`/`gpt`로 시작→GPT, Gemini 상태 아이콘(`◇  Ready (폴더)`·`✦  작업 중`·`✋  Action Required`·`⏲`) 또는 `gemini`로 시작→Gemini. Windows Terminal은 모든 창이 **한 프로세스**라 프로세스 트리로는 창별 구분이 안 되므로 제목으로 판별한다.
  2. **프로세스 트리**(폴백): 제목에 마커가 없으면 창의 프로세스 자손에 `claude`/`codex`가 있는지로 판별(cmd/conhost 등 프로세스 분리 창에 정확). 단, Windows Terminal 같은 **공유 프로세스 호스트**는 옆 창의 CLI가 오검출되지 않도록 폴백을 건너뛰고 일반 콘솔로 둔다.
  - 마커/프로세스명은 `config.env`(`ClaudeTitleMarkers`·`GptTitleMarkers`·`GptProcessNames`)에서 조정 가능.
- **판별된 CLI만 표시(옵션)**: `판별된 CLI(Claude·GPT·Gemini) 창만 표시`를 켜면 종류를 특정할 수 없는 일반 콘솔은 목록에서 숨긴다.
- **드래그 순서 변경**: 목록에서 창을 드래그해 배치 순서를 바꾼다(위→아래 순서대로 타일 배치).

### 정렬 · 타일링
- **⚡ 자동 배치**: 영역 가로세로 비율로 방향을 고른다 — 넓은 모니터면 세로로 긴 창을 좌우로 나란히(`가로 분할`), 높으면 위아래로(`세로 분할`). 창 개수가 늘어도 그리드로 바꾸지 않는다(그리드는 직접 고를 때만). 아무 방향도 고른 적 없을 때의 기본도 `가로 분할`.
- **방향 정렬**: `가로 분할`(좌우 N열) / `세로 분할`(상하 N행) / `그리드`(균형 격자). 칸 수는 대상 창 개수에 맞춰 자동 산출.
- **딱 붙는 타일(틈 제거)**: 항상 간격 0으로 작업영역을 꽉 채운다. 인접 창의 내부 경계를 1px 겹쳐 직선 경계의 틈을 없애고, DWM 확장 프레임을 보정해 보이는 테두리를 밀착한다. (참고: 타일 창 모서리 각지게 시도는 cmd/conhost엔 적용되지만 **Windows Terminal은 자체 렌더링으로 무시**해 둥근 모서리를 유지 — WT 한계.)
- **인접 창 연동(붙여서 조정)**: 타일 배치 후 창들이 공유 경계로 묶인다. 한 창의 경계를 드래그하면 **드래그 도중 실시간으로** 맞닿은 옆 창들이 같은 경계선을 따라 함께 조정돼 빈틈·겹침 없이 붙어 있는다(Windows 스냅 그룹처럼). 정렬 그룹 체크박스로 on/off(기본 on).
- **정렬 제외(제외 그룹)**: 목록은 `정렬 대상` / `제외` 두 그룹으로 나뉜다. 특정 창을 정렬에서 빼려면 우클릭 `정렬에서 제외`(다시 `정렬에 포함`)하거나, 그룹 사이 절취선 위아래로 **드래그**해 옮긴다. 절취선은 항상 표시된다. `AI(Claude·GPT) 아닌 창은 정렬에서 제외` 옵션(기본 on)을 켜면 CLI가 아닌 일반 콘솔이 자동으로 제외 그룹에 들어간다.
- **새 일반 터미널 자동 정리**: 앱이 떠 있는 동안 새로 열린 일반(AI 아닌) 터미널은 `제외` 그룹에 넣는다(아래 옵션이 켜져 있으면 최소화). 그 창에서 나중에 claude/codex를 실행해 AI 창이 되면 제외를 풀고 다시 보이게 한 뒤 재배치한다. 앱 시작 때 이미 열려 있던 창과 TileCLI가 여는 세션 창(제목 마커 `✳`/`codex`)은 대상이 아니다.
- **일괄 제어**: `전체 최소화` / `전체 다시 보이기` / `정렬 직전 복원`(정렬 취소 — 각 창의 정렬 직전 위치·크기로 무손실 복귀).

### 멀티 모니터
- **실제 배치 맵**: 연결된 모니터를 실제 배열(가로·세로 스택)대로 정사각형 박스로 표시하고 클릭해 대상 모니터를 고른다.
- **Windows 번호 일치**: 박스 번호는 Windows 디스플레이 설정의 식별 번호(`\\.\DISPLAYN`의 N)와 동일. 주 모니터는 "주" 표시.
- **걸쳐 배치**: 여러 모니터를 하나의 영역으로 걸쳐(`모니터 걸침` 체크) 배치. 꺼져 있으면 한 개만 선택(라디오처럼).

### 작업 세트(창 배치 저장/복원)
- 현재 열린 터미널들의 **위치·크기·모니터를 통째로 저장**하고 **원클릭으로 복원**한다.
- 저장 시 열려 있던 Claude 창을 최근 세션(cwd)과 연결해 저장한다.
- **적용(복원)**: 열린 창은 저장 위치로 이동하고, **창이 닫혀 있던 Claude 세션은 `claude -c`로 재실행**한 뒤 새 터미널이 뜨는 대로 저장 위치에 자동 배치한다. → "저장 → 다 끄기 → 적용" 시 세션까지 되살아난다.
  - 여러 세션 복원은 순차 처리한다(하나 띄우고 창이 뜰 때까지 대기 → 배치 → 다음). 여러 `wt`를 동시에 띄워 초기화 중 옮기면 일부 창의 한글 입력이 깨지던 문제를 막기 위함.
  - 한계: Windows Terminal 단일 프로세스 특성상 "어느 창=어느 세션" 정확 매칭은 불가라, 세션 집합은 정확하되 위치 대응은 최근성 기준 근사다.
- `worksets.json`(exe 옆)에 저장. 적용 직전 스냅샷을 남겨 `정렬 직전 복원`으로 되돌릴 수 있다.
- **재실행 복원(자동)**: 열린 창·순서·위치·연결 세션을 `(자동) 마지막 상태` 작업 세트로 계속 자동 저장한다(창 변화·정렬·종료 시, Windows 종료 중엔 터미널이 먼저 닫혀도 덮어쓰지 않게 동결). 앱을 다시 켜면 이 세트를 자동 적용 — 열린 창은 제자리로, 닫힌 세션은 순차 재실행(Claude `claude -c`, GPT `codex resume <id>`) 후 배치. 창↔세션 연결은 창 제목 = 세션 이름 정확 일치 우선, 나머지는 최근성 근사. 옵션 `재실행 시 세션·배치 복원`(기본 켜짐)으로 끌 수 있다. 모니터 선택·정렬 방향은 `config.env`에 저장된다. 재시작 때 **이미 열려 있는 창은 옮기지 않는다**(지금 자리 유지) — 닫힌 세션만 저장된 자리에 다시 띄운다.

### 창 자동 배치(감시 모드)
- 터미널 창이 **열리거나 닫히면** 마지막 방향으로 **자동 재배치**한다(정렬 그룹 `창 자동 배치` 체크). 저주파 폴링 방식이라 UI를 막지 않는다.

### 최근 세션 복구/관리 (Claude · GPT · Gemini)
- `~/.claude/projects`(Claude)·`~/.codex/sessions`(GPT CLI)·`~/.gemini/tmp/*/chats`(Gemini CLI)를 읽어 최근 세션을 프로젝트(cwd) 단위로 표시한다(GPT는 초록, Gemini는 파랑 별 아이콘, 종류를 툴팁에 표기).
- **자동 갱신**: 세션 폴더 변경을 감시해 목록을 자동으로 갱신한다(새로고침 불필요, 약 5초 주기·백그라운드 스캔). 선택·스크롤 위치는 유지되고, 창이 최소화돼 있으면 다시 보일 때 갱신한다.
- **이어하기**(또는 더블클릭): 종류에 맞는 명령으로 새 터미널을 띄운다 — Claude=`claude -c`, GPT=`codex resume <id>`, Gemini=`gemini --resume <id>`(id 없으면 `--resume latest`). 상속된 `CLAUDECODE` 등 변수를 제거하고 컬러 힌트를 넣어 색상이 정상 출력된다.
- **세션 이름으로 터미널 제목 설정**: 세션을 열 때 WT 탭 제목을 세션 이름으로 고정한다(`--title` + `--suppressApplicationTitle`). 프로젝트가 git이면 원격 저장소 이름(`origin`)을, 아니면 폴더 이름을 쓴다. (Claude 창은 앞에 `✳` 마커를 붙여 재탐지 시 Claude로 정확히 분류된다.)
- 우클릭 메뉴: `세션 이어하기`(이어서: Claude `claude -c` / GPT `codex resume` / Gemini `gemini --resume`) · `세션 새로 하기`(새로: Claude `claude` / GPT `codex` / Gemini `gemini`) · `탐색기에서 폴더 열기` · `앱에서 삭제`(목록 숨김, 파일 보존) · `세션 저장폴더 삭제`(세션 저장 폴더를 **휴지통**으로 이동, 코드 폴더는 안 건드림).
- **새 프로젝트**(세션 패널 폴더+ 아이콘): 작업 폴더·프로젝트 이름·시작할 CLI(Claude/GPT/Gemini)를 고르면 작업 폴더 아래에 새 폴더를 만들고 그 폴더에서 새 세션을 띄운다(Claude `claude`, GPT `GptNewCmd`, Gemini `GeminiNewCmd`). 이미 있는 폴더면 그 폴더에서 시작할지 묻는다. 작업 폴더·마지막 CLI 선택은 `config.env`(`ProjectsRoot`·`NewProjectKind`)에 기억.
- 목록 다중 선택 지원. 목록의 창 제목은 주기적으로 실제 창 제목과 동기화된다.
- 명령·폴더는 `config.env`(`GptSessionsDir`·`GptResumeCmd`·`GptNewCmd`)로 조정 가능.

### 터미널 목록 관리
- **강제 종료**: 목록에서 창을 우클릭 → `강제 종료`. Windows Terminal 창은 `WM_CLOSE`로 해당 창만 닫고, 그 외는 프로세스를 종료한다(확인 후 실행).

### 편의 · 옵션
- **옵션 창**(톱니 아이콘)에 아래를 모았다.
  - `X를 누르면 트레이로 숨김 (끄면 작업표시줄에 최소화)`(기본 꺼짐, `KeepInTaskbar`의 반대): X는 어느 쪽이든 종료하지 않는다
  - `Windows 시작 시 자동 실행`: `HKCU\...\Run`에 현재 exe 경로로 등록. 경로가 바뀌면 다음 실행 시 현재 경로로 자동 갱신(관리자 권한 불필요).
  - `판별된 CLI(Claude·GPT) 창만 표시`
  - `AI(Claude·GPT) 아닌 창은 정렬에서 제외`(기본 켜짐)
  - `제외 항목 자동 최소화`(기본 켜짐): 제외 그룹에 새로 들어가는 창(새 일반 창·우클릭/드래그 제외·위 옵션)을 최소화. 켤 때 지금 제외된 창도 최소화. 꺼져 있으면 제외만 하고 그대로 둔다. 제외 항목 우클릭 `창 최소화`로 수동 최소화도 가능.
  - `재실행 시 세션·배치 복원`(기본 켜짐): 위 '재실행 복원(자동)'.
  - 테마(다크/라이트) · 전역 단축키 · 프로파일.
- **전역 단축키**: 자동/가로/세로/그리드에 전역 단축키 바인딩. 저장 시 앱 내부 중복·다른 프로그램 충돌 검사. 트레이에 숨겨져 있어도 동작.
- **중복 실행 방지**: 이미 실행 중일 때 다시 실행하면 새로 뜨지 않고 실행 중인 창이 앞으로 나온다(최소화·트레이 숨김 상태 포함).
- **트레이**: X는 종료하지 않는다 — 기본은 작업표시줄에 최소화, 옵션을 켜면 트레이로 숨김. 완전 종료는 상단 바 오른쪽 끝 ⏻ 버튼 또는 트레이 메뉴. 트레이 아이콘은 창이 떠 있든 아니든 **항상 표시**된다. 트레이 메뉴에 `업데이트 확인`이 있다.
- **프로파일**: 배치 스타일(방향+모니터)을 이름 붙여 저장하고 다시 적용. `profiles.json`.
- **테마**: 다크 프리미엄(네이비+골드) / 라이트 전환. 손으로 그린 GDI+ 벡터 아이콘(폰트 글리프 미사용), 라운드 버튼(누름 애니), 0.5초 툴팁.

### 버전 · 자동 업데이트
- 창 제목에 현재 버전을 표시한다(`TileCLI vX.Y.Z`). 버전은 빌드에 임베드된다.
- **자동 업데이트**: 시작 시 조용히 GitHub 릴리스(`releases/latest`)를 조회해 임베드 버전과 비교하고, 새 버전이면 안내 대화상자를 띄운다(트레이 `업데이트 확인`으로 수동 확인도 가능). `예`를 누르면 새 exe를 내려받아 작은 배치로 **현재 exe를 교체하고 재실행**한다(실행 중 exe는 자기 자신을 덮어쓸 수 없으므로 종료 후 스왑).
- **릴리스**: 저장소 루트의 `release.ps1`이 버전 자동 증가 → 단일 exe publish → 소스 커밋/푸시 → GitHub Release에 **exe만** 업로드를 한 번에 처리한다.

---

## 요구 사항
- Windows 10 / 11 (x64)
- 실행에 별도 설치·런타임 불필요(자체포함 단일 exe)

## 설치 · 업데이트
- [Releases](https://github.com/MrDH1004/TileCLI/releases)에서 최신 `TileCLI.exe`를 받아 실행하면 된다(설치 과정 없음).
- 한 번 실행해 두면 이후 새 버전은 앱이 시작 시 자동으로 감지해 업데이트를 안내한다.

## 빌드
`.NET 9 SDK` 필요.

```powershell
# 단일 포터블 exe 생성
dotnet publish src/TileCLI/TileCLI.csproj -c Release
# 산출물: src/TileCLI/bin/Release/net9.0-windows/win-x64/publish/TileCLI.exe
```

또는 저장소 루트의 `build.bat` 실행.

## 배포(릴리스)
`gh`(GitHub CLI) 로그인 상태에서:

```powershell
powershell -ExecutionPolicy Bypass -File release.ps1 [patch|minor|major]   # 기본 patch
```

동작: `<Version>` 자동 증가 → 실행 중인 이 저장소 `bin\` 프로세스 정리(파일 잠금 방지) → `dotnet publish` → 버전 커밋·푸시 → `gh release create`로 exe만 업로드. 네이티브 명령 실패·빈 커밋은 즉시 중단한다.

## 사용
1. `TileCLI.exe` 실행 → 탐지된 터미널 목록이 뜬다.
2. 정렬할 터미널을 체크(전체 대상이면 체크 안 함). 필요하면 드래그로 순서 변경. 빼고 싶은 창은 우클릭 `정렬에서 제외` 또는 절취선 아래로 드래그.
3. 모니터를 클릭해 고르고, 필요하면 `모니터 걸침` 체크.
4. `⚡ 자동 배치` 또는 `가로/세로 분할`·`그리드`로 정렬. `정렬 직전 복원`으로 되돌리기.
5. 배치가 마음에 들면 작업 세트 `저장` → 나중에 `적용`으로 복원(닫힌 Claude 세션은 재실행됨).
6. 최근 세션에서 Claude/GPT 세션을 `이어하기`/`새로 하기`로 다시 연다.
7. 옵션에서 자동 실행·단축키·테마·프로파일 설정.

---

## 헤드리스 검증
GUI를 직접 보지 않고 로직/구조를 확인하는 모드:

```powershell
TileCLI.exe --selftest   # 타일링 무겹침·꽉참 + 작업세트 왕복 + 감시자 + 배치결정(Planner) 검증 → PASS/FAIL, selftest-result.txt
TileCLI.exe --uitest     # MainForm 생성·Load/Shown 스모크(예외 없이 뜨는지) → UITEST: OK
TileCLI.exe --uidump     # 컨트롤 트리(그룹·버튼·라벨·위치) + 그룹 내 겹침 검사 텍스트 덤프 → uidump.txt
```

## 설정 파일
모두 exe 옆에 저장(쓰기 불가 시 `%APPDATA%\TileCLI\`로 폴백):
- **`config.env`** (KEY=VALUE, 편집 가능): UI 옵션·최근 상태 — 트레이 최소화·인접 연동·창 자동 배치(감시)·걸쳐 배치·`판별된 CLI만 표시`(ClaudeGptOnly)·`AI 아닌 창 정렬 제외`(ExcludeNonAi), 최근 방향, **선택 모니터(DeviceName)**, 선택 프로파일 + 종류 판별 마커(`ClaudeTitleMarkers`·`GptTitleMarkers`·`GptProcessNames`) + GPT 세션 설정(`GptSessionsDir`·`GptResumeCmd`·`GptNewCmd`) + Gemini 명령(`GeminiResumeCmd`·`GeminiNewCmd`). 변경/정렬/종료 시 자동 저장, 시작 시 복원.
- **`settings.json`** (JSON): 전역 단축키 바인딩 + 숨긴 세션 목록.
- **`profiles.json`**: 이름 붙인 배치 프로파일.
- **`worksets.json`**: 작업 세트(창 배치 + 세션 연결).
- 자동 실행은 파일이 아니라 레지스트리(`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\TileCLI`).
- 버전은 파일이 아니라 exe에 임베드(`<Version>` in csproj); 자동 업데이트가 받는 임시 파일 `TileCLI_update.exe`는 스왑 후 정리된다.

## 구조
```
src/TileCLI/
  Program.cs               진입점 + --selftest / --uitest / --uidump
  Native/NativeMethods.cs  user32/dwmapi/kernel32 P/Invoke (SetWindowPos·WinEvent 훅·RegisterHotKey·DWM·Toolhelp32)
  Models/                  LayoutDirection · TerminalWindow(+Kind) · TerminalKind · MonitorTarget(+DisplayNumber)
                           · LayoutProfile · WorkSet · HotkeyAction/Binding · AppSettings · ClaudeSession · WindowSnapshot
  Services/                WindowDiscovery(+공유 프로세스 호스트 처리) · MonitorService · TilingEngine(+AutoDirection·꽉참) · SnapshotStore
                           · BulkController · ProfileStore · WorkSetStore · WorkSetPlanner(배치 결정, 순수 함수)
                           · WindowWatcher(감시 폴링) · ProcessTreeInspector · HotkeyManager · AppSettingsStore
                           · AutoStartService(자동 실행) · ClaudeSessionService(Claude·GPT 최근 세션)
                           · TileGroupTracker(인접 창 실시간 연동 — WinEvent 훅 + 순수 ComputeReflow) · ConfigEnv
                           · AppVersion(임베드 버전) · AutoUpdateService(GitHub 릴리스 조회·다운로드·스왑)
  UI/MainForm.cs           관리 창(목록·제외 그룹·모니터·정렬/일괄/작업세트·세션·트레이·단축키·업데이트)
  UI/OptionsForm.cs        옵션(트레이·자동실행·판별 CLI만·AI 아닌 창 제외·테마·단축키·프로파일)
  UI/HotkeySettingsForm.cs 전역 단축키 설정(중복·충돌 검사)
  UI/MonitorMapControl.cs  실제 배치 정사각형 모니터 맵(Windows 번호)
  UI/InputDialog.cs        작고 테마 적용된 입력 다이얼로그
  UI/Theme.cs · Icons.cs   다크/라이트 테마 · 손그림 GDI+ 아이콘 · 라운드 버튼
release.ps1                버전 증가 → publish → 커밋/푸시 → GitHub Release(exe만) 자동화
```
