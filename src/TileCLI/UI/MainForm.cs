using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;
using TileCLI.Models;
using TileCLI.Native;
using TileCLI.Services;

namespace TileCLI.UI;

/// <summary>
/// 관리 창: 터미널 목록(체크박스·종류) + 모니터 선택 + 자동/방향/일괄/프로파일 조작 +
/// 전역 단축키 + 트레이 최소화 + 최근 클로드 세션 복구.
/// </summary>
public sealed class MainForm : Form
{
    private readonly SnapshotStore _snapshots = new();
    private readonly ProfileStore _profileStore = new();
    private readonly AppSettingsStore _settingsStore = new();
    private readonly ConfigEnv _config = new();
    private AppSettings _settings;
    private bool _applyingConfig; // config 적용 중 변경 이벤트로 되저장 방지
    private bool _uiReady;        // 초기 로드 완료 후에만 저장
    private List<TerminalWindow> _terminals = new();
    private List<IntPtr> _windowOrder = new(); // 배치 순서(핸들, 목록 위→아래 = 화면 왼쪽→오른쪽). 드래그로 바꿀 수 있다.

    // 목록 드래그 재정렬(게임 인벤토리 스타일): 집은 행이 마우스에 붙고, 대상 슬롯이 실시간 표시되며, 놓으면 교체
    private ListViewItem? _dragItem;   // 눌러서 집은 행(드래그 시작 전 후보 포함)
    private Point _dragDownPos;        // 드래그 시작 판정용 누른 좌표
    private bool _dragActive;          // 임계 거리를 넘어 실제 드래그 중
    private int _dragTargetIndex = -1; // 실시간 교체 대상 행(-1=없음)
    private bool _dragToEnd;           // 마지막 행 아래 빈 영역(맨 끝 슬롯) 드롭 여부
    private DragGhost? _ghost;
    private System.Windows.Forms.Timer? _dragScrollTimer; // 가장자리 자동 스크롤
    private List<string> _gptNames = new();    // GPT CLI로 인식할 프로세스명(config.env GptProcessNames)
    private List<string> _claudeTitleMarkers = new(); // 클로드 창 제목 접두 마커
    private List<string> _gptTitleMarkers = new();    // GPT 창 제목 접두 마커
    private string _gptSessionsDir = "";               // GPT 세션 폴더(빈값 → ~/.codex/sessions)
    // GPT 세션 이어서 복구 명령. {id}는 세션 UUID로 치환된다(codex 0.146.0 기준 `codex resume <SESSION_ID>`).
    private string _gptResumeCmd = GptResumeDefault;
    private string _gptNewCmd = "codex";               // GPT 세션 새로 열기 명령
    private string _projectsRoot = string.Empty;       // 새 프로젝트를 만들 작업 폴더(마지막 선택)
    private TerminalKind _newProjectKind = TerminalKind.Claude; // 새 프로젝트 마지막 CLI 선택
    // Gemini 이어하기 명령. {id}는 세션 UUID(gemini-cli 0.71: --resume latest|번호|uuid). id 없으면 latest.
    private string _geminiResumeCmd = GeminiResumeDefault;
    private string _geminiNewCmd = "gemini";           // Gemini 새 세션 명령
    private const string GeminiResumeDefault = "gemini --resume {id}";
    private const string GeminiResumeLast = "gemini --resume latest";

    private const string GptResumeDefault = "codex resume {id}";
    private const string GptResumeLast = "codex resume --last"; // 세션 id를 못 구했을 때 폴백
    // codex CLI에 없던 옛 기본값. 그대로 실행하면 "unexpected argument '--continue'"로 죽으므로
    // 저장된 설정에서 발견되면 조용히 현재 기본값으로 갈아끼운다.
    private const string GptResumeLegacy = "codex --continue";
    private List<MonitorTarget> _monitors = new();
    private List<LayoutProfile> _profiles = new();
    private LayoutDirection _currentDirection = LayoutDirection.Horizontal; // 기본: 세로로 긴 창을 좌우로 나란히(사용자가 고르면 그 방향 유지)
    // 사용자가 마지막으로 고른 모니터(DeviceName). '지금 체크된 것'과 분리해 둔다 —
    // 부팅 직후처럼 그 모니터가 아직 안 붙어 있으면 주 모니터로 임시 폴백하지만
    // 이 목록은 그대로 남아 저장되고, 모니터가 돌아오면 다시 선택된다.
    private List<string> _desiredMonitors = new();
    private bool _syncingMonitors;   // 목록 재적용 중 SelectionChanged로 의도가 덮어써지는 것 방지
    private bool _monitorFallback;   // 저장된 모니터가 없어 주 모니터로 임시 배치 중

    private HotkeyManager? _hotkeys;
    private NotifyIcon? _tray;
    private readonly TileGroupTracker _groupTracker = new();
    private bool _reallyExit;
    private bool _splitterSet;

    private ListView _listView = null!;
    private ListView _sessionView = null!;
    private SplitContainer _split = null!;
    private Label _lblCount = null!;
    private MonitorMapControl _monitorMap = null!;
    private CheckBox _chkSpan = null!;
    private CheckBox _chkLink = null!;   // 인접 창 연동(정렬 그룹에 노출 — 옵션 창에서 이동)
    private Label _statusLabel = null!;

    // 옵션 창으로 이동된 상태(트레이 최소화·인접 연동·선택 프로파일)
    private bool _minimizeToTray = true;
    // 최근 세션 자동 갱신: 세션 폴더 변경 감시 → 더티 표시 → 주기 틱에서 백그라운드 스캔
    private readonly List<FileSystemWatcher> _sessionWatchers = new();
    private System.Windows.Forms.Timer? _sessionSync;
    private volatile bool _sessionsDirty;
    private bool _sessionScanBusy;
    private int _sessionSyncTicks;
    private string _sessionSig = "";
    private bool _keepInTaskbar = true; // X로 닫을 때 숨기지 않고 작업표시줄에 최소화로 남김
    private bool _linkAdjacent = true;
    private bool _claudeGptOnly;   // true면 판별된 Claude/GPT 창만 목록에 표시(일반/판별불가 제외)
    private readonly HashSet<IntPtr> _excluded = new();        // 수동으로 정렬 제외한 창(세션 기준)
    private bool _excludeNonAi = true;                         // 기본값: AI(Claude/GPT) 아닌 창을 정렬에서 자동 제외
    private bool _minimizeExcluded = true;                     // 제외 그룹에 새로 들어간 창은 최소화
    private const string AutoWorkSetName = "(자동) 마지막 상태";  // 재실행 복원용 자동 작업 세트
    private bool _restoreOnStart = true;                       // 재실행 시 마지막 세션·배치 복원
    private bool _autoSaveReady;                               // 시작 복원이 끝난 뒤에만 자동 저장
    private bool _sessionEnding;                               // Windows 종료 중: 터미널이 먼저 닫혀도 빈 상태로 덮어쓰지 않게 저장 동결
    private string? _lastAutoJson;                             // 마지막으로 저장한 자동 세트(변화 없으면 안 씀)
    private bool _autoSaveBusy, _autoSaveAgain;                // 백그라운드 자동 저장 진행 중 / 끝나면 다시
    private readonly HashSet<IntPtr> _arrangeExcluded = new(); // 실제 정렬 제외 집합(수동 ∪ AI아님옵션) — RefreshList에서 계산
    private readonly HashSet<IntPtr> _seenHandles = new();     // 목록에 한 번이라도 오른 창(새 창 판별용)
    private readonly HashSet<IntPtr> _autoParked = new();      // 새로 열린 일반 창이라 자동으로 최소화+제외한 창
    private bool _seenInitialized;                             // 첫 목록 채움(앱 시작 시 이미 열린 창)은 건드리지 않음
    private ListViewGroup _grpTarget = null!;                  // "정렬 대상" 그룹(탭)
    private ListViewGroup _grpExcluded = null!;                // "제외" 그룹(탭)
    private GroupHeaderPainter? _groupPainter;               // 그룹 헤더 직접 그리기(참조 유지용)
    private string _selectedProfile = "";
    private OptionsForm? _optionsForm;
    private readonly ToolTip _toolTip = new();
    private readonly List<(Button btn, IconKind kind)> _iconButtons = new();
    private ImageList? _sessionIcons;                          // 세션 목록 종류 아이콘(0=Claude, 1=GPT)
    private Button _btnToggleAll = null!;

    // 작업 세트(창 배치 스냅샷 저장/복원) + 감시 모드(새 창 자동 배치)
    private readonly WorkSetStore _workSetStore = new();
    private List<WorkSet> _workSets = new();
    private ComboBox _cboWorkSets = null!;
    private CheckBox _chkWatch = null!;
    private readonly WindowWatcher _watcher = new();
    private System.Windows.Forms.Timer? _titleSync;   // 터미널 제목 실시간 동기화(제자리 텍스트 갱신)
    private bool _watchMode;
    private CheckBox _chkSingleThird = null!;
    private bool _singleThird;                       // 창이 1개일 때 모니터 오른쪽 1/3로 배치(Win+Alt+→ 크기)
    private int _suppressWatchUntil;                // 이 tick 전까지 감시 재배치 억제(우리 이동 루프 방지)

    // 작업 세트 적용 시 닫힌 세션 재실행 — 순차(한 번에 하나) 실행/배치.
    // 동시에 여러 개를 띄우면 일부 창의 한글(IME) 입력이 깨지므로, 창이 뜨고 안정화된 뒤 배치하고 다음을 실행한다.
    private System.Windows.Forms.Timer? _restoreTimer;
    private List<WorkSetWindow>? _restorePending;     // 아직 실행 안 한 재실행 슬롯(순서)
    private HashSet<long>? _restoreBaseline;           // 기존 터미널 핸들(id) — 새 창 판별 기준
    private WorkSetWindow? _restoreAwaitSlot;          // 실행했고 창 출현을 기다리는 슬롯
    private long _restoreCandidate;                    // 출현한 새 창(안정화 대기 중, 0=없음)
    private int _restoreCandidateTick;                 // 새 창 출현 시각
    private int _restoreAwaitStartTick;                // 슬롯 실행 시각(슬롯별 타임아웃)
    private int _restorePlacedBase;                    // 재실행 전 이미 이동한 창 수
    private int _restoreDone;                          // 재실행 배치 완료 수
    private int _restoreMissed;                        // 실행 실패/창 미출현 수
    private string? _restoreLastErr;
    private string _restoreName = "";

    public MainForm()
    {
        _settings = _settingsStore.Load();
        _config.Load();
        _desiredMonitors = _config.GetList("Monitors"); // RefreshMonitors가 곧 참조한다
        _gptNames = _config.GetList("GptProcessNames");
        if (_gptNames.Count == 0) _gptNames = new List<string>(WindowDiscovery.DefaultGptProcesses);
        _claudeTitleMarkers = _config.GetList("ClaudeTitleMarkers");
        if (_claudeTitleMarkers.Count == 0) _claudeTitleMarkers = new List<string>(WindowDiscovery.DefaultClaudeTitleMarkers);
        _gptTitleMarkers = _config.GetList("GptTitleMarkers");
        if (_gptTitleMarkers.Count == 0) _gptTitleMarkers = new List<string>(WindowDiscovery.DefaultGptTitleMarkers);
        _gptSessionsDir = _config.GetString("GptSessionsDir") ?? "";
        var gptResume = _config.GetString("GptResumeCmd"); if (!string.IsNullOrWhiteSpace(gptResume)) _gptResumeCmd = gptResume;
        if (string.Equals(_gptResumeCmd.Trim(), GptResumeLegacy, StringComparison.OrdinalIgnoreCase))
            _gptResumeCmd = GptResumeDefault; // 동작하지 않는 옛 값 마이그레이션
        var gptNew = _config.GetString("GptNewCmd"); if (!string.IsNullOrWhiteSpace(gptNew)) _gptNewCmd = gptNew;
        var gemResume = _config.GetString("GeminiResumeCmd"); if (!string.IsNullOrWhiteSpace(gemResume)) _geminiResumeCmd = gemResume;
        var gemNew = _config.GetString("GeminiNewCmd"); if (!string.IsNullOrWhiteSpace(gemNew)) _geminiNewCmd = gemNew;
        if (string.Equals(_config.GetString("Theme"), "Light", StringComparison.OrdinalIgnoreCase))
            Theme.SetMode(ThemeMode.Light);

        Text = $"TileCLI v{AppVersion.Display}";
        Font = new Font("Segoe UI", 9F);
        MinimumSize = new Size(880, 640);
        Size = new Size(980, 720);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = TryGetAppIcon();

        SetupToolTip();
        BuildUi();
        SetupTray();
        Theme.Apply(this);
        _listView.DrawSubItem += DrawDragOverlay; // Theme 그리기 뒤에 실행되도록 여기서 구독(드래그 하이라이트 오버레이)
        FormClosed += (_, _) => { _ghost?.Dispose(); _dragScrollTimer?.Dispose(); _sessionIcons?.Dispose(); };
        ApplyPostThemeTweaks();
        RestyleIcons();

        Load += (_, _) =>
        {
            Theme.UseDarkTitleBar(this);
            RefreshMonitors();
            RefreshList();
            RefreshProfiles();
            RefreshSessions();
            _workSets = _workSetStore.Load();
            RefreshWorkSets();
            SetInitialSplitter();

            // 저장된 UI 옵션/상태 복원(모니터 선택·간격·걸쳐배치·방향·프로파일·체크옵션·감시모드)
            ApplyConfig();
            RefreshList(); // config의 표시/제외 옵션(ClaudeGptOnly·ExcludeNonAi)을 로드 뒤 반영
            NotifyMonitorFallback();
            _uiReady = true;

            // 마지막 상태 복원은 창이 다 뜬 뒤 잠깐 있다가(자동 실행 직후 터미널·셸 준비 시간)
            var restoreDelay = new System.Windows.Forms.Timer { Interval = 1500 };
            restoreDelay.Tick += (_, _) => { restoreDelay.Stop(); restoreDelay.Dispose(); RestoreLastState(); };
            restoreDelay.Start();
            SystemEvents.SessionEnding += OnSessionEnding;

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            // 핸들 생성 후 전역 단축키 등록(요구 3)
            _hotkeys = new HotkeyManager(Handle);
            ReRegisterHotkeys(silentOk: true);

            // 인접 창 연동 훅(붙여서 조정)
            _groupTracker.SetEnabled(_linkAdjacent);

            // 감시 모드: 새 창 표시/파괴 감지 → 디바운스 후 자동 재배치
            _watcher.Changed += OnWatcherChanged;

            // 시작 시 조용히 업데이트 확인(새 버전 있을 때만 안내)
            _ = CheckUpdateAsync(silent: true);

            // 터미널 제목 실시간 동기화(클로드가 제목을 계속 바꾸므로 목록 텍스트만 제자리 갱신)
            _titleSync = new System.Windows.Forms.Timer { Interval = 1500 };
            _titleSync.Tick += (_, _) => SyncTerminalTitles();
            _titleSync.Start();
            StartSessionWatch();

            // 자동 실행이 켜져 있는데 등록 경로가 현재 exe와 다르면 현재 경로로 갱신(경로 변경 대응)
            if (AutoStartService.RefreshIfEnabled())
                SetStatus($"자동 실행 경로 갱신됨 — {AutoStartService.CurrentExePath()}");
        };
        FormClosed += (_, _) =>
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
            _hotkeys?.UnregisterAll();
            _groupTracker.Dispose();
            _watcher.Dispose();
            _restoreTimer?.Dispose();
            _titleSync?.Dispose();
            _sessionSync?.Dispose();
            foreach (var w in _sessionWatchers) w.Dispose();
            if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        };
    }

    // ==== 전역 단축키 수신(요구 3) ====
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY && _hotkeys is not null &&
            _hotkeys.TryGetAction(m.WParam.ToInt32(), out var action))
        {
            RunHotkeyAction(action);
            return;
        }
        if ((uint)m.Msg == NativeMethods.WM_TILECLI_SHOW) // 두 번째 실행 → 이 창을 앞으로
        {
            RestoreFromTray();
            return;
        }
        base.WndProc(ref m);
    }

    // ==== X → 트레이 최소화(요구 2) ====
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveConfig(); // 닫힘/숨김 직전 상태 저장(강제종료 대비)
        AutoSaveState(sync: true);

        // X/Alt+F4는 절대 종료하지 않는다: 작업표시줄 최소화(기본) 또는 트레이로 숨김.
        // 종료는 상단 바 ⏻ 버튼·트레이 메뉴(_reallyExit)와 OS 종료뿐.
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (_keepInTaskbar) MinimizeToTaskbar(); else HideToTray();
            return;
        }
        base.OnFormClosing(e);
    }

    /// <summary>Windows 로그오프/종료: 터미널이 아직 열려 있을 때 마지막 상태를 저장하고 이후 저장은 막는다.</summary>
    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { Invoke(new Action(() => OnSessionEnding(sender, e))); return; }
        AutoSaveState(sync: true);
        _sessionEnding = true;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(new Action(RefreshMonitors)); return; }
        RefreshMonitors();
        if (_monitorFallback) NotifyMonitorFallback();
        else SetStatus("디스플레이 구성 변경 감지 — 모니터 목록 갱신됨.");
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(8)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Row 0: 상단 툴바
        var top = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        top.Controls.Add(MakeIconButton(IconKind.Refresh, 38, (_, _) => { RefreshMonitors(); RefreshList(); RefreshSessions(); }, "터미널·모니터·세션 목록 새로고침"));
        _btnToggleAll = MakeIconButton(IconKind.CheckEmpty, 38, (_, _) => ToggleAllChecks(), "터미널 모두 선택 / 모두 해제 (토글)", track: false);
        top.Controls.Add(_btnToggleAll);
        top.Controls.Add(MakeIconButton(IconKind.Settings, 38, (_, _) => OpenOptions(), "옵션 — 단축키·테마·프로파일·트레이 최소화·인접 창 연동"));
        _lblCount = new Label { AutoSize = true, Padding = new Padding(16, 8, 0, 0), Text = "터미널 0개" };
        top.Controls.Add(_lblCount);
        // 오른쪽 끝(제목줄 X 바로 아래): 완전 종료. X는 작업표시줄에 남기고 닫기만 한다.
        var winButtons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Right, WrapContents = false, Margin = Padding.Empty };
        winButtons.Controls.Add(MakeIconButton(IconKind.Power, 38, (_, _) => ExitApp(), "완전 종료 (X는 작업표시줄에 남기고 닫기만)"));
        var topRow = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topRow.Controls.Add(top, 0, 0);
        topRow.Controls.Add(winButtons, 1, 0);
        root.Controls.Add(topRow, 0, 0);

        // Row 1: 좌(터미널 목록) | 우(최근 클로드 세션)
        // MinSize/SplitterDistance는 폭이 확정된 뒤(SetInitialSplitter)에 설정한다.
        // 생성 시점엔 폭이 작아 큰 MinSize를 주면 검증 예외가 난다.
        _split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            FixedPanel = FixedPanel.Panel1   // 터미널 패널을 좁은 고정폭으로, 세션 패널이 나머지 차지
        };
        _split.Panel1.Controls.Add(BuildTerminalList());
        _split.Panel2.Controls.Add(BuildSessionPanel());
        root.Controls.Add(_split, 0, 1);

        // Row 2: 조작 패널
        var controls = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            WrapContents = true,
            Padding = new Padding(0, 8, 0, 0)
        };
        controls.Controls.Add(BuildMonitorGroup());
        controls.Controls.Add(BuildArrangeGroup());
        controls.Controls.Add(BuildWorkSetGroup());
        root.Controls.Add(controls, 0, 2);

        // Row 3: 상태
        _statusLabel = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Height = 24,
            TextAlign = ContentAlignment.MiddleLeft,
            BorderStyle = BorderStyle.Fixed3D,
            Text = "준비됨"
        };
        root.Controls.Add(_statusLabel, 0, 3);

        Controls.Add(root);

        // 값 변경 시 config.env 저장(걸쳐배치·모니터선택)
        _chkSpan.CheckedChanged += (_, _) => { _monitorMap.SingleSelect = !_chkSpan.Checked; SaveConfig(); };
    }

    /// <summary>테마 적용 후 세부 보정(상태바·카운트).</summary>
    private void ApplyPostThemeTweaks()
    {
        _statusLabel.BackColor = Theme.Bg2;
        _statusLabel.ForeColor = Theme.TextDim;
        _statusLabel.BorderStyle = BorderStyle.None;
        _statusLabel.Padding = new Padding(10, 0, 0, 0);
        _lblCount.ForeColor = Theme.TextDim;
    }

    // ==== 옵션 창이 호출하는 공개 API ====
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool MinimizeToTray
    {
        get => _minimizeToTray;
        set { _minimizeToTray = value; SaveConfig(); }
    }

    /// <summary>옵션 창용: X로 닫을 때 작업표시줄에 남김(끄면 트레이로 숨김).</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool KeepInTaskbar
    {
        get => _keepInTaskbar;
        set { _keepInTaskbar = value; SaveConfig(); }
    }

    /// <summary>옵션 창용: 현재 Windows 시작 시 자동 실행 등록 여부.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AutoStartEnabled => AutoStartService.IsEnabled();

    /// <summary>옵션 창용: 자동 실행 켜기/끄기(현재 exe 경로로 등록). 상태바에 결과 표시.</summary>
    public void SetAutoStart(bool on)
    {
        string err;
        bool ok = on ? AutoStartService.Enable(out err) : AutoStartService.Disable(out err);
        if (ok)
            SetStatus(on ? $"Windows 시작 시 자동 실행 켬 — {AutoStartService.CurrentExePath()}" : "Windows 시작 시 자동 실행 끔.");
        else
            SetStatus($"자동 실행 설정 실패: {err}");
    }

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool LinkAdjacent
    {
        get => _linkAdjacent;
        set
        {
            _linkAdjacent = value;
            _groupTracker.SetEnabled(value);
            if (!value) _groupTracker.Clear();
            SaveConfig();
            SetStatus(value
                ? "인접 창 연동 켬 — 다음 정렬부터 경계 드래그 시 옆 창이 따라 붙습니다."
                : "인접 창 연동 끔.");
        }
    }

    /// <summary>옵션 창용: 판별된 Claude/GPT 창만 목록에 표시(일반/판별불가 창 숨김).</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ClaudeGptOnly
    {
        get => _claudeGptOnly;
        set
        {
            _claudeGptOnly = value;
            SaveConfig();
            RefreshList();
            SetStatus(value ? "판별된 CLI(Claude·GPT) 창만 표시." : "모든 터미널 창 표시.");
        }
    }

    /// <summary>옵션 창용: AI(Claude/GPT) 아닌 창을 정렬에서 자동 제외(목록엔 '제외' 그룹으로 표시).</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ExcludeNonAiFromArrange
    {
        get => _excludeNonAi;
        set
        {
            _excludeNonAi = value;
            SaveConfig();
            RefreshList();
            SetStatus(value ? "AI 아닌 창은 정렬에서 제외." : "AI 아닌 창도 정렬 포함.");
        }
    }

    /// <summary>옵션 창용: 제외 그룹에 새로 들어가는 창을 최소화. 켤 때는 지금 제외된 창도 최소화한다.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool MinimizeExcluded
    {
        get => _minimizeExcluded;
        set
        {
            _minimizeExcluded = value;
            SaveConfig();
            int n = value ? MinimizeWindows(_arrangeExcluded) : 0;
            SetStatus(value ? $"제외 항목 자동 최소화 켬 — 지금 제외된 창 {n}개 최소화." : "제외 항목 자동 최소화 끔.");
        }
    }

    /// <summary>옵션 창용: 재실행 시 마지막으로 열려 있던 세션·배치를 복원(끄면 자동 저장도 멈춤).</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool RestoreOnStart
    {
        get => _restoreOnStart;
        set
        {
            _restoreOnStart = value;
            SaveConfig();
            AutoSaveState();
            SetStatus(value ? "재실행 시 세션·배치 복원 켬." : "재실행 시 세션·배치 복원 끔.");
        }
    }

    public ThemeMode CurrentThemeMode => Theme.Mode;

    /// <summary>테마 모드 지정 + 전체 재스타일 + 저장. 옵션 창도 함께 재스타일.</summary>
    public void SetThemeMode(ThemeMode mode)
    {
        if (Theme.Mode == mode) return;
        Theme.SetMode(mode);
        ReapplyTheme();
        _optionsForm?.ReapplyTheme();
        SaveConfig();
        SetStatus(Theme.IsDark ? "다크 테마" : "라이트 테마");
    }

    /// <summary>옵션 창 열기(단일 인스턴스).</summary>
    private void OpenOptions()
    {
        if (_optionsForm is { IsDisposed: false })
        {
            _optionsForm.Activate();
            return;
        }
        _optionsForm = new OptionsForm(this);
        _optionsForm.FormClosed += (_, _) => _optionsForm = null;
        _optionsForm.Show(this);
    }

    /// <summary>현재 모드로 전체 재스타일 + 커스텀 드로우/아이템 색 갱신.</summary>
    private void ReapplyTheme()
    {
        Theme.Apply(this);
        ApplyPostThemeTweaks();
        RestyleIcons();     // 아이콘을 새 테마 색으로 재생성
        Theme.UseDarkTitleBar(this);
        RefreshList();      // 아이템 강조색 재적용
        RefreshSessions();  // 세션 텍스트색 재적용
        RethemeContextMenus(); // 컨텍스트 메뉴는 생성 시 색을 캡처 → 새 모드로 재생성
        Invalidate(true);
    }

    /// <summary>
    /// 영구 컨텍스트 메뉴(터미널·세션 목록, 트레이)를 현재 테마로 재생성한다.
    /// ContextMenuStrip은 생성 시 BackColor/ForeColor를 캡처하므로, 모드 전환 시 다시 만들지 않으면
    /// 이전 테마(예: 다크) 색이 그대로 남아 라이트에서 메뉴만 어둡게 보인다.
    /// </summary>
    private void RethemeContextMenus()
    {
        if (_listView is not null)
        {
            var old = _listView.ContextMenuStrip;
            _listView.ContextMenuStrip = BuildTerminalContextMenu();
            old?.Dispose();
        }
        if (_sessionView is not null)
        {
            var old = _sessionView.ContextMenuStrip;
            _sessionView.ContextMenuStrip = BuildSessionContextMenu();
            old?.Dispose();
        }
        if (_tray is not null)
        {
            var old = _tray.ContextMenuStrip;
            _tray.ContextMenuStrip = BuildTrayMenu();
            old?.Dispose();
        }
    }

    private Control BuildTerminalList()
    {
        _listView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            GridLines = false,
            HideSelection = false
        };
        _listView.Columns.Add("제목", 300);
        _listView.Columns.Add("종류", 84);
        // 제목 열이 남는 폭을 채우도록(빈 공간 제거)
        _listView.Resize += (_, _) => FitTerminalColumns();

        // 드래그 재정렬(인벤토리 스타일): 행을 집으면 마우스에 붙고, 대상 슬롯이 실시간 표시되며, 놓으면 교체
        _listView.MouseDown += OnTerminalListMouseDown;
        _listView.MouseMove += OnTerminalListMouseMove;
        _listView.MouseUp += OnTerminalListMouseUp;
        _listView.MouseCaptureChanged += (_, _) => { if (_dragActive) CancelDrag(); };
        _listView.KeyDown += (_, e) => { if (_dragActive && e.KeyCode == Keys.Escape) { CancelDrag(); e.Handled = true; } };
        // 정렬 대상 / 제외 그룹(탭 구분)
        _listView.ShowGroups = true;
        _grpTarget = new ListViewGroup("정렬 대상") { HeaderAlignment = HorizontalAlignment.Left };
        _grpExcluded = new ListViewGroup("제외") { HeaderAlignment = HorizontalAlignment.Left };
        _listView.Groups.Add(_grpTarget);
        _listView.Groups.Add(_grpExcluded);
        _groupPainter = new GroupHeaderPainter(_listView); // 그룹 헤더를 테마 색으로(다크 모드 가독성)

        _listView.ContextMenuStrip = BuildTerminalContextMenu();
        return _listView;
    }

    /// <summary>터미널 목록 우클릭 메뉴: 선택 창 강제 종료.</summary>
    private ContextMenuStrip BuildTerminalContextMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Bg2, ForeColor = Theme.Text };
        var toggle = new ToolStripMenuItem("정렬에서 제외", null, (_, _) => ToggleExcludeSelected());
        menu.Items.Add(toggle);
        var minimize = new ToolStripMenuItem("창 최소화", null, (_, _) =>
        {
            var sel = GetSelectedTerminals();
            SetStatus($"창 최소화: {MinimizeWindows(sel.Select(t => t.Handle))}/{sel.Count}개");
        });
        menu.Items.Add(minimize);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("강제 종료", null, (_, _) => ForceKillSelectedTerminals());
        // 선택 상태에 따라 제외↔포함 라벨 전환
        menu.Opening += (_, _) =>
        {
            var sel = GetSelectedTerminals();
            bool allExcluded = sel.Count > 0 && sel.All(t => _arrangeExcluded.Contains(t.Handle));
            toggle.Text = allExcluded ? "정렬에 포함" : "정렬에서 제외";
            minimize.Visible = allExcluded; // 제외 항목에만
        };
        return menu;
    }

    /// <summary>선택 창을 정렬 제외↔포함 토글(모두 제외 상태면 포함으로, 아니면 제외로).</summary>
    private void ToggleExcludeSelected()
    {
        var sel = GetSelectedTerminals();
        if (sel.Count == 0) { SetStatus("제외/포함할 터미널을 선택하세요."); return; }
        bool allExcluded = sel.All(t => _arrangeExcluded.Contains(t.Handle));
        foreach (var t in sel)
            if (allExcluded) _excluded.Remove(t.Handle); else _excluded.Add(t.Handle);
        RefreshList();
        // AI아님 옵션으로 자동 제외된 창은 수동 포함해도 다시 제외될 수 있음(옵션이 우선)
        bool stuck = allExcluded && sel.Any(t => _arrangeExcluded.Contains(t.Handle));
        SetStatus(allExcluded
            ? (stuck ? "정렬에 포함 시도 — 일부는 'AI 아닌 창 제외' 옵션으로 계속 제외됨(옵션 끄면 포함)." : $"정렬에 포함: {sel.Count}개")
            : $"정렬에서 제외: {sel.Count}개");
    }

    /// <summary>목록에서 선택(하이라이트)된 터미널들.</summary>
    private List<TerminalWindow> GetSelectedTerminals()
    {
        var byHandle = _terminals.ToDictionary(t => t.Handle);
        var list = new List<TerminalWindow>();
        foreach (ListViewItem it in _listView.SelectedItems)
            if (it.Tag is IntPtr h && byHandle.TryGetValue(h, out var t)) list.Add(t);
        return list;
    }

    /// <summary>
    /// 선택 터미널을 강제 종료. Windows Terminal처럼 여러 창이 한 프로세스를 공유하면
    /// 프로세스 kill이 다른 창까지 죽이므로 창별 WM_CLOSE로 닫고, 프로세스가 분리된
    /// 클래식 콘솔은 프로세스를 강제 종료한다.
    /// </summary>
    private void ForceKillSelectedTerminals()
    {
        var sel = GetSelectedTerminals();
        if (sel.Count == 0) { SetStatus("강제 종료할 터미널을 선택하세요."); return; }

        if (MessageBox.Show(this,
                $"선택한 터미널 {sel.Count}개를 강제 종료합니다.\n저장하지 않은 작업은 사라집니다. 계속할까요?",
                "강제 종료", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;

        int ok = 0; string? lastErr = null;
        foreach (var t in sel)
        {
            try
            {
                bool sharedProc = _terminals.Count(x => x.ProcessId == t.ProcessId) > 1
                                  || t.ProcessName.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase)
                                  || t.ProcessName.Equals("wt", StringComparison.OrdinalIgnoreCase);
                if (sharedProc)
                {
                    // 공유 프로세스(WT) → 이 창만 닫음(다른 창 보호)
                    if (NativeMethods.PostMessage(t.Handle, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero)) ok++;
                }
                else
                {
                    // 프로세스 분리 콘솔 → 프로세스 강제 종료
                    using var p = System.Diagnostics.Process.GetProcessById((int)t.ProcessId);
                    p.Kill();
                    ok++;
                }
            }
            catch (Exception ex) { lastErr = ex.Message; }
        }

        // 창이 닫히는 데 약간 걸릴 수 있어 잠깐 뒤 목록 갱신
        var refresh = new System.Windows.Forms.Timer { Interval = 500 };
        refresh.Tick += (_, _) => { refresh.Stop(); refresh.Dispose(); if (!IsDisposed) RefreshList(); };
        refresh.Start();

        SetStatus(lastErr is null ? $"강제 종료: {ok}/{sel.Count}개" : $"강제 종료: {ok}/{sel.Count}개 (일부 실패: {lastErr})");
    }

    // ---- 목록 드래그 재정렬(게임 인벤토리 스타일) ----

    private void OnTerminalListMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            // 우클릭한 행을 선택(이미 다중 선택에 포함된 경우는 유지) → 컨텍스트 메뉴 대상 확정
            var rh = _listView.HitTest(e.Location);
            if (rh.Item is not null && !rh.Item.Selected)
            {
                _listView.SelectedItems.Clear();
                rh.Item.Selected = true;
            }
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        var hit = _listView.HitTest(e.Location);
        if (hit.Item is null || hit.Item.Tag is not IntPtr) return; // 안내(플레이스홀더) 행은 드래그 안 함
        if (hit.Location == ListViewHitTestLocations.StateImage) return; // 체크박스 클릭은 드래그 아님
        _dragItem = hit.Item;
        _dragDownPos = e.Location;
    }

    private void OnTerminalListMouseMove(object? sender, MouseEventArgs e)
    {
        if (_dragItem is null || e.Button != MouseButtons.Left) return;

        if (!_dragActive)
        {
            var dz = SystemInformation.DragSize;
            if (Math.Abs(e.X - _dragDownPos.X) < dz.Width && Math.Abs(e.Y - _dragDownPos.Y) < dz.Height) return;
            StartDrag();
        }
        UpdateDragTarget(e.Location);
        _ghost?.FollowCursor();
    }

    private void OnTerminalListMouseUp(object? sender, MouseEventArgs e)
    {
        if (!_dragActive) { _dragItem = null; return; }
        UpdateDragTarget(e.Location);

        var dragItem = _dragItem!;
        var handle = dragItem.Tag is IntPtr h ? h : IntPtr.Zero;
        bool wasExcluded = _arrangeExcluded.Contains(handle);
        bool toExcluded = DropGroupAt(e.Location) == _grpExcluded;

        int src = dragItem.Index;
        int dst = _dragTargetIndex;
        bool toEnd = _dragToEnd;
        EndDragVisuals();

        if (handle != IntPtr.Zero && wasExcluded != toExcluded)
        {
            // 다른 그룹으로 드롭 → 제외/포함 토글(순서 변경 대신)
            if (toExcluded) _excluded.Add(handle); else _excluded.Remove(handle);
            RefreshList();
            SetStatus(toExcluded ? "정렬에서 제외(드래그)" : "정렬에 포함(드래그)");
        }
        else if (toEnd && src != _listView.Items.Count - 1) MoveRowToEnd(src);
        else if (dst >= 0 && dst != src) SwapRows(src, dst);
        else SetStatus("순서 변경 없음.");
        _dragItem = null;
    }

    /// <summary>드롭 위치가 어느 그룹(정렬 대상/제외)인지 판정. 항목 위면 그 그룹, 빈 영역이면 Y로 판단.</summary>
    private ListViewGroup DropGroupAt(Point pt)
    {
        var hit = _listView.HitTest(pt);
        if (hit.Item?.Group is { } g) return g;
        ListViewItem? lastTarget = null;
        foreach (ListViewItem it in _listView.Items)
            if (it.Group == _grpTarget) lastTarget = it;
        int boundary = lastTarget?.Bounds.Bottom ?? 0;
        return pt.Y > boundary ? _grpExcluded : _grpTarget;
    }

    /// <summary>임계 거리를 넘으면 드래그 시작: 마우스에 붙는 고스트 생성 + 가장자리 자동 스크롤 타이머 가동.</summary>
    private void StartDrag()
    {
        if (_dragItem is null) return;
        _dragActive = true;
        _dragTargetIndex = -1;
        _dragToEnd = false;

        string kind = _dragItem.SubItems.Count > 1 ? _dragItem.SubItems[1].Text : "";
        Color kindColor = _dragItem.SubItems.Count > 1 ? _dragItem.SubItems[1].ForeColor : Theme.Text;
        int h = Math.Max(22, _dragItem.Bounds.Height + 4);
        int w = Math.Clamp(_listView.Columns[0].Width, 160, 280);
        _ghost ??= new DragGhost();
        _ghost.SetContent(_dragItem.Text, kind, kindColor, _listView.Font, w, h);
        _ghost.FollowCursor();
        _ghost.Show();

        if (_dragScrollTimer is null)
        {
            _dragScrollTimer = new System.Windows.Forms.Timer { Interval = 80 };
            _dragScrollTimer.Tick += OnDragScrollTick;
        }
        _dragScrollTimer.Start();
        _listView.Invalidate();
    }

    /// <summary>커서 아래 슬롯을 실시간 계산 → 하이라이트·상태줄 갱신(어디로 이동될지 항상 표시).</summary>
    private void UpdateDragTarget(Point client)
    {
        if (_dragItem is null) return;
        int newTarget = -1;
        bool toEnd = false;

        int x = Math.Clamp(client.X, 0, Math.Max(0, _listView.ClientSize.Width - 1));
        var it = _listView.GetItemAt(x, client.Y);
        if (it is not null && it.Index != _dragItem.Index)
            newTarget = it.Index;
        else if (it is null && _listView.Items.Count > 0 && client.Y >= _listView.Items[^1].Bounds.Bottom)
            toEnd = true; // 마지막 행 아래 빈 영역 = 맨 끝 슬롯

        if (newTarget == _dragTargetIndex && toEnd == _dragToEnd) return;
        _dragTargetIndex = newTarget;
        _dragToEnd = toEnd;
        _listView.Invalidate();

        if (_dragToEnd)
            SetStatus($"'{Ellipsis(_dragItem.Text)}' → 맨 끝으로 이동 (놓으면 확정)");
        else if (_dragTargetIndex >= 0)
            SetStatus($"'{Ellipsis(_dragItem.Text)}' ↔ {_dragTargetIndex + 1}번 '{Ellipsis(_listView.Items[_dragTargetIndex].Text)}' 교체 (놓으면 확정)");
        else
            SetStatus($"'{Ellipsis(_dragItem.Text)}' 드래그 중 — 바꿀 슬롯 위에 놓으세요 (Esc 취소)");
    }

    /// <summary>드래그 중 목록 위/아래 가장자리 근처면 자동 스크롤(화면 밖 슬롯으로도 이동 가능).</summary>
    private void OnDragScrollTick(object? sender, EventArgs e)
    {
        if (!_dragActive) { _dragScrollTimer?.Stop(); return; }
        if (_listView.Items.Count == 0) return;

        var cp = _listView.PointToClient(Cursor.Position);
        const int edge = 14;
        if (cp.Y < edge)
        {
            int top = _listView.TopItem?.Index ?? 0;
            if (top > 0) _listView.EnsureVisible(top - 1);
        }
        else if (cp.Y > _listView.ClientSize.Height - edge)
        {
            int top = _listView.TopItem?.Index ?? 0;
            int rowH = Math.Max(1, _listView.Items[0].Bounds.Height);
            int next = Math.Min(_listView.Items.Count - 1, top + Math.Max(1, _listView.ClientSize.Height / rowH));
            _listView.EnsureVisible(next);
        }
        UpdateDragTarget(cp);
        _ghost?.FollowCursor(); // 스크롤 중에도 고스트는 마우스에 붙어 있음
    }

    /// <summary>두 슬롯의 행을 서로 교체(인벤토리 스왑)하고 배치 순서를 저장.</summary>
    private void SwapRows(int src, int dst)
    {
        var items = _listView.Items.Cast<ListViewItem>().ToList();
        var dragged = items[src];
        (items[src], items[dst]) = (items[dst], items[src]);
        RebuildListOrder(items, dragged);
        SetStatus($"{src + 1}번 ↔ {dst + 1}번 슬롯 교체 — 위→아래 순서대로 배치됩니다.");
    }

    /// <summary>드래그한 행을 맨 끝 슬롯으로 이동(나머지는 앞으로 당김).</summary>
    private void MoveRowToEnd(int src)
    {
        var items = _listView.Items.Cast<ListViewItem>().ToList();
        var dragged = items[src];
        items.RemoveAt(src);
        items.Add(dragged);
        RebuildListOrder(items, dragged);
        SetStatus($"{src + 1}번 행을 맨 끝으로 이동 — 위→아래 순서대로 배치됩니다.");
    }

    /// <summary>목록을 새 순서로 재구성하고 _windowOrder(배치 순서)를 갱신. 드래그한 행은 선택 유지.</summary>
    private void RebuildListOrder(List<ListViewItem> newOrder, ListViewItem keepSelected)
    {
        _listView.BeginUpdate();
        _listView.Items.Clear();
        foreach (var it in newOrder) _listView.Items.Add(it);
        _listView.EndUpdate();

        keepSelected.Selected = true;
        keepSelected.EnsureVisible();
        _windowOrder = newOrder.Select(x => x.Tag).OfType<IntPtr>().ToList();
    }

    /// <summary>드래그 시각 상태 정리(고스트·타이머·하이라이트).</summary>
    private void EndDragVisuals()
    {
        _dragActive = false;
        _dragTargetIndex = -1;
        _dragToEnd = false;
        _dragScrollTimer?.Stop();
        _ghost?.Hide();
        _listView.Invalidate();
    }

    /// <summary>드래그 취소(Esc·캡처 상실·목록 갱신): 순서 변경 없이 종료.</summary>
    private void CancelDrag()
    {
        EndDragVisuals();
        _dragItem = null;
        SetStatus("드래그 취소됨.");
    }

    /// <summary>드래그 중 실시간 표시: 원본 행은 어둡게(들어올린 슬롯), 대상 행은 골드 프레임(교체될 슬롯).</summary>
    private void DrawDragOverlay(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (!_dragActive || e.Item is null || _dragItem is null) return;
        var g = e.Graphics;
        var b = e.Bounds;

        if (e.ItemIndex == _dragItem.Index)
        {
            using var dim = new SolidBrush(Color.FromArgb(130, Color.Black));
            g.FillRectangle(dim, b);
            return;
        }

        if (e.ItemIndex == _dragTargetIndex)
        {
            using (var tint = new SolidBrush(Color.FromArgb(46, Theme.Gold))) g.FillRectangle(tint, b);
            using var pen = new Pen(Theme.Gold, 2f);
            g.DrawLine(pen, b.Left, b.Top + 1, b.Right, b.Top + 1);
            g.DrawLine(pen, b.Left, b.Bottom - 2, b.Right, b.Bottom - 2);
            if (e.ColumnIndex == 0) g.DrawLine(pen, b.Left + 1, b.Top, b.Left + 1, b.Bottom);
            if (e.ColumnIndex == _listView.Columns.Count - 1) g.DrawLine(pen, b.Right - 2, b.Top, b.Right - 2, b.Bottom);
        }
        else if (_dragToEnd && e.ItemIndex == _listView.Items.Count - 1)
        {
            using var pen = new Pen(Theme.Gold, 3f);
            g.DrawLine(pen, b.Left, b.Bottom - 2, b.Right, b.Bottom - 2); // 맨 끝 슬롯 삽입 표시
        }
    }

    private static string Ellipsis(string s) => s.Length <= 24 ? s : s[..23] + "…";

    private Control BuildSessionPanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        bar.Controls.Add(new Label { Text = "최근 세션", AutoSize = true, Font = new Font("Segoe UI", 9F, FontStyle.Bold), Padding = new Padding(2, 8, 8, 0), Tag = "gold" });
        bar.Controls.Add(MakeIconButton(IconKind.OpenNew, 38, (_, _) => ResumeSelectedSessions(), "선택 세션 이어서 복구 (Claude=claude -c / GPT=codex resume / Gemini=gemini --resume, 새 터미널)"));
        bar.Controls.Add(MakeIconButton(IconKind.NewProject, 38, (_, _) => NewProject(), "새 프로젝트 — 작업 폴더에 새 폴더를 만들고 Claude/GPT 세션 시작"));
        bar.Controls.Add(MakeIconButton(IconKind.Refresh, 38, (_, _) => RefreshSessions(), "최근 클로드 세션 목록 새로고침"));
        // 삭제 드롭다운(앱에서 삭제 / 저장폴더 삭제)
        var btnDelete = MakeIconButton(IconKind.Delete, 38, null, "선택 세션 삭제 — 앱에서 숨김 / 세션 기록 휴지통");
        btnDelete.Click += (_, _) =>
        {
            var m = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Bg2, ForeColor = Theme.Text };
            m.Items.Add("앱에서 삭제 (목록에서 숨김)", null, (_, _) => HideSelectedSessions());
            m.Items.Add("세션 저장폴더 삭제 (휴지통)", null, (_, _) => DeleteSelectedSessionStorage());
            m.Show(btnDelete, new Point(0, btnDelete.Height));
        };
        bar.Controls.Add(btnDelete);
        panel.Controls.Add(bar, 0, 0);

        _sessionView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = false,
            HideSelection = false,
            MultiSelect = true   // 여러 세션 선택 가능
        };
        _sessionView.Columns.Add("세션", 140);
        _sessionView.Columns.Add("폴더", 300);
        _sessionView.Columns.Add("최근", 116);
        // 폴더 열이 남는 폭을 채우도록(경로 잘림·빈 공간 제거)
        _sessionView.Resize += (_, _) => FitSessionColumns();
        _sessionView.DoubleClick += (_, _) => ResumeSelectedSessions();
        _sessionView.ContextMenuStrip = BuildSessionContextMenu();
        panel.Controls.Add(_sessionView, 0, 1);
        return panel;
    }

    /// <summary>세션 목록 우클릭 메뉴: 복구 / 앱에서 삭제(숨김) / 세션 저장폴더 삭제(휴지통).</summary>
    private ContextMenuStrip BuildSessionContextMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Bg2, ForeColor = Theme.Text };
        menu.Items.Add("세션 이어하기", null, (_, _) => ResumeSelectedSessions());
        menu.Items.Add("세션 새로 하기", null, (_, _) => LaunchNewSelectedSessions());
        menu.Items.Add("탐색기에서 폴더 열기", null, (_, _) => OpenSelectedSessionFolder());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("앱에서 삭제 (목록에서 숨김)", null, (_, _) => HideSelectedSessions());
        menu.Items.Add("세션 기록 삭제 (휴지통)", null, (_, _) => DeleteSelectedSessionStorage());
        // 빈 곳(선택한 세션 없음) 우클릭에는 메뉴를 띄우지 않는다 — 모든 항목이 선택한 세션을 대상으로 한다
        menu.Opening += (_, e) => { if (GetSelectedSessions().Count == 0) e.Cancel = true; };
        return menu;
    }

    private GroupBox BuildMonitorGroup()
    {
        var grp = new DarkGroupBox { Text = "모니터 (실제 배치)", Size = new Size(190, 176), Margin = new Padding(4) };
        _monitorMap = new MonitorMapControl
        {
            Location = new Point(10, 20),
            Size = new Size(170, 122)
        };
        _monitorMap.SelectionChanged += (_, _) =>
        {
            if (_applyingConfig || _syncingMonitors) return; // 복원/재적용은 의도가 아니다
            CaptureMonitorSelection();
            SaveConfig();
        };
        _chkSpan = new CheckBox
        {
            Text = "모니터 걸침",
            Location = new Point(10, 148),
            AutoSize = true
        };
        _toolTip.SetToolTip(_chkSpan, "선택한 모니터들을 하나의 영역으로 걸쳐서 배치합니다.");
        _monitorMap.SingleSelect = !_chkSpan.Checked; // 걸쳐배치 꺼짐 → 한 개만 선택
        grp.Controls.Add(_monitorMap);
        grp.Controls.Add(_chkSpan);
        return grp;
    }

    private GroupBox BuildArrangeGroup()
    {
        var grp = new DarkGroupBox { Text = "정렬", Size = new Size(210, 176), Margin = new Padding(4) };

        var btnAuto = MakeIconButton(IconKind.AutoArrange, 44, (_, _) => DoAuto(), "자동 배치 — 개수·비율로 최적 방향 자동");
        btnAuto.Location = new Point(10, 26); btnAuto.Size = new Size(44, 40);
        btnAuto.Tag = "accent"; // 일반 버튼 배경 + 골드 아이콘으로만 강조(항상 눌린 느낌 방지)

        var btnH = MakeIconButton(IconKind.SplitH, 44, (_, _) => DoArrange(LayoutDirection.Horizontal), "가로 분할 (좌우로 나란히)");
        btnH.Location = new Point(58, 26); btnH.Size = new Size(44, 40);
        var btnV = MakeIconButton(IconKind.SplitV, 44, (_, _) => DoArrange(LayoutDirection.Vertical), "세로 분할 (위아래로 쌓기)");
        btnV.Location = new Point(106, 26); btnV.Size = new Size(44, 40);
        var btnG = MakeIconButton(IconKind.Grid, 44, (_, _) => DoFixedGrid(), "격자(바둑판) 배치 — 창 1개면 1/4, 2개면 2칸 (빈 칸은 비움)");
        btnG.Location = new Point(154, 26); btnG.Size = new Size(44, 40);

        // 2행: 일괄(전체 최소화 / 다시 보이기 / 정렬 직전 복원)
        var btnMin = MakeIconButton(IconKind.MinimizeAll, 44, (_, _) => DoBulk(BulkKind.Minimize), "전체 최소화");
        btnMin.Location = new Point(10, 72); btnMin.Size = new Size(44, 40);
        var btnShow = MakeIconButton(IconKind.ShowAll, 44, (_, _) => DoBulk(BulkKind.Show), "전체 다시 보이기");
        btnShow.Location = new Point(58, 72); btnShow.Size = new Size(44, 40);
        var btnRestore = MakeIconButton(IconKind.RestorePrev, 44, (_, _) => DoBulk(BulkKind.Restore), "정렬 직전 복원 (되돌리기)");
        btnRestore.Location = new Point(106, 72); btnRestore.Size = new Size(44, 40);

        _chkLink = new CheckBox { Text = "인접 창 연동", AutoSize = true, Location = new Point(10, 118), Checked = _linkAdjacent };
        _chkLink.CheckedChanged += (_, _) => { if (_applyingConfig) return; LinkAdjacent = _chkLink.Checked; };
        _toolTip.SetToolTip(_chkLink, "붙여서 조정 — 타일 경계를 드래그하면 맞닿은 옆 창이 함께 따라 붙습니다.");

        // 창 자동 배치(감시 모드): 새 창이 열리거나 닫히면 자동으로 재배치
        _chkWatch = new CheckBox { Text = "창 자동 배치", AutoSize = true, Location = new Point(10, 142) };
        _toolTip.SetToolTip(_chkWatch, "감시 모드 — 터미널 창이 열리거나 닫히면 마지막 방향으로 자동 재배치합니다.");
        _chkWatch.CheckedChanged += (_, _) =>
        {
            if (_applyingConfig) return;
            _watchMode = _chkWatch.Checked;
            _watcher.SetEnabled(_watchMode);
            SaveConfig();
            SetStatus(_watchMode ? "창 자동 배치 ON — 창이 열리거나 닫히면 자동 재배치." : "창 자동 배치 OFF.");
        };

        // 창 1개일 때 1/3 폭: 체크/해제 즉시 그 한 창을 1/3 ↔ 전체로 다시 맞춘다
        _chkSingleThird = new CheckBox { Text = "⅓ 폭 유지", AutoSize = true, Location = new Point(118, 142) };
        _toolTip.SetToolTip(_chkSingleThird,
            "창마다 모니터 1/3 폭(Win+Alt+→ 크기)으로 오른쪽부터 배치합니다(최대 3개). " +
            "새 창이 떠도 기존 창 크기·위치는 유지됩니다. 4개 이상이면 일반 배치. 해제하면 일반 배치로 되돌립니다.");
        _chkSingleThird.CheckedChanged += (_, _) =>
        {
            if (_applyingConfig) return;
            _singleThird = _chkSingleThird.Checked;
            SaveConfig();
            var targets = GetTargetWindows();
            if (targets.Count is >= 1 and <= TilingEngine.MaxThirdColumns)
                DoArrange(_currentDirection, targets); // 1/3 칸에 담기는 개수면 바로 적용/해제
            else SetStatus(_singleThird ? "⅓ 폭 유지 ON — 창 1~3개일 때 1/3 폭으로 배치합니다." : "⅓ 폭 유지 OFF.");
        };

        grp.Controls.Add(btnAuto);
        grp.Controls.Add(btnH);
        grp.Controls.Add(btnV);
        grp.Controls.Add(btnG);
        grp.Controls.Add(btnMin);
        grp.Controls.Add(btnShow);
        grp.Controls.Add(btnRestore);
        grp.Controls.Add(_chkLink);
        grp.Controls.Add(_chkWatch);
        grp.Controls.Add(_chkSingleThird);
        return grp;
    }

    /// <summary>작업 세트(창 배치 저장/복원) + 감시 모드(새 창 자동 배치) 그룹.</summary>
    private GroupBox BuildWorkSetGroup()
    {
        var grp = new DarkGroupBox { Text = "작업 세트", Size = new Size(208, 176), Margin = new Padding(4) };

        _cboWorkSets = new ComboBox { Location = new Point(10, 24), Size = new Size(188, 24), DropDownStyle = ComboBoxStyle.DropDownList };

        var btnSave = MakeIconButton(IconKind.Save, 44, (_, _) => SaveWorkSetPrompt(), "현재 창 배치 저장");
        btnSave.Location = new Point(10, 54); btnSave.Size = new Size(44, 34);
        var btnApply = MakeIconButton(IconKind.Apply, 44, (_, _) => { if (_cboWorkSets.SelectedItem is string s) ApplyWorkSet(s); else SetStatus("적용할 작업 세트를 선택하세요."); }, "저장한 배치로 복원(적용) — 닫힌 세션은 재실행");
        btnApply.Location = new Point(58, 54); btnApply.Size = new Size(44, 34);
        var btnDel = MakeIconButton(IconKind.Delete, 44, (_, _) => { if (_cboWorkSets.SelectedItem is string s) DeleteWorkSet(s); }, "작업 세트 삭제");
        btnDel.Location = new Point(106, 54); btnDel.Size = new Size(44, 34);

        var hint = new Label
        {
            Text = "현재 창 배치를 저장 →\n한 번에 복원(적용).\n닫힌 세션은 자동 재실행.",
            AutoSize = true,
            Location = new Point(10, 96),
            Font = new Font("Segoe UI", 8F)
        };

        grp.Controls.Add(_cboWorkSets);
        grp.Controls.Add(btnSave);
        grp.Controls.Add(btnApply);
        grp.Controls.Add(btnDel);
        grp.Controls.Add(hint);
        return grp;
    }

    /// <summary>아이콘만 있는 버튼(텍스트 없음). 이미지는 RestyleIcons에서 테마 색으로 그린다. 1초 툴팁 등록.</summary>
    private Button MakeIconButton(IconKind kind, int width, EventHandler? onClick, string tooltip, bool track = true)
    {
        var b = new RoundedButton
        {
            Text = "", Width = width, Height = 28, Margin = new Padding(2),
            ImageAlign = ContentAlignment.MiddleCenter
        };
        if (onClick is not null) b.Click += onClick;
        if (track) _iconButtons.Add((b, kind));
        _toolTip.SetToolTip(b, tooltip);
        return b;
    }

    /// <summary>툴팁: 1초 뒤 표시 + 다크/라이트 오너드로우.</summary>
    private void SetupToolTip()
    {
        _toolTip.InitialDelay = 500;    // 마우스 오버 0.5초 뒤
        _toolTip.ReshowDelay = 400;
        _toolTip.AutoPopDelay = 9000;
        _toolTip.OwnerDraw = true;
        _toolTip.Popup += (_, e) =>
        {
            string text = (e.AssociatedControl is null ? "" : _toolTip.GetToolTip(e.AssociatedControl)) ?? "";
            var sz = TextRenderer.MeasureText(text, Theme.Base);
            e.ToolTipSize = new Size(sz.Width + 18, sz.Height + 10);
        };
        _toolTip.Draw += (_, e) =>
        {
            using var bg = new SolidBrush(Theme.Bg2);
            e.Graphics.FillRectangle(bg, e.Bounds);
            using var pen = new Pen(Theme.BorderHi);
            e.Graphics.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, Theme.Base, e.Bounds, Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };
    }

    /// <summary>아이콘 버튼 이미지를 현재 테마 색으로 (재)생성. 테마 전환 시에도 호출.</summary>
    private void RestyleIcons()
    {
        foreach (var (btn, kind) in _iconButtons)
        {
            var color = (btn.Tag as string) is "primary" or "accent" ? Theme.Gold : Theme.Text; // 주/강조 버튼은 골드 아이콘
            var old = btn.Image;
            btn.Image = Icons.Draw(kind, 18, color);
            old?.Dispose();
        }
        RestyleSessionIcons();
        UpdateToggleAllButton();
    }

    /// <summary>
    /// 세션 목록 종류 아이콘(0=Claude, 1=GPT)을 현재 테마 색으로 (재)생성한다.
    /// 색은 목록 글자색 규칙과 같게 맞춘다(Claude=기본 강조색, GPT=초록).
    /// </summary>
    private void RestyleSessionIcons()
    {
        if (_sessionView is null) return;

        int px = LogicalToDeviceUnits(16);
        var list = new ImageList { ImageSize = new Size(px, px), ColorDepth = ColorDepth.Depth32Bit };
        list.Images.Add(Icons.Draw(IconKind.Claude, px, Theme.Claude));
        list.Images.Add(Icons.Draw(IconKind.Gpt, px, Theme.Gpt));
        list.Images.Add(Icons.Draw(IconKind.Gemini, px, Theme.Gemini));

        var old = _sessionIcons;
        _sessionIcons = list;
        _sessionView.SmallImageList = list;
        old?.Dispose();
    }

    private bool AllTerminalsChecked()
    {
        foreach (ListViewItem i in _listView.Items) if (!i.Checked) return false;
        return true;
    }

    private bool _updateChecking;

    /// <summary>
    /// GitHub Releases에서 최신 버전을 확인하고, 새 버전이면 다운로드→교체→재실행한다.
    /// silent=true면 실패/최신일 때 조용히(시작 시). false면 상태바로 결과 안내.
    /// </summary>
    private async Task CheckUpdateAsync(bool silent)
    {
        if (_updateChecking) return;
        _updateChecking = true;
        try
        {
            if (!silent) SetStatus("업데이트 확인 중…");
            UpdateInfo? info;
            try { info = await AutoUpdateService.CheckLatestAsync(); }
            catch (Exception ex) { if (!silent) SetStatus($"업데이트 확인 실패: {ex.Message}"); return; }

            if (info is null) { if (!silent) SetStatus("릴리스 정보를 찾을 수 없습니다."); return; }
            if (info.Version <= AppVersion.Current)
            {
                if (!silent) SetStatus($"이미 최신 버전입니다 (v{AppVersion.Display}).");
                return;
            }

            var res = MessageBox.Show(this,
                $"새 버전 v{info.Version} 이(가) 있습니다. 지금 업데이트할까요?\n(현재 v{AppVersion.Display})",
                "업데이트", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (res != DialogResult.Yes) return;

            SetStatus($"v{info.Version} 다운로드 중…");
            string? newExe;
            try { newExe = await AutoUpdateService.DownloadAsync(info); }
            catch (Exception ex) { SetStatus($"다운로드 실패: {ex.Message}"); return; }
            if (newExe is null) { SetStatus("다운로드 실패."); return; }

            if (!AutoUpdateService.ApplyAndRestart(newExe)) { SetStatus("업데이트 적용 실패."); return; }
            _reallyExit = true;             // 트레이 최소화 가드 우회하고 실제 종료
            Application.Exit();             // 종료 후 배치가 교체·재실행
        }
        finally { _updateChecking = false; }
    }

    /// <summary>모두 선택 ↔ 모두 해제 토글(현재 상태의 반대로).</summary>
    private void ToggleAllChecks()
    {
        bool all = _listView.Items.Count > 0 && AllTerminalsChecked();
        SetAllChecks(!all);
        UpdateToggleAllButton();
    }

    /// <summary>토글 버튼 라벨/아이콘을 현재 선택 상태에 맞춰 갱신.</summary>
    private void UpdateToggleAllButton()
    {
        if (_btnToggleAll is null) return;
        bool all = _listView.Items.Count > 0 && AllTerminalsChecked();
        var old = _btnToggleAll.Image;
        _btnToggleAll.Image = Icons.Draw(all ? IconKind.CheckFilled : IconKind.CheckEmpty, 18, Theme.Text);
        old?.Dispose();
    }

    private static Icon TryGetAppIcon()
    {
        // 1순위: 임베드된 app.ico(멀티 해상도 — 창/트레이 선명)
        try
        {
            using var s = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico");
            if (s is not null) return new Icon(s);
        }
        catch { /* 폴백 */ }

        // 2순위: exe에 박힌 아이콘
        try
        {
            string? p = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(p))
            {
                var ico = Icon.ExtractAssociatedIcon(p);
                if (ico is not null) return ico;
            }
        }
        catch { /* 폴백 */ }

        return SystemIcons.Application;
    }

    // ==== 트레이 ====
    private void SetupTray()
    {
        _tray = new NotifyIcon
        {
            Text = "TileCLI",
            Icon = TryGetAppIcon(),
            Visible = true,   // 창 표시 여부와 무관하게 트레이 아이콘은 항상 유지
            ContextMenuStrip = BuildTrayMenu()
        };
        _tray.DoubleClick += (_, _) => RestoreFromTray();
    }

    /// <summary>트레이 우클릭 메뉴(현재 테마 색으로 생성).</summary>
    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Bg2, ForeColor = Theme.Text };
        menu.Items.Add("열기", null, (_, _) => RestoreFromTray());
        menu.Items.Add("업데이트 확인", null, async (_, _) => await CheckUpdateAsync(silent: false));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("완전 종료", null, (_, _) => ExitApp());
        return menu;
    }

    /// <summary>X로 닫을 때: 숨기지 않고 최소화 → 작업표시줄 버튼 유지(클릭하면 바로 복원).</summary>
    private void MinimizeToTaskbar()
    {
        WindowState = FormWindowState.Minimized;
        SetStatus("작업표시줄로 최소화됨 — 완전 종료는 트레이 메뉴.");
    }

    private void HideToTray()
    {
        if (_tray is not null) _tray.Visible = true;
        // ShowInTaskbar를 토글하지 않는다: 창 핸들 재생성으로 전역 단축키가 풀림.
        // Hide()만으로 작업표시줄에서 사라지고, 핸들이 유지돼 단축키가 계속 동작한다.
        Hide();
        SetStatus("트레이로 최소화됨 — 트레이 아이콘에서 '완전 종료'.");
    }

    /// <summary>
    /// 세션 패널(우측)이 ~480px가 되도록 스플리터를 설정하고 MinSize를 부여.
    /// 폭이 확정된 뒤(Load/Shown)에만 1회 적용한다. SplitterDistance를 먼저 유효 범위로 잡은 뒤
    /// MinSize를 줘야 검증 예외를 피한다.
    /// </summary>
    private void SetInitialSplitter()
    {
        if (_splitterSet) return;
        int avail = _split.Width;
        if (avail < 820) return; // 아직 레이아웃 전(폭 부족)이면 기본 유지, 다음 기회에 재시도
        try
        {
            int dist = Math.Clamp(430, 25, avail - 25);
            _split.SplitterDistance = dist;   // 터미널 패널 폭 430(고정). 나머지는 세션 패널
            _split.Panel1MinSize = 320;
            _split.Panel2MinSize = 380;
            _splitterSet = true;
            FitTerminalColumns();
            FitSessionColumns();
        }
        catch { /* 경계 위반 방어 */ }
    }

    protected override void OnShown(EventArgs e)
    {
        SetInitialSplitter(); // Load 시 폭이 아직 안 잡혔을 수 있어 여기서 한 번 더(base 이전 적용)
        base.OnShown(e);
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; // 최대화 상태는 유지
        Activate();
        BringToFront();
        // 트레이 아이콘은 창을 열어도 숨기지 않고 항상 유지한다.
    }

    private void ExitApp()
    {
        _reallyExit = true;
        Close();
    }

    // ---- 데이터 갱신 ----
    private void RefreshMonitors()
    {
        _monitors = MonitorService.Enumerate();
        _syncingMonitors = true;
        try { _monitorMap.SetMonitors(_monitors, DesiredIndices()); }
        finally { _syncingMonitors = false; }
    }

    /// <summary>
    /// 저장된 의도(_desiredMonitors)에 해당하는 현재 모니터 인덱스.
    /// 하나도 연결돼 있지 않으면 주 모니터로 임시 폴백하되 의도 목록은 건드리지 않는다.
    /// </summary>
    private List<int> DesiredIndices()
    {
        var idx = new List<int>();
        for (int i = 0; i < _monitors.Count; i++)
            if (_desiredMonitors.Contains(_monitors[i].DeviceName, StringComparer.OrdinalIgnoreCase))
                idx.Add(i);

        _monitorFallback = idx.Count == 0 && _desiredMonitors.Count > 0;
        if (idx.Count == 0 && _monitors.Count > 0)
        {
            int pi = _monitors.FindIndex(x => x.IsPrimary);
            idx.Add(pi < 0 ? 0 : pi);
        }
        return idx;
    }

    /// <summary>모니터 목록은 그대로 두고 체크 상태만 의도에 맞춰 다시 적용.</summary>
    private void ApplyMonitorSelection()
    {
        _syncingMonitors = true;
        try
        {
            var idx = DesiredIndices();
            for (int i = 0; i < _monitors.Count; i++) _monitorMap.SetChecked(i, idx.Contains(i));
        }
        finally { _syncingMonitors = false; }
    }

    /// <summary>사용자가 직접 고른 결과를 의도로 확정(지금 없는 모니터는 이때 정리된다).</summary>
    private void CaptureMonitorSelection()
    {
        var list = new List<string>();
        foreach (int idx in _monitorMap.CheckedIndices)
            if (idx >= 0 && idx < _monitors.Count) list.Add(_monitors[idx].DeviceName);
        _desiredMonitors = list;
        _monitorFallback = false;
    }

    /// <summary>저장된 모니터가 지금 없어 주 모니터로 임시 배치 중이면 상태바에 알린다.</summary>
    private void NotifyMonitorFallback()
    {
        if (!_monitorFallback || _desiredMonitors.Count == 0) return;
        SetStatus($"저장된 모니터({string.Join(", ", _desiredMonitors)})가 연결돼 있지 않아 주 모니터로 임시 배치합니다 — 다시 연결되면 자동 복원됩니다.");
    }

    private void RefreshList()
    {
        if (_dragActive) CancelDrag(); // 갱신으로 행이 재구성되면 진행 중 드래그는 무효

        var previouslyChecked = GetCheckedHandles();

        _terminals = WindowDiscovery.Discover(_gptNames, _claudeTitleMarkers, _gptTitleMarkers,
            string.IsNullOrWhiteSpace(_gptSessionsDir) ? null : _gptSessionsDir);

        // 판별된 CLI만 표시: AI 창(종류 미상 포함)만 남기고 일반/서버 창은 제외
        if (_claudeGptOnly)
            _terminals = _terminals.Where(t => t.IsAi).ToList();

        // 배치 순서 = 목록 순서(맨 위 = 화면 왼쪽). 한번 목록에 오른 창은 자리를 지키고 신규 창은 뒤에 붙는다.
        // 탐지 순서(Z순서)는 창을 클릭할 때마다 바뀌어, 그대로 쓰면 재배치 때마다 창이 뒤섞인다.
        // 처음 채울 때는 지금 화면 위치(왼쪽→오른쪽, 위→아래) 순으로 세워 현재 배치를 잇는다.
        if (_windowOrder.Count == 0)
        {
            _terminals = _terminals
                .Select(t => (t, ok: TilingEngine.TryGetVisibleRect(t.Handle, out var r) && !NativeMethods.IsIconic(t.Handle), r)) // 최소화 창은 맨 뒤
                .OrderBy(x => x.ok ? 0 : 1).ThenBy(x => x.r.Left).ThenBy(x => x.r.Top)
                .Select(x => x.t).ToList();
            _windowOrder = _terminals.Select(t => t.Handle).ToList();
        }
        else
        {
            var byHandle = _terminals.ToDictionary(t => t.Handle);
            var ordered = new List<TerminalWindow>(_terminals.Count);
            foreach (var h in _windowOrder)
                if (byHandle.Remove(h, out var t)) ordered.Add(t);
            foreach (var t in _terminals)
                if (byHandle.ContainsKey(t.Handle)) ordered.Add(t); // 남은 신규 창(탐지 순서)
            _terminals = ordered;
            _windowOrder = _terminals.Select(t => t.Handle).ToList(); // 닫힌 창 정리 + 신규 반영
        }

        // 닫힌 창은 제외 집합에서 정리
        _excluded.RemoveWhere(h => _terminals.All(t => t.Handle != h));
        ParkNewPlainWindows();

        // 실제 정렬 제외 집합 = 수동 제외 ∪ (AI아님 옵션이면 Claude/GPT 아닌 창)
        var wasExcluded = new HashSet<IntPtr>(_arrangeExcluded);
        _arrangeExcluded.Clear();
        foreach (var t in _terminals)
            if (_excluded.Contains(t.Handle) || (_excludeNonAi && !t.IsAi))
                _arrangeExcluded.Add(t.Handle);

        // 제외 그룹에 새로 들어간 창만 최소화(옵션). 시작 로드 중엔 건드리지 않고, 사용자가 다시 띄운 창은 다시 내리지 않는다.
        if (_minimizeExcluded && _uiReady)
            MinimizeWindows(_arrangeExcluded.Where(h => !wasExcluded.Contains(h)));

        _listView.BeginUpdate();
        _listView.Items.Clear();
        foreach (var t in _terminals)
        {
            bool excluded = _arrangeExcluded.Contains(t.Handle);
            var item = new ListViewItem(t.DisplayTitle) { Tag = t.Handle, Group = excluded ? _grpExcluded : _grpTarget };
            item.SubItems.Add(t.KindLabel);
            item.UseItemStyleForSubItems = false;
            // 제외 창은 흐리게, 정렬 대상은 종류 셀만 강조색
            foreach (ListViewItem.ListViewSubItem si in item.SubItems) si.ForeColor = excluded ? Theme.TextDim : Theme.Text;
            if (!excluded)
                item.SubItems[1].ForeColor = t.Kind switch
                {
                    TerminalKind.Claude => Theme.Claude,
                    TerminalKind.Gpt => Theme.Gpt,
                    TerminalKind.Gemini => Theme.Gemini,
                    TerminalKind.Ai => Theme.Text,   // AI지만 종류 미상: 강조색 없이 본문색
                    _ => Theme.TextDim
                };
            item.Checked = previouslyChecked.Contains(t.Handle);
            _listView.Items.Add(item);
        }
        int excludedCount = _arrangeExcluded.Count;
        _grpTarget.Header = $"정렬 대상 ({_terminals.Count - excludedCount})";
        _grpExcluded.Header = $"제외 ({excludedCount})";
        // 제외가 비어도 절취선(그룹 헤더)을 상시 유지 + 드래그 드롭 힌트(빈 그룹은 헤더가 숨으므로 안내 행을 둔다)
        if (excludedCount == 0)
        {
            var ph = new ListViewItem("↓ 여기로 드래그하면 정렬에서 제외") { Group = _grpExcluded, Tag = null, ForeColor = Theme.TextDim };
            ph.SubItems.Add("");
            ph.UseItemStyleForSubItems = true;
            _listView.Items.Add(ph);
        }
        _listView.EndUpdate();
        FitTerminalColumns();
        int claudeCount = _terminals.Count(t => t.Kind == TerminalKind.Claude);
        int gptCount = _terminals.Count(t => t.Kind == TerminalKind.Gpt);
        int geminiCount = _terminals.Count(t => t.Kind == TerminalKind.Gemini);
        int aiCount = _terminals.Count(t => t.Kind == TerminalKind.Ai);
        string kinds = $"Claude {claudeCount}, GPT {gptCount}" + (geminiCount > 0 ? $", Gemini {geminiCount}" : "")
            + (aiCount > 0 ? $", AI {aiCount}" : "");
        _lblCount.Text = $"터미널 {_terminals.Count}개 ({kinds})";
        UpdateToggleAllButton();
        SetStatus($"목록 갱신: {_terminals.Count}개 탐지 ({kinds}).");
    }

    private void RefreshProfiles()
    {
        _profiles = _profileStore.Load();
        _optionsForm?.RefreshProfileList(); // 옵션 창이 열려있으면 목록 갱신
    }

    /// <summary>옵션 창용: 저장된 프로파일 이름 목록.</summary>
    public List<string> ProfileNames => _profiles.Select(p => p.Name).ToList();

    /// <summary>옵션 창용: 선택 프로파일(설정 저장/복원).</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string SelectedProfile
    {
        get => _selectedProfile;
        set { _selectedProfile = value ?? string.Empty; SaveConfig(); }
    }

    private void RefreshSessions()
    {
        string? gptDir = string.IsNullOrWhiteSpace(_gptSessionsDir) ? null : _gptSessionsDir;
        List<ClaudeSession> sessions;
        try { sessions = ClaudeSessionService.GetRecent(30, _settings.HiddenSessions, gptDir); }
        catch { sessions = new List<ClaudeSession>(); }

        ShowSessions(sessions);
        if (sessions.Count == 0)
            SetStatus("최근 세션 없음 (Claude ~/.claude/projects · GPT ~/.codex/sessions · Gemini ~/.gemini/tmp).");
    }

    /// <summary>목록 비교용 서명(순서·세션·분 단위 시각·표시 이름). 같으면 다시 그리지 않는다.</summary>
    private static string SessionSignature(List<ClaudeSession> sessions) =>
        string.Join("\n", sessions.Select(s => $"{s.Kind}|{s.Cwd}|{s.SessionId}|{s.LastActive:yyyyMMddHHmm}|{s.DisplayLabel}"));

    /// <summary>세션 목록을 다시 채운다. 선택(종류+폴더 기준)과 스크롤 위치는 유지한다.</summary>
    private void ShowSessions(List<ClaudeSession> sessions)
    {
        var selected = GetSelectedSessions().Select(s => (s.Kind, s.Cwd)).ToHashSet();
        int top = _sessionView.TopItem?.Index ?? 0;
        _sessionSig = SessionSignature(sessions);

        _sessionView.BeginUpdate();
        _sessionView.Items.Clear();
        foreach (var s in sessions)
        {
            // 앞머리에 종류 아이콘(Claude 스파크 / GPT 육각 / Gemini 별) + GPT·Gemini는 글자색으로도 구분.
            var color = s.Kind switch { TerminalKind.Gpt => Theme.Gpt, TerminalKind.Gemini => Theme.Gemini, _ => Theme.Text };
            var it = new ListViewItem(s.DisplayLabel)
            {
                Tag = s,
                ToolTipText = $"[{KindName(s.Kind)}] {s.Cwd}",
                ForeColor = color,
                ImageIndex = s.Kind switch { TerminalKind.Gpt => 1, TerminalKind.Gemini => 2, _ => 0 }
            };
            it.SubItems.Add(s.Cwd);
            it.SubItems.Add(s.LastActive.ToString("yyyy-MM-dd HH:mm"));
            _sessionView.Items.Add(it);
            if (selected.Contains((s.Kind, s.Cwd))) it.Selected = true;
        }
        _sessionView.EndUpdate();
        FitSessionColumns();
        if (top > 0 && top < _sessionView.Items.Count) _sessionView.TopItem = _sessionView.Items[top];
    }

    /// <summary>
    /// 세션 폴더(Claude·GPT·Gemini) 변경을 감시해 목록을 자동 갱신한다. 감시 이벤트는 더티 표시만 하고,
    /// 5초 틱에서 백그라운드로 스캔한다(스캔 약 0.7초 → UI 스레드에서 하지 않는다).
    /// </summary>
    private void StartSessionWatch()
    {
        string gptRoot = string.IsNullOrWhiteSpace(_gptSessionsDir) ? ClaudeSessionService.GptSessionsRoot : _gptSessionsDir;
        foreach (var root in new[] { ClaudeSessionService.ProjectsRoot, gptRoot, ClaudeSessionService.GeminiRoot })
        {
            if (!Directory.Exists(root)) continue; // 없는 폴더는 60초 안전망 갱신이 맡는다
            try
            {
                var w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                w.Created += (_, _) => _sessionsDirty = true;
                w.Changed += (_, _) => _sessionsDirty = true;
                w.Deleted += (_, _) => _sessionsDirty = true;
                w.Renamed += (_, _) => _sessionsDirty = true;
                w.Error += (_, _) => _sessionsDirty = true; // 버퍼 넘침 등 → 놓친 변경이 있을 수 있으니 다시 스캔
                w.EnableRaisingEvents = true;
                _sessionWatchers.Add(w);
            }
            catch (IOException) { }
            catch (ArgumentException) { }
            catch (UnauthorizedAccessException) { }
        }
        _sessionSync = new System.Windows.Forms.Timer { Interval = 5000 };
        _sessionSync.Tick += (_, _) => SessionSyncTick();
        _sessionSync.Start();
    }

    private void SessionSyncTick()
    {
        if (++_sessionSyncTicks % 12 == 0) _sessionsDirty = true; // 60초 안전망(감시 누락·나중에 생긴 폴더)
        if (!_sessionsDirty || _sessionScanBusy) return;
        if (!Visible || WindowState == FormWindowState.Minimized) return;   // 안 보일 땐 미뤘다가 보일 때 갱신
        if (_sessionView.ContextMenuStrip?.Visible == true) return;          // 우클릭 메뉴 조작 중엔 목록을 갈지 않는다

        _sessionsDirty = false;
        _sessionScanBusy = true;
        var hidden = _settings.HiddenSessions.ToList();
        string? gptDir = string.IsNullOrWhiteSpace(_gptSessionsDir) ? null : _gptSessionsDir;
        Task.Run(() =>
        {
            List<ClaudeSession>? list = null;
            try { list = ClaudeSessionService.GetRecent(30, hidden, gptDir); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            try
            {
                BeginInvoke(() =>
                {
                    _sessionScanBusy = false;
                    if (list is not null && SessionSignature(list) != _sessionSig) ShowSessions(list);
                });
            }
            catch (InvalidOperationException) { } // 종료 중(핸들 없음)
        });
    }

    /// <summary>
    /// 터미널 목록 제목을 실제 창 제목과 동기화(제자리 텍스트만 갱신 — 체크·선택·스크롤 보존).
    /// 클로드가 작업 중 창 제목을 계속 바꾸므로(/rename 포함) 목록이 스테일해지는 것을 방지한다.
    /// </summary>
    private void SyncTerminalTitles()
    {
        if (IsDisposed || _dragActive || _listView.Items.Count == 0) return;
        foreach (ListViewItem it in _listView.Items)
        {
            if (it.Tag is not IntPtr h || !NativeMethods.IsWindow(h)) continue;
            string title = NativeMethods.GetWindowTitle(h);
            if (string.IsNullOrWhiteSpace(title)) continue;      // 빈 제목은 기존 표시 유지
            if (!string.Equals(it.Text, title, StringComparison.Ordinal))
                it.Text = title;
        }
    }

    /// <summary>제목 열이 목록 폭을 채우도록(종류 열 제외한 나머지). ClientSize는 세로 스크롤바를 이미 제외함.</summary>
    private void FitTerminalColumns()
    {
        if (_listView is null || _listView.Columns.Count < 2) return;
        int w = _listView.ClientSize.Width - _listView.Columns[1].Width;
        _listView.Columns[0].Width = Math.Max(160, w);
    }

    /// <summary>세션=고정 자연폭(넓히지 않음), 최근=날짜+시간 폭, 폴더가 나머지를 흡수(끝 빈 헤더 방지).</summary>
    private void FitSessionColumns()
    {
        if (_sessionView is null || _sessionView.Columns.Count < 3) return;
        int cw = _sessionView.ClientSize.Width;
        int recent = Math.Clamp(TextRenderer.MeasureText("2026-07-21 21:19", _sessionView.Font).Width + 16, 110, 190); // 최근 = 날짜+시간 폭
        int name = 165;                                // 세션 = 고정 자연폭
        int folder = cw - name - recent;               // 폴더 = 나머지 흡수
        if (folder < 140) { folder = 140; name = Math.Max(90, cw - folder - recent); } // 폭 부족 시 세션 축소
        _sessionView.Columns[0].Width = name;
        _sessionView.Columns[1].Width = folder;
        _sessionView.Columns[2].Width = recent;
    }

    /// <summary>
    /// 새로 열린 일반(AI 아닌) 터미널은 제외 그룹에 넣는다(최소화는 '제외 항목 자동 최소화' 옵션이 맡음).
    /// 앱 시작 때 이미 열려 있던 창은 건드리지 않는다.
    /// 그 창에서 나중에 claude/codex를 띄워 AI 창이 되면 제외를 풀고 다시 보이게 한다(감시 모드가 이어서 재배치).
    /// TileCLI가 여는 세션 창은 제목에 마커(✳/codex)가 처음부터 붙어 있어 대상이 아니다.
    /// </summary>
    private void ParkNewPlainWindows()
    {
        var alive = _terminals.Select(t => t.Handle).ToHashSet();
        _seenHandles.IntersectWith(alive);
        _autoParked.IntersectWith(alive);

        foreach (var t in _terminals)
        {
            if (_autoParked.Contains(t.Handle) && t.IsAi)
            {
                _autoParked.Remove(t.Handle);
                // 사용자가 이미 직접 포함시킨 창이면 창 상태는 건드리지 않는다
                if (_excluded.Remove(t.Handle) && NativeMethods.IsIconic(t.Handle))
                    NativeMethods.ShowWindow(t.Handle, NativeMethods.SW_RESTORE);
            }

            if (!_seenHandles.Add(t.Handle) || !_seenInitialized || t.IsAi) continue;
            _autoParked.Add(t.Handle);
            _excluded.Add(t.Handle);
        }
        _seenInitialized = true;
    }

    /// <summary>창들을 최소화(이미 최소화된 창은 건너뜀). 최소화한 개수를 돌려준다.</summary>
    private static int MinimizeWindows(IEnumerable<IntPtr> handles)
    {
        int n = 0;
        foreach (var h in handles.ToList())
            if (!NativeMethods.IsIconic(h) && NativeMethods.ShowWindow(h, NativeMethods.SW_MINIMIZE)) n++;
        return n;
    }

    // ---- 선택 헬퍼 ----
    private HashSet<IntPtr> GetCheckedHandles()
    {
        var set = new HashSet<IntPtr>();
        foreach (ListViewItem item in _listView.Items)
            if (item.Checked && item.Tag is IntPtr h) set.Add(h);
        return set;
    }

    private List<IntPtr> GetTargetWindows()
    {
        // 제외된 창(수동/AI아님)은 항상 정렬 대상에서 뺀다.
        var checkedHandles = new List<IntPtr>();
        foreach (ListViewItem item in _listView.Items)
            if (item.Checked && item.Tag is IntPtr h && !_arrangeExcluded.Contains(h)) checkedHandles.Add(h);

        if (checkedHandles.Count == 0)
            foreach (ListViewItem item in _listView.Items)
                if (item.Tag is IntPtr h && !_arrangeExcluded.Contains(h)) checkedHandles.Add(h);

        return checkedHandles;
    }

    private (List<MonitorTarget> monitors, bool span) GetSelectedMonitors()
    {
        var selected = new List<MonitorTarget>();
        foreach (int idx in _monitorMap.CheckedIndices)
            if (idx >= 0 && idx < _monitors.Count) selected.Add(_monitors[idx]);

        if (selected.Count == 0 && _monitors.Count > 0)
            selected.Add(_monitors[0]);

        // 작업영역은 배치 시점에 다시 읽는다. 목록은 시작·디스플레이 변경 때만 갱신되는데,
        // 절전 복귀 직후 작업표시줄이 아직 없을 때 열거되면 작업영역=모니터 전체로 굳어
        // 창 아래가 작업표시줄 뒤로 들어간다(작업표시줄 변화는 DisplaySettingsChanged를 안 낸다).
        var live = MonitorService.Enumerate();
        for (int i = 0; i < selected.Count; i++)
        {
            var now = live.FirstOrDefault(m => string.Equals(m.DeviceName, selected[i].DeviceName, StringComparison.OrdinalIgnoreCase));
            if (now != null) selected[i] = now;
        }

        return (selected, _chkSpan.Checked);
    }

    private void SetAllChecks(bool value)
    {
        foreach (ListViewItem item in _listView.Items) item.Checked = value;
    }

    // ---- 동작 ----
    /// <summary>자동 배치(요구 1): 대상 개수·영역 비율로 방향을 자동 선택해 정렬.</summary>
    private void DoAuto()
    {
        var targets = GetTargetWindows();
        if (targets.Count == 0) { SetStatus("정렬할 터미널이 없습니다."); return; }

        var (monitors, span) = GetSelectedMonitors();
        if (monitors.Count == 0) { SetStatus("모니터를 찾을 수 없습니다."); return; }

        var area = TilingEngine.ComputeTargetArea(monitors, span);
        if (area.Width <= 0 || area.Height <= 0) { SetStatus("유효한 배치 영역이 없습니다."); return; }

        var dir = TilingEngine.AutoDirection(targets.Count, area);
        DoArrange(dir);
        SetStatus($"⚡ 자동 배치: {DirName(dir)} — {targets.Count}개 (영역 {area.Width}x{area.Height}).");
    }

    private void DoArrange(LayoutDirection direction, IReadOnlyList<IntPtr>? explicitTargets = null)
    {
        _currentDirection = direction;
        _suppressWatchUntil = Environment.TickCount + 1200; // 우리 이동이 감시 재배치를 재트리거하지 않게
        var targets = explicitTargets is not null ? new List<IntPtr>(explicitTargets) : GetTargetWindows();
        if (targets.Count == 0) { SetStatus("정렬할 터미널이 없습니다."); return; }

        var (monitors, span) = GetSelectedMonitors();
        if (monitors.Count == 0) { SetStatus("모니터를 찾을 수 없습니다."); return; }

        var area = TilingEngine.ComputeTargetArea(monitors, span);
        if (area.Width <= 0 || area.Height <= 0) { SetStatus("유효한 배치 영역이 없습니다."); return; }

        int gap = 0; // 간격 조절 UI 제거 → 항상 꽉 붙임

        // "⅓ 폭 유지": 창이 1~3개면 각 창을 영역 1/3 폭(전체 높이)으로 오른쪽부터 채운다.
        // 이미 1/3 칸에 놓인 창은 그 칸을 지키고 새 창만 빈 칸으로 — 두 번째 창이 떠도 첫 창은 그대로.
        // 4개 이상은 1/3 폭에 다 들어가지 않으므로 일반 배치로 돌아간다.
        bool third = _singleThird && targets.Count <= TilingEngine.MaxThirdColumns;
        List<IntPtr> placedOrder;
        List<Rectangle> cells;
        int applied;
        if (third)
        {
            var slots = TilingEngine.ThirdColumns(targets.Count, area);
            var current = targets.Select(h => TilingEngine.TryGetVisibleRect(h, out var r) ? r : (Rectangle?)null).ToList();
            var assign = TilingEngine.AssignKeepingPlace(current, slots);
            placedOrder = new List<IntPtr>(); cells = new List<Rectangle>();
            for (int i = 0; i < targets.Count; i++)
                if (assign[i] >= 0) { placedOrder.Add(targets[i]); cells.Add(slots[assign[i]]); }
            applied = TilingEngine.ApplyCells(placedOrder, cells, area, gap, _snapshots);
        }
        else
        {
            placedOrder = targets;
            cells = TilingEngine.ComputeCells(targets.Count, direction, area, gap);
            applied = TilingEngine.ApplyTiling(targets, direction, area, gap, _snapshots);
        }

        // 인접 창 연동: 방금 만든 배치를 그룹으로 등록(경계 드래그 시 옆 창이 따라 붙음)
        if (_linkAdjacent)
            _groupTracker.Track(placedOrder, cells, area, gap);

        SaveConfig(); // 최근 사용 방향/간격/걸쳐배치/모니터 기록
        RefreshList();
        AutoSaveState();
        SetStatus(third
            ? $"⅓ 폭 배치: {applied}/{targets.Count}개, 칸 폭 {cells[0].Width} (오른쪽부터)."
            : $"{DirName(direction)} 정렬: {applied}/{targets.Count}개 배치 (영역 {area.Width}x{area.Height}).");
    }

    /// <summary>
    /// 격자(바둑판) 배치: 영역을 dim×dim 고정 셀(최소 2×2)로 나눠 좌상단부터 배치한다.
    /// 채워서 나누는 정렬과 달리 셀 크기가 고정이라 창 1개도 1/4, 2개도 각 1/4(빈 칸은 비움).
    /// </summary>
    private void DoFixedGrid()
    {
        var targets = GetTargetWindows();
        if (targets.Count == 0) { SetStatus("정렬할 터미널이 없습니다."); return; }

        var (monitors, span) = GetSelectedMonitors();
        if (monitors.Count == 0) { SetStatus("모니터를 찾을 수 없습니다."); return; }
        var area = TilingEngine.ComputeTargetArea(monitors, span);
        if (area.Width <= 0 || area.Height <= 0) { SetStatus("유효한 배치 영역이 없습니다."); return; }

        int dim = TilingEngine.GridDim(targets.Count); // 최소 2×2 바둑판
        var cells = TilingEngine.GridCells(dim, area);

        _suppressWatchUntil = Environment.TickCount + 1200;
        _snapshots.Capture(targets); // '정렬 직전 복원'으로 되돌리기
        int applied = 0;
        for (int i = 0; i < targets.Count; i++)
            if (TilingEngine.MoveWindowVisible(targets[i], cells[i % cells.Count])) applied++;

        RefreshList();
        AutoSaveState();
        SetStatus($"격자(바둑판) {dim}×{dim}: {applied}/{targets.Count}개 (셀 {cells[0].Width}x{cells[0].Height}).");
    }

    private enum BulkKind { Minimize, Show, Restore }

    private void DoBulk(BulkKind kind)
    {
        var targets = GetTargetWindows();
        switch (kind)
        {
            case BulkKind.Minimize:
                SetStatus($"전체 최소화: {BulkController.MinimizeAll(targets)}개");
                break;
            case BulkKind.Show:
                SetStatus($"전체 다시 보이기: {BulkController.ShowAll(targets)}개");
                break;
            case BulkKind.Restore:
                if (!_snapshots.HasSnapshot) { SetStatus("복원할 정렬 기록이 없습니다."); return; }
                SetStatus($"정렬 직전 복원: {BulkController.RestorePrevious(_snapshots)}개");
                break;
        }
        RefreshList();
    }

    // ---- 세션 복구/삭제(요구 6 + 다중 선택·삭제) ----
    private List<ClaudeSession> GetSelectedSessions()
    {
        var list = new List<ClaudeSession>();
        foreach (ListViewItem it in _sessionView.SelectedItems)
            if (it.Tag is ClaudeSession s) list.Add(s);
        return list;
    }

    private void ResumeSelectedSessions()
    {
        var sel = GetSelectedSessions();
        if (sel.Count == 0) { SetStatus("복구할 세션을 선택하세요."); return; }

        // 여러 개면 확인(터미널이 개수만큼 열림)
        if (sel.Count > 3 && MessageBox.Show(this,
                $"{sel.Count}개 세션을 각각 새 터미널로 복구합니다. 계속할까요?",
                "세션 복구", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;

        int ok = 0; string? lastErr = null;
        foreach (var s in sel)
        {
            // 종류별 이어서-복구 명령. Claude는 WT 탭 제목을 "✳ <이름>"으로 고정(세션 배지/rename 없음).
            string cmd = ResumeCmdFor(s);
            string title = KindPrefix(s.Kind) + SessionWindowTitle(s);
            if (ClaudeSessionService.LaunchCommand(s.Cwd, cmd, out string err, title)) ok++; else lastErr = err;
        }

        SetStatus(ok == sel.Count
            ? $"세션 복구 실행: {ok}개"
            : $"세션 복구: {ok}/{sel.Count}개 (실패: {lastErr})");
    }

    /// <summary>
    /// GPT 세션 이어하기 명령을 만든다. 설정값의 {id}를 그 세션의 UUID로 치환하고,
    /// id를 못 구했으면 picker 대신 최근 세션을 잇는 형태로 폴백한다.
    /// </summary>
    private string BuildGptResumeCmd(ClaudeSession s)
    {
        if (!_gptResumeCmd.Contains("{id}", StringComparison.OrdinalIgnoreCase))
            return _gptResumeCmd; // 사용자가 직접 지정한 형태는 그대로 존중

        string id = s.ResumeId;
        return id.Length > 0
            ? _gptResumeCmd.Replace("{id}", id, StringComparison.OrdinalIgnoreCase)
            : GptResumeLast;
    }

    /// <summary>Gemini 이어하기 명령: {id}를 세션 UUID로 치환, 못 구하면 그 폴더의 최근 세션(latest).</summary>
    private string BuildGeminiResumeCmd(ClaudeSession s)
    {
        if (!_geminiResumeCmd.Contains("{id}", StringComparison.OrdinalIgnoreCase))
            return _geminiResumeCmd;
        string id = s.ResumeId;
        return id.Length > 0
            ? _geminiResumeCmd.Replace("{id}", id, StringComparison.OrdinalIgnoreCase)
            : GeminiResumeLast;
    }

    /// <summary>세션 종류별 이어하기 명령.</summary>
    private string ResumeCmdFor(ClaudeSession s) => s.Kind switch
    {
        TerminalKind.Gpt => BuildGptResumeCmd(s),
        TerminalKind.Gemini => BuildGeminiResumeCmd(s),
        _ => "claude -c"
    };

    /// <summary>종류별 새 세션 명령.</summary>
    private string NewCmdFor(TerminalKind k) => k switch
    {
        TerminalKind.Gpt => _gptNewCmd,
        TerminalKind.Gemini => _geminiNewCmd,
        _ => "claude"
    };

    /// <summary>TileCLI가 여는 창의 WT 탭 제목 접두(창 분류 마커와 같음).</summary>
    private static string KindPrefix(TerminalKind k) => k switch
    {
        TerminalKind.Gpt => "codex ",
        TerminalKind.Gemini => "gemini ",
        _ => "✳ "
    };

    private static string KindName(TerminalKind k) => k switch
    {
        TerminalKind.Gpt => "GPT",
        TerminalKind.Gemini => "Gemini",
        _ => "Claude"
    };

    /// <summary>작업 세트·config의 종류 문자열("Gpt"/"Gemini"/그 외=Claude)을 종류로.</summary>
    private static TerminalKind ParseCliKind(string? s) =>
        string.Equals(s, "Gpt", StringComparison.OrdinalIgnoreCase) ? TerminalKind.Gpt
        : string.Equals(s, "Gemini", StringComparison.OrdinalIgnoreCase) ? TerminalKind.Gemini
        : TerminalKind.Claude;

    /// <summary>
    /// 새 프로젝트: 작업 폴더 아래에 새 폴더를 만들고 고른 CLI(Claude/GPT/Gemini)로 새 세션을 띄운다.
    /// 작업 폴더·CLI 선택은 기억해 다음 기본값으로 쓴다. 이미 있는 폴더면 그 폴더에서 시작할지 묻는다.
    /// </summary>
    private void NewProject()
    {
        using var dlg = new NewProjectDialog(_projectsRoot, _newProjectKind);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _projectsRoot = dlg.Root;
        _newProjectKind = dlg.Kind;
        SaveConfig();

        string dir = Path.Combine(dlg.Root, dlg.ProjectName);
        bool existed = Directory.Exists(dir);
        if (existed && MessageBox.Show(this, $"이미 있는 폴더입니다:\n{dir}\n\n이 폴더에서 세션을 시작할까요?",
                "새 프로젝트", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        if (!existed)
        {
            try { Directory.CreateDirectory(dir); }
            catch (IOException e) { SetStatus($"폴더 만들기 실패: {e.Message}"); return; }
            catch (UnauthorizedAccessException e) { SetStatus($"폴더 만들기 실패(권한): {e.Message}"); return; }
        }

        // 제목은 세션 이름(폴더명)과 같게 — 재실행 복원이 제목으로 세션을 찾는다
        string cmd = NewCmdFor(dlg.Kind);
        string title = KindPrefix(dlg.Kind) + dlg.ProjectName.Replace("\"", "");
        SetStatus(ClaudeSessionService.LaunchCommand(dir, cmd, out string err, title)
            ? $"새 프로젝트 {(existed ? "열기" : "만들기")}: {dir} — {KindName(dlg.Kind)} 세션 시작"
            : $"새 프로젝트 세션 시작 실패: {err}");
    }

    private void LaunchNewSelectedSessions()
    {
        var sel = GetSelectedSessions();
        if (sel.Count == 0) { SetStatus("새로 열 세션(폴더)을 선택하세요."); return; }

        if (sel.Count > 3 && MessageBox.Show(this,
                $"{sel.Count}개 폴더에서 각각 새 세션을 엽니다. 계속할까요?",
                "새 세션으로 열기", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;

        int ok = 0; string? lastErr = null;
        foreach (var s in sel)
        {
            // 종류별 새 세션 명령. Claude는 WT 탭 제목을 "✳ <이름>"으로 고정(세션 배지/rename 없음).
            string cmd = NewCmdFor(s.Kind);
            string title = KindPrefix(s.Kind) + SessionWindowTitle(s);
            if (ClaudeSessionService.LaunchCommand(s.Cwd, cmd, out string err, title)) ok++; else lastErr = err;
        }

        SetStatus(ok == sel.Count
            ? $"새 세션 열기: {ok}개"
            : $"새 세션 열기: {ok}/{sel.Count}개 (실패: {lastErr})");
    }

    /// <summary>
    /// 세션 창 타이틀: git origin 저장소 이름 우선, 없으면(깃 미연결) 세션 폴더 이름.
    /// </summary>
    private static string SessionWindowTitle(ClaudeSession s)
    {
        string name = ClaudeSessionService.TryGetRepoName(s.Cwd) ?? s.ProjectName;
        return name.Replace("\"", "").Trim(); // 따옴표 제거(명령 인용 안전)
    }

    /// <summary>선택 세션의 작업 폴더(cwd)를 파일 탐색기로 연다.</summary>
    private void OpenSelectedSessionFolder()
    {
        var sel = GetSelectedSessions();
        if (sel.Count == 0) { SetStatus("폴더를 열 세션을 선택하세요."); return; }

        int ok = 0; string? lastErr = null;
        foreach (var s in sel)
            if (ClaudeSessionService.OpenFolder(s.Cwd, out string err)) ok++; else lastErr = err;

        SetStatus(ok > 0 ? $"탐색기에서 폴더 열기: {ok}개" : $"폴더 열기 실패: {lastErr}");
    }

    /// <summary>앱에서 삭제 = 선택 세션을 목록에서 숨김(설정에 cwd 기록, 파일은 유지).</summary>
    private void HideSelectedSessions()
    {
        var sel = GetSelectedSessions();
        if (sel.Count == 0) { SetStatus("숨길 세션을 선택하세요."); return; }

        int added = 0;
        foreach (var s in sel)
        {
            string key = string.IsNullOrWhiteSpace(s.Cwd) ? s.TranscriptPath : s.Cwd;
            if (string.IsNullOrEmpty(key)) continue;
            if (!_settings.HiddenSessions.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                _settings.HiddenSessions.Add(key);
                added++;
            }
        }
        TrySaveSettings();
        RefreshSessions();
        SetStatus($"앱에서 삭제(숨김): {added}개 — 파일은 보존됨. (settings.json HiddenSessions)");
    }

    /// <summary>
    /// 세션 기록 삭제 = Claude는 ~/.claude/projects/&lt;encoded&gt; 폴더를, GPT는 그 세션 jsonl 하나를 휴지통으로.
    /// </summary>
    private void DeleteSelectedSessionStorage()
    {
        var sel = GetSelectedSessions();
        if (sel.Count == 0) { SetStatus("삭제할 세션을 선택하세요."); return; }

        // 삭제 대상은 종류별로 다르다: Claude=프로젝트 폴더, GPT=세션 파일 하나
        // (codex는 날짜 폴더에 여러 프로젝트 세션이 섞여 있어 폴더를 지우면 남의 세션까지 날아간다)
        var targets = sel
            .Select(s => ClaudeSessionService.DeleteTarget(s))
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (targets.Count == 0) { SetStatus("삭제할 세션 기록을 찾을 수 없습니다."); return; }

        int folderCount = sel.Count(s => s.Kind is not (TerminalKind.Gpt or TerminalKind.Gemini));
        int fileCount = sel.Count(s => s.Kind is TerminalKind.Gpt or TerminalKind.Gemini);
        string what = folderCount > 0 && fileCount > 0
            ? $"Claude 세션 저장폴더 {folderCount}개와 GPT·Gemini 세션 파일 {fileCount}개"
            : folderCount > 0 ? $"Claude 세션 저장폴더 {folderCount}개" : $"GPT·Gemini 세션 파일 {fileCount}개";

        string preview = string.Join("\n", targets.Take(10));
        if (targets.Count > 10) preview += $"\n… 외 {targets.Count - 10}개";

        var res = MessageBox.Show(this,
            $"다음 {what}를 휴지통으로 보냅니다.\n" +
            "(코드/작업 폴더가 아니라 세션 기록만 삭제됩니다. 휴지통에서 복구 가능)\n\n" +
            preview,
            "세션 기록 삭제", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
        if (res != DialogResult.OK) { SetStatus("삭제 취소됨."); return; }

        string? gptDir = string.IsNullOrWhiteSpace(_gptSessionsDir) ? null : _gptSessionsDir;
        int ok = 0; string? lastErr = null;
        foreach (var s in sel)
            if (ClaudeSessionService.DeleteSessionStorage(s, out string err, gptDir)) ok++; else lastErr = err;

        RefreshSessions();
        SetStatus(lastErr is null
            ? $"세션 기록 삭제(휴지통): {ok}개"
            : $"세션 기록 삭제: {ok}/{sel.Count}개 (실패: {lastErr})");
    }

    // ---- 단축키(요구 3/4) ----
    private void RunHotkeyAction(HotkeyAction action)
    {
        // 숨겨진 동안 열리거나 닫힌 창을 반영한 뒤 실행
        RefreshList();
        switch (action)
        {
            case HotkeyAction.Auto: DoAuto(); break;
            case HotkeyAction.Horizontal: DoArrange(LayoutDirection.Horizontal); break;
            case HotkeyAction.Vertical: DoArrange(LayoutDirection.Vertical); break;
            case HotkeyAction.Grid: DoFixedGrid(); break;
        }
    }

    public void OpenHotkeySettings()
    {
        // 캡처 중 기존 단축키가 트리거되지 않도록 잠시 해제
        _hotkeys?.UnregisterAll();

        using var dlg = new HotkeySettingsForm(_settings);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _settings.Hotkeys = dlg.Result;
            TrySaveSettings();
        }
        ReRegisterHotkeys();
    }

    private void ReRegisterHotkeys(bool silentOk = false)
    {
        if (_hotkeys is null) return;
        var conflicts = _hotkeys.ApplyFrom(_settings);
        if (conflicts.Count > 0)
        {
            MessageBox.Show(this,
                "다음 단축키는 등록하지 못했습니다(다른 프로그램과 충돌):\n\n" + string.Join("\n", conflicts),
                "단축키 충돌", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            SetStatus($"단축키 {conflicts.Count}건 충돌 — 등록 실패.");
            return;
        }

        int active = _settings.Hotkeys.Count(kv => kv.Value.Enabled && kv.Value.IsComplete);
        if (!silentOk || active > 0)
            SetStatus(active > 0 ? $"단축키 {active}건 등록됨." : "활성 단축키 없음 — '단축키…'에서 설정.");
    }

    private void TrySaveSettings()
    {
        try { _settingsStore.Save(_settings); }
        catch (Exception ex) { SetStatus($"설정 저장 실패: {ex.Message}"); }
    }

    // ---- config.env: UI 옵션/최근 상태 저장·로드 ----
    /// <summary>현재 UI 상태를 config.env에 기록. 초기 로드/적용 중에는 건너뜀.</summary>
    private void SaveConfig()
    {
        if (!_uiReady || _applyingConfig) return;

        _config.SetBool("MinimizeToTray", _minimizeToTray);
        _config.SetBool("KeepInTaskbar", _keepInTaskbar);
        _config.SetBool("LinkAdjacent", _linkAdjacent);
        _config.SetBool("ClaudeGptOnly", _claudeGptOnly);
        _config.SetBool("ExcludeNonAi", _excludeNonAi);
        _config.SetBool("MinimizeExcluded", _minimizeExcluded);
        _config.SetBool("RestoreOnStart", _restoreOnStart);
        _config.SetString("ProjectsRoot", _projectsRoot);
        _config.SetString("NewProjectKind", _newProjectKind.ToString());
        _config.SetBool("WatchMode", _watchMode);
        _config.SetBool("SingleThird", _singleThird);
        _config.SetBool("SpanMonitors", _chkSpan.Checked);
        _config.SetString("Direction", _currentDirection.ToString());

        // 사용자가 고른 모니터(DeviceName 기준). 지금 연결돼 있지 않아도 목록에 남긴다 —
        // 폴백으로 체크된 주 모니터를 저장해 버리면 원래 선택이 영구히 지워진다.
        _config.SetList("Monitors", _desiredMonitors);

        _config.SetString("Profile", _selectedProfile);
        _config.SetString("Theme", Theme.IsDark ? "Dark" : "Light");
        _config.SetList("GptProcessNames", _gptNames);          // GPT CLI 프로세스명(편집 가능)
        _config.SetList("ClaudeTitleMarkers", _claudeTitleMarkers); // 클로드 창 제목 접두 마커
        _config.SetList("GptTitleMarkers", _gptTitleMarkers);   // GPT 창 제목 접두 마커
        _config.SetString("GptSessionsDir", _gptSessionsDir);   // GPT 세션 폴더(빈값=~/.codex/sessions)
        _config.SetString("GptResumeCmd", _gptResumeCmd);       // GPT 이어서 복구 명령
        _config.SetString("GptNewCmd", _gptNewCmd);             // GPT 새 세션 명령
        _config.SetString("GeminiResumeCmd", _geminiResumeCmd); // Gemini 이어서 복구 명령({id}=세션 UUID)
        _config.SetString("GeminiNewCmd", _geminiNewCmd);       // Gemini 새 세션 명령

        try { _config.Save(); }
        catch (Exception ex) { SetStatus($"config.env 저장 실패: {ex.Message}"); }
    }

    /// <summary>config.env에 저장된 UI 상태를 복원(모니터·프로파일 목록이 채워진 뒤 호출).</summary>
    private void ApplyConfig()
    {
        _applyingConfig = true;
        try
        {
            _minimizeToTray = _config.GetBool("MinimizeToTray", true);
            _keepInTaskbar = _config.GetBool("KeepInTaskbar", true);
            _linkAdjacent = _config.GetBool("LinkAdjacent", true);
            _claudeGptOnly = _config.GetBool("ClaudeGptOnly", false);
            _excludeNonAi = _config.GetBool("ExcludeNonAi", true);
            _minimizeExcluded = _config.GetBool("MinimizeExcluded", true);
            _restoreOnStart = _config.GetBool("RestoreOnStart", true);
            _projectsRoot = _config.GetString("ProjectsRoot") ?? string.Empty;
            _newProjectKind = ParseCliKind(_config.GetString("NewProjectKind"));
            _chkLink.Checked = _linkAdjacent;
            _watchMode = _config.GetBool("WatchMode", false);
            _chkWatch.Checked = _watchMode;
            _watcher.SetEnabled(_watchMode);
            _singleThird = _config.GetBool("SingleThird", false);
            _chkSingleThird.Checked = _singleThird;
            _chkSpan.Checked = _config.GetBool("SpanMonitors", false);

            // 저장된 Grid는 예전 자동 배치가 4개 이상에서 스스로 바꿔 둔 값이다(그리드 버튼·단축키는 방향을 저장하지 않음).
            // 사용자가 고른 방향이 아니므로 기본(가로 분할)으로 되돌린다.
            if (Enum.TryParse<LayoutDirection>(_config.GetString("Direction"), out var dir))
                _currentDirection = dir == LayoutDirection.Grid ? LayoutDirection.Horizontal : dir;

            // 모니터 선택 복원(저장된 의도 기준 — 지금 없는 모니터는 목록에 남겨 둔다)
            _desiredMonitors = _config.GetList("Monitors");
            ApplyMonitorSelection();
            // 걸쳐배치 상태에 맞춰 단일/다중 확정(구 설정이 다중이면 하나로 정리)
            _monitorMap.SingleSelect = !_chkSpan.Checked;

            // 선택 프로파일 복원
            _selectedProfile = _config.GetString("Profile") ?? string.Empty;
        }
        finally { _applyingConfig = false; }
    }

    // ---- 프로파일(옵션 창에서 호출) ----
    /// <summary>현재 배치 상태(방향·모니터·간격·걸쳐배치)를 name으로 저장.</summary>
    public void SaveProfile(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) { SetStatus("프로파일 이름을 입력하세요."); return; }
        name = name.Trim();

        var (monitors, span) = GetSelectedMonitors();
        var profile = new LayoutProfile
        {
            Name = name,
            Direction = _currentDirection,
            MonitorIndices = monitors.Select(m => m.Index).ToList(),
            SpanMonitors = span,
            Gap = 0
        };

        var updated = new List<LayoutProfile>(_profiles);
        int existing = updated.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) updated[existing] = profile;
        else updated.Add(profile);

        try
        {
            _profileStore.Save(updated);
        }
        catch (Exception ex)
        {
            SetStatus($"프로파일 저장 실패: {ex.Message}");
            return;
        }

        _profiles = updated;
        _selectedProfile = name;
        RefreshProfiles();
        SetStatus($"프로파일 저장: '{name}' ({DirName(_currentDirection)}, 모니터 {profile.MonitorIndices.Count}개, 간격 {profile.Gap}).");
    }

    /// <summary>이름으로 프로파일 적용(현재 체크된 창에 배치). 옵션 창에서 호출.</summary>
    public void ApplyProfile(string name)
    {
        var p = _profiles.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (p is null) { SetStatus("프로파일을 찾을 수 없습니다."); return; }

        _chkSpan.Checked = p.SpanMonitors;
        for (int i = 0; i < _monitors.Count; i++)
            _monitorMap.SetChecked(i, p.MonitorIndices.Contains(i));
        CaptureMonitorSelection();

        _selectedProfile = p.Name;
        DoArrange(p.Direction);
        SetStatus($"프로파일 적용: '{p.Name}'.");
    }

    /// <summary>이름으로 프로파일 삭제. 옵션 창에서 호출.</summary>
    public void DeleteProfile(string name)
    {
        var updated = new List<LayoutProfile>(_profiles);
        updated.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        try
        {
            _profileStore.Save(updated);
        }
        catch (Exception ex)
        {
            SetStatus($"프로파일 삭제 실패: {ex.Message}");
            return;
        }

        _profiles = updated;
        if (string.Equals(_selectedProfile, name, StringComparison.OrdinalIgnoreCase)) _selectedProfile = "";
        RefreshProfiles();
        SetStatus($"프로파일 삭제: '{name}'.");
    }

    // ==== 작업 세트(창 배치 저장/복원) ====
    /// <summary>작업 세트 목록을 콤보에 재적재(선택 유지).</summary>
    private void RefreshWorkSets(string? select = null)
    {
        _cboWorkSets.Items.Clear();
        foreach (var w in _workSets) _cboWorkSets.Items.Add(w.Name);
        if (!string.IsNullOrEmpty(select) && _cboWorkSets.Items.Contains(select)) _cboWorkSets.SelectedItem = select;
        else if (_cboWorkSets.Items.Count > 0) _cboWorkSets.SelectedIndex = 0;
    }

    /// <summary>이름을 입력받아 현재 창 배치를 작업 세트로 저장(선택된 이름이 있으면 덮어쓰기 기본값).</summary>
    private void SaveWorkSetPrompt()
    {
        string def = _cboWorkSets.SelectedItem as string ?? $"작업세트 {_workSets.Count + 1}";
        string? name = InputDialog.Show(this, "작업 세트 저장", "작업 세트 이름:", def);
        if (string.IsNullOrWhiteSpace(name)) return;
        SaveWorkSet(name.Trim());
    }

    /// <summary>현재 열린 터미널들의 위치/크기를 name으로 저장.</summary>
    private void SaveWorkSet(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) { SetStatus("작업 세트 이름을 입력하세요."); return; }
        RefreshList(); // 최신 상태 기준

        var ws = CaptureWorkSet(name);
        if (ws.Windows.Count == 0) { SetStatus("저장할 터미널 창이 없습니다."); return; }
        int linked = ws.Windows.Count(x => !string.IsNullOrEmpty(x.Cwd));

        var updated = new List<WorkSet>(_workSets);
        int ex = updated.FindIndex(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
        if (ex >= 0) updated[ex] = ws; else updated.Add(ws);
        try { _workSetStore.Save(updated); }
        catch (Exception e) { SetStatus($"작업 세트 저장 실패: {e.Message}"); return; }

        _workSets = updated;
        RefreshWorkSets(name);
        SetStatus($"작업 세트 저장: '{name}' (창 {ws.Windows.Count}개, 세션 연결 {linked}개 — 닫혀도 복원 가능).");
    }

    /// <summary>
    /// 지금 목록의 터미널 창(목록 순서)을 위치·모니터와 함께 작업 세트로 만든다. Claude/GPT 창은 최근 세션과 연결해
    /// 창이 닫혀도 다시 띄울 수 있게 한다. 연결은 ① 창 제목 본문 = 세션 이름(TileCLI가 연 창은 "✳ 이름"/"codex 이름")
    /// 정확 일치를 먼저, ② 남은 창은 같은 종류의 최근 세션 순으로 근사(WT 단일 프로세스라 창↔세션 정확 매칭 불가).
    /// 최소화된 창은 위치가 없으므로 넣지 않는다.
    /// </summary>
    private WorkSet CaptureWorkSet(string name) =>
        BuildWorkSet(name, SnapshotWindows(), _settings.HiddenSessions.ToList());

    /// <summary>창 한 개의 저장용 스냅샷(UI 스레드에서 떠 두고, 세션 연결은 백그라운드에서).</summary>
    private sealed record WindowShot(IntPtr Handle, string Title, TerminalKind Kind, string KindLabel, Rectangle Rect, string Monitor);

    /// <summary>목록 순서대로 보이는 창의 위치·모니터를 뜬다. 최소화된 창은 위치가 없으므로 뺀다.</summary>
    private List<WindowShot> SnapshotWindows()
    {
        var shots = new List<WindowShot>();
        foreach (var t in _terminals)
        {
            if (!TilingEngine.TryGetVisibleRect(t.Handle, out var r) || NativeMethods.IsIconic(t.Handle)) continue;
            int cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
            string mon = _monitors.FirstOrDefault(m => m.Bounds.Contains(cx, cy))?.DeviceName ?? "";
            shots.Add(new WindowShot(t.Handle, t.Title, t.Kind, t.KindLabel, r, mon));
        }
        return shots;
    }

    /// <summary>
    /// 스냅샷 + 최근 세션 연결로 작업 세트를 만든다. 세션 폴더 스캔(수백 ms)이 있어 자동 저장은 백그라운드에서 부른다.
    /// UI 상태를 건드리지 않으므로 어느 스레드에서 불러도 된다.
    /// </summary>
    private static WorkSet BuildWorkSet(string name, List<WindowShot> shots, List<string> hidden)
    {
        var ai = shots.Where(t => t.Kind is TerminalKind.Claude or TerminalKind.Gpt or TerminalKind.Gemini).ToList();
        List<ClaudeSession> recent;
        try { recent = ai.Count == 0 ? new List<ClaudeSession>() : ClaudeSessionService.GetRecent(ai.Count * 2 + 10, hidden); }
        catch (IOException) { recent = new List<ClaudeSession>(); }
        catch (UnauthorizedAccessException) { recent = new List<ClaudeSession>(); }

        var names = new Dictionary<ClaudeSession, string>();
        string NameOf(ClaudeSession x) => names.TryGetValue(x, out var v) ? v : names[x] = SessionWindowTitle(x);

        var links = new Dictionary<IntPtr, ClaudeSession>();
        var used = new HashSet<ClaudeSession>();
        foreach (var t in ai) // ① 제목 = 세션 이름
        {
            string body = TitleBody(t.Title);
            var hit = recent.FirstOrDefault(x => x.Kind == t.Kind && !used.Contains(x)
                && string.Equals(NameOf(x), body, StringComparison.OrdinalIgnoreCase));
            if (hit is null) continue;
            links[t.Handle] = hit; used.Add(hit);
        }
        foreach (var t in ai.Where(t => !links.ContainsKey(t.Handle))) // ② 최근성 근사
        {
            var hit = recent.FirstOrDefault(x => x.Kind == t.Kind && !used.Contains(x));
            if (hit is null) continue;
            links[t.Handle] = hit; used.Add(hit);
        }

        var ws = new WorkSet { Name = name };
        foreach (var t in shots)
        {
            var w = new WorkSetWindow { Title = t.Title, Kind = t.KindLabel, X = t.Rect.X, Y = t.Rect.Y, W = t.Rect.Width, H = t.Rect.Height, Monitor = t.Monitor };
            if (links.TryGetValue(t.Handle, out var sess))   // 닫힌 뒤에도 되살릴 수 있게 세션 저장
            {
                w.Cwd = sess.Cwd;
                w.SessionId = sess.SessionId;
                w.SessionKind = sess.Kind is TerminalKind.Gpt or TerminalKind.Gemini ? sess.Kind.ToString() : "Claude";
            }
            ws.Windows.Add(w);
        }
        return ws;
    }

    /// <summary>창 제목에서 앞의 마커(✳ / codex / gemini / 스피너 문자)를 떼어 본문(세션 이름)만 남긴다.</summary>
    private static string TitleBody(string title)
    {
        string t = title.Trim();
        // Gemini 자체 제목("◇  Ready (폴더)")은 괄호 안 폴더명이 본문
        if (WindowDiscovery.IsGeminiTitle(t) && !t.StartsWith("gemini ", StringComparison.OrdinalIgnoreCase))
            return WindowDiscovery.TitleBody(t);
        int sp = t.IndexOf(' ');
        if (sp <= 0) return t;
        char c = t[0];
        bool marker = c == '✳' || (c >= (char)0x2800 && c <= (char)0x28FF) || (c >= (char)0x25D0 && c <= (char)0x25D3)
            || t.StartsWith("codex ", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("gemini ", StringComparison.OrdinalIgnoreCase);
        return marker ? t[(sp + 1)..].Trim() : t;
    }

    /// <summary>
    /// 마지막 상태 자동 저장: 지금 열린 창·순서·위치·세션을 "(자동) 마지막 상태" 작업 세트로 남긴다.
    /// 다음 실행 때 이 세트를 자동 적용해 닫힌 세션은 다시 띄우고 배치를 되살린다.
    /// 시작 복원이 끝나기 전·복원 진행 중·Windows 종료 중에는 저장하지 않는다(부분 상태로 덮어쓰기 방지).
    /// </summary>
    private void AutoSaveState(bool sync = false)
    {
        if (!_restoreOnStart || !_autoSaveReady || _sessionEnding || _restorePending is not null) return;
        if (_autoSaveBusy && !sync) { _autoSaveAgain = true; return; } // 진행 중이면 끝난 뒤 한 번 더

        var shots = SnapshotWindows();
        var hidden = _settings.HiddenSessions.ToList();
        if (sync) { CommitAutoSave(BuildWorkSet(AutoWorkSetName, shots, hidden)); return; }

        _autoSaveBusy = true;
        Task.Run(() => BuildWorkSet(AutoWorkSetName, shots, hidden)).ContinueWith(t =>
        {
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _autoSaveBusy = false;
                    if (t.Status == TaskStatus.RanToCompletion && !_sessionEnding) CommitAutoSave(t.Result);
                    if (_autoSaveAgain) { _autoSaveAgain = false; AutoSaveState(); }
                }));
            }
            catch (InvalidOperationException) { /* 폼이 이미 닫힘 */ }
        }, TaskScheduler.Default);
    }

    /// <summary>자동 세트를 작업 세트 목록 맨 앞에 반영하고 파일에 쓴다(UI 스레드). 바뀐 게 없으면 쓰지 않는다.</summary>
    private void CommitAutoSave(WorkSet ws)
    {
        string json = System.Text.Json.JsonSerializer.Serialize(ws);
        if (json == _lastAutoJson) return;
        var updated = _workSets.Where(w => !string.Equals(w.Name, AutoWorkSetName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (ws.Windows.Count > 0) updated.Insert(0, ws);
        try { _workSetStore.Save(updated); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        _lastAutoJson = json;
        _workSets = updated;
        RefreshWorkSets(_cboWorkSets.SelectedItem as string);
    }

    /// <summary>시작 복원: 저장된 마지막 상태를 적용(닫힌 세션 재실행 + 배치). 끝나면 자동 저장을 켠다.</summary>
    private void RestoreLastState()
    {
        var ws = _workSets.FirstOrDefault(w => string.Equals(w.Name, AutoWorkSetName, StringComparison.OrdinalIgnoreCase));
        if (!_restoreOnStart || ws is null || ws.Windows.Count == 0) { CompleteStartupRestore(); return; }
        // 앱만 다시 켠 경우 열려 있는 창은 사용자가 둔 자리 그대로 둔다(옮기면 순서가 바뀐 것처럼 보임)
        ApplyWorkSet(AutoWorkSetName, moveOpen: false);
        if (_restorePending is null) CompleteStartupRestore(); // 재실행할 세션이 없었으면 바로 끝
    }

    /// <summary>복원 뒤: 목록 순서를 지금 화면 위치로 다시 세우고(이후 재배치가 복원된 배치를 따르게) 자동 저장 시작.</summary>
    private void CompleteStartupRestore()
    {
        _windowOrder.Clear();
        RefreshList();
        _autoSaveReady = true;
        AutoSaveState();
    }

    /// <summary>
    /// 작업 세트 적용: (1) 열린 창은 제목/순서 매칭으로 저장 위치에 이동, (2) 창이 부족한 세션 슬롯은
    /// claude -c로 재실행한 뒤 새 창이 뜨는 대로 저장 위치에 배치(자동 복원).
    /// </summary>
    /// <param name="moveOpen">false면 이미 열려 있는 창은 옮기지 않고(지금 자리 유지) 닫힌 세션만 저장 자리에 다시 띄운다(시작 복원용).</param>
    public void ApplyWorkSet(string name, bool moveOpen = true)
    {
        var ws = _workSets.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
        if (ws is null || ws.Windows.Count == 0) { SetStatus("적용할 작업 세트가 없습니다."); return; }

        _suppressWatchUntil = Environment.TickCount + 12000; // 재실행+배치 동안 감시 억제
        RefreshList();

        // 배치 결정은 순수 함수(WorkSetPlanner)로 위임(헤드리스 검증 가능)
        var slots = ws.Windows.Select(w => (w.Title, hasSession: !string.IsNullOrWhiteSpace(w.Cwd))).ToList();
        var open = _terminals.Select(t => (id: t.Handle.ToInt64(), t.Title)).ToList();
        // 위치: 제목이 안 맞는 창을 지금 자리에서 가장 가까운 저장 자리로 보내 순서 뒤섞임 방지
        var slotRects = ws.Windows.Select(w => new Rectangle(w.X, w.Y, w.W, w.H)).ToList();
        var openRects = _terminals.Select(t => TilingEngine.TryGetVisibleRect(t.Handle, out var r) && !NativeMethods.IsIconic(t.Handle) ? r : Rectangle.Empty).ToList();
        var (assignIds, relaunch) = WorkSetPlanner.Plan(slots, open, slotRects, openRects);

        // 복원용 스냅샷(배치 직전) → "정렬 직전 복원"으로 되돌릴 수 있음
        var moving = assignIds.Where(id => id != 0).Select(id => new IntPtr(id)).ToList();
        if (moveOpen && moving.Count > 0) _snapshots.Capture(moving);

        int placed = 0;
        for (int i = 0; moveOpen && i < ws.Windows.Count; i++)
        {
            if (assignIds[i] == 0) continue;
            var s = ws.Windows[i];
            if (TilingEngine.MoveWindowVisible(new IntPtr(assignIds[i]), new Rectangle(s.X, s.Y, s.W, s.H))) placed++;
        }

        // 재실행 대상 슬롯(미배정 + 세션 있음)
        var toLaunch = relaunch.Select(i => ws.Windows[i]).ToList();

        if (toLaunch.Count == 0)
        {
            RefreshList();
            SetStatus($"작업 세트 적용: '{ws.Name}' — {placed}/{ws.Windows.Count}개 배치.");
            return;
        }

        BeginRestoreSessions(ws.Name, toLaunch, placed);
    }

    /// <summary>
    /// 닫힌 세션 슬롯들을 "순차"로 재실행/배치한다. 여러 개를 동시에 띄우면 일부 창의
    /// 한글(IME) 입력이 깨지므로: 하나 실행 → 창 출현 → 잠깐 안정화 → 배치 → 다음 실행.
    /// </summary>
    private void BeginRestoreSessions(string name, List<WorkSetWindow> pending, int placedBase)
    {
        _restoreBaseline = _terminals.Select(t => t.Handle.ToInt64()).ToHashSet();
        _restorePending = new List<WorkSetWindow>(pending);
        _restorePlacedBase = placedBase;
        _restoreName = name;
        _restoreAwaitSlot = null;
        _restoreCandidate = 0;
        _restoreDone = 0;
        _restoreMissed = 0;
        _restoreLastErr = null;
        _suppressWatchUntil = Environment.TickCount + 5000;

        SetStatus($"작업 세트 '{name}': 이동 {placedBase}개 + 세션 {pending.Count}개 순차 재실행 중…");
        _restoreTimer ??= CreateRestoreTimer();
        _restoreTimer.Stop();
        _restoreTimer.Start();
    }

    private System.Windows.Forms.Timer CreateRestoreTimer()
    {
        var t = new System.Windows.Forms.Timer { Interval = 500 };
        t.Tick += (_, _) => RestoreTick();
        return t;
    }

    /// <summary>순차 재실행 상태기계: 실행 → 새 창 출현 대기(슬롯당 8초) → 안정화(0.7초) → 배치 → 다음.</summary>
    private void RestoreTick()
    {
        if (_restorePending is null || _restoreBaseline is null) { _restoreTimer?.Stop(); return; }
        _suppressWatchUntil = Environment.TickCount + 3000; // 배치 중 감시 억제 연장

        // 1) 대기 중 슬롯이 없으면 다음 슬롯 실행(순차 — 동시 실행은 IME 초기화가 깨지는 창을 만든다)
        if (_restoreAwaitSlot is null)
        {
            if (_restorePending.Count == 0) { FinishRestore(); return; }
            _restoreAwaitSlot = _restorePending[0];
            _restorePending.RemoveAt(0);
            _restoreCandidate = 0;
            _restoreAwaitStartTick = Environment.TickCount;
            var kind = ParseCliKind(_restoreAwaitSlot.SessionKind);
            var sess = new ClaudeSession { Cwd = _restoreAwaitSlot.Cwd, SessionId = _restoreAwaitSlot.SessionId, Kind = kind };
            string cmd = ResumeCmdFor(sess);
            if (!ClaudeSessionService.LaunchCommand(_restoreAwaitSlot.Cwd, cmd, out string err, KindPrefix(kind) + SessionWindowTitle(sess)))
            {
                _restoreLastErr = err;
                _restoreMissed++;
                _restoreAwaitSlot = null; // 실행 실패 → 다음 슬롯
            }
            return;
        }

        // 2) 새 창 출현 대기(기준선에 없던 창. TakeNewWindows가 baseline에 등록 → 재사용 방지)
        if (_restoreCandidate == 0)
        {
            List<TerminalWindow> found;
            try { found = WindowDiscovery.Discover(_gptNames, _claudeTitleMarkers, _gptTitleMarkers); }
            catch { return; }
            var newIds = WorkSetPlanner.TakeNewWindows(_restoreBaseline, found.Select(t => t.Handle.ToInt64()).ToList(), 1);
            if (newIds.Count > 0)
            {
                _restoreCandidate = newIds[0];
                _restoreCandidateTick = Environment.TickCount;
            }
            else if (Environment.TickCount - _restoreAwaitStartTick > 8000)
            {
                _restoreMissed++;      // 창 미출현(타임아웃) → 다음 슬롯
                _restoreAwaitSlot = null;
            }
            return;
        }

        // 3) 출현 후 잠깐 안정화(IME 초기화 보호) 뒤 배치 → 다음 슬롯으로
        if (Environment.TickCount - _restoreCandidateTick < 700) return;
        var slot = _restoreAwaitSlot;
        TilingEngine.MoveWindowVisible(new IntPtr(_restoreCandidate), new Rectangle(slot.X, slot.Y, slot.W, slot.H));
        _restoreDone++;
        _restoreAwaitSlot = null;
        _restoreCandidate = 0;
    }

    /// <summary>순차 재실행 종료: 상태 정리 + 결과 보고.</summary>
    private void FinishRestore()
    {
        _restoreTimer?.Stop();
        _restorePending = null;
        _restoreBaseline = null;
        _restoreAwaitSlot = null;
        _restoreCandidate = 0;
        _suppressWatchUntil = Environment.TickCount + 1500;
        CompleteStartupRestore(); // 목록 순서 = 복원된 화면 배치, 자동 저장 재개
        string tail = _restoreMissed == 0 ? "" : $" (실패/미출현 {_restoreMissed}개{(_restoreLastErr is null ? "" : $" — {_restoreLastErr}")})";
        SetStatus($"작업 세트 적용 완료: '{_restoreName}' — 이동 {_restorePlacedBase}개 + 재실행 배치 {_restoreDone}개{tail}.");
    }

    /// <summary>작업 세트 삭제.</summary>
    private void DeleteWorkSet(string name)
    {
        var updated = _workSets.Where(w => !string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        try { _workSetStore.Save(updated); }
        catch (Exception e) { SetStatus($"작업 세트 삭제 실패: {e.Message}"); return; }
        _workSets = updated;
        RefreshWorkSets();
        SetStatus($"작업 세트 삭제: '{name}'.");
    }

    // ==== 감시 모드(새 창 자동 배치) ====
    /// <summary>옵션 창/외부용 감시 모드 토글.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool WatchMode
    {
        get => _watchMode;
        set
        {
            _watchMode = value;
            if (_chkWatch is not null) _chkWatch.Checked = value;
            _watcher.SetEnabled(value);
            if (_uiReady) SaveConfig();
        }
    }

    /// <summary>
    /// 감시 폴 틱: 억제 구간이 아니면 가벼운 재탐지로 터미널 집합 변화만 확인하고,
    /// 바뀐 경우에만 UI 갱신 + 전 창 자동 재배치(평상시엔 UI를 건드리지 않아 깜빡임 없음).
    /// </summary>
    private void OnWatcherChanged()
    {
        if (!_watchMode || IsDisposed || !_uiReady) return;
        if (Environment.TickCount < _suppressWatchUntil) return;

        // 시작 직후 일반 콘솔이었다가 CLI로 인식되는 변화도 감지한다.
        List<TerminalWindow> found;
        try { found = WindowDiscovery.Discover(_gptNames, _claudeTitleMarkers, _gptTitleMarkers,
            string.IsNullOrWhiteSpace(_gptSessionsDir) ? null : _gptSessionsDir); }
        catch { return; }

        if (_claudeGptOnly) found = found.Where(t => t.IsAi).ToList();
        if (!WindowWatcher.HasWindowChanges(_terminals, found)) return;

        RefreshList();                               // 집합이 바뀐 경우만 UI 갱신
        var allTargets = _terminals.Select(t => t.Handle).Where(h => !_arrangeExcluded.Contains(h)).ToList();
        if (allTargets.Count == 0) { AutoSaveState(); return; }
        DoArrange(_currentDirection, allTargets);    // 전 창 대상(체크 무시) — 새 창 포함 재배치
        SetStatus($"감시 모드: 창 변화 감지 → 자동 배치({DirName(_currentDirection)}, {allTargets.Count}개).");
    }

    private static string DirName(LayoutDirection d) => d switch
    {
        LayoutDirection.Horizontal => "가로",
        LayoutDirection.Vertical => "세로",
        _ => "그리드"
    };

    private void SetStatus(string msg) => _statusLabel.Text = msg;
}
