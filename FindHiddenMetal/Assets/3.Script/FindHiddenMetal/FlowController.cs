using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

// 숨은 금속 찾기 체험 흐름.
// Idle → Guide → Countdown → Play → Result → Ready(원판 회전 대기) → Idle
//
// - 칸을 8개 모두 고르고 정답 확인을 한 번 누르면 바로 판정하고 결과 화면 + 장치 LED 점등(정답공개).
//   결과 화면은 고른 칸을 고른 순서대로 하나씩 맞음/틀림으로 보여 준다(ResultPanel 순차 공개).
// - 제한 시간이 끝나면 그때까지 고른 칸으로 판정한다(없으면 0개). 두 경우 모두 랭킹에 기록한다.
// - 체험 중 HOME을 누르면 기록 없이 원판을 돌리고 대기 화면으로 간다.
// - 결과 화면을 닫으면 LED 소등 + 원판 90도 회전, 완료 신호를 받은 뒤 다음 체험을 받는다.
// - "체험 시작하기"를 누르면 컨트롤러에 STATE?로 원판 단계를 묻고, 받은 단계(STATE,n)로 이번 체험 정답을 정한다.
//   stateCheckTimeoutSeconds 안에 응답이 없으면 체험을 멈추고 컨트롤러 경고 패널을 띄운다 (경고를 끄면 PC 저장 단계로 진행).
// - 컨트롤러 경고(gameSettingData.controllerWarning, ESC 설정창): "체험 시작하기" 때 포트가 닫혀 있거나 단계 응답이 없을 때,
//   결과 뒤 원판 회전 완료 신호(ROT_DONE)를 받지 못했을 때 "연결이 끊겼습니다/응답이 없습니다" + 재연결·재부팅 안내를 띄운다.
// - 3·2·1 카운트가 끝나고 체험이 시작될 때 컨트롤러에 START를 보낸다.
// - 체험 안내·결과 화면에서 idleTimeoutSeconds(기본 30초) 동안 입력이 없으면 대기 화면으로 간다.
//   결과 화면이면 결과 닫기와 같이 원판을 돌린다. 체험 중에는 무입력이어도 제한 시간까지 진행한다.
// - 관람 통계(MetalStats): 체험 1회가 끝날 때(결과 화면을 나갈 때, 중단·무입력 복귀 때) 월별 CSV에 기록한다.
// - 대기 화면에서 F3: 정답 편집 모드(Edit). 지금 원판 배치를 0단계 정답으로 입력하고 회전 방향을 정한다.
public class FlowController : MonoBehaviour
{
    public enum State { Idle, Guide, Countdown, Play, Result, Ready, Edit }

    [Header("패널")]
    [SerializeField] private IdlePanel idlePanel;
    [SerializeField] private GuidePanel guidePanel;
    [SerializeField] private CountdownPanel countdownPanel;
    [SerializeField] private PlayPanel playPanel;
    [SerializeField] private ResultPanel resultPanel;
    [SerializeField] private ReadyPanel readyPanel;
    [SerializeField] private EditPanel editPanel;
    [Tooltip("컨트롤러 이상 경고 (모든 화면 위). 비워두면 로그만 남김")]
    [SerializeField] private WarningPanel warningPanel;

    [Header("연출")]
    [Tooltip("시간이 끝난 뒤 결과 화면까지 기다리는 시간(초). 정답 확인을 누르면 바로 넘어간다")]
    [SerializeField] private float finishHoldSeconds = 2f;

    [Header("개발자용")]
    [Tooltip("체험 진행 중 정답 위치 표시를 켜고 끄는 키. 켜 둔 상태는 다음 판에도 유지된다.")]
    [SerializeField] private KeyCode debugAnswerKey = KeyCode.F2;
    [Tooltip("대기 화면에서 정답 편집 모드를 여는 키. 편집 중에 누르면 저장하지 않고 나간다.")]
    [SerializeField] private KeyCode editKey = KeyCode.F3;

    public State Current { get; private set; } = State.Idle;

    private readonly GridJudge judge = new GridJudge();
    private RankingStore ranking;
    private float lastInputTime;
    private bool finishing;
    private bool showDebugAnswers;
    // 체험 전 단계 확인(STATE?)을 보낸 시각. 보내지 않았으면 -1.
    private float stageCheckTime = -1f;
    // 진행 화면에서 단계 응답을 기다리는 중 (타이머·입력 시작 전)
    private bool waitingStage;
    private Coroutine playRoutine;

    private static GameDynamicData Config => JsonManager.instance.gameDynamicData;
    private static MetalDeviceLink Device => MetalDeviceLink.Link;
    private static MetalStats Stats => MetalStats.Instance;
    private static bool WarningEnabled => JsonManager.instance.gameSettingData.controllerWarning;

    private const string TitleDisconnected = "컨트롤러 연결이 끊겼습니다";
    private const string TitleNoResponse = "컨트롤러 응답이 없습니다";

    private void Start()
    {
        ranking = new RankingStore(Config.rankingKeepDays);

        if (idlePanel != null) idlePanel.OnStart += StartExperience;
        if (guidePanel != null) guidePanel.OnConfirm += () =>
        {
            if (Current != State.Guide) return;
            if (Stats != null) Stats.GuideConfirmed();
            GoTo(State.Countdown);
        };
        if (countdownPanel != null) countdownPanel.OnDone += () => { if (Current == State.Countdown) GoTo(State.Play); };
        if (playPanel != null) playPanel.OnSubmit += Submit;
        if (playPanel != null) playPanel.OnHome += AbortPlay;
        if (playPanel != null) playPanel.OnCellTapAt += (tap, pos) => { if (Stats != null) Stats.CellTapped(tap, pos); };
        if (resultPanel != null) resultPanel.OnClose += CloseResult;
        if (editPanel != null)
        {
            editPanel.OnRotateRequest += RotateForEdit;
            editPanel.OnSave += SaveEdit;
            editPanel.OnCancel += ExitEdit;
        }
        HotkeyHelp.Register(debugAnswerKey, "체험 중 정답 위치 표시 켜기/끄기 (개발자용)");
        HotkeyHelp.Register(editKey, "대기 화면에서 정답 편집 모드 열기 (편집 중에 누르면 저장하지 않고 나가기)");
        if (GameTimer.Instance != null) GameTimer.Instance.OnTimeOver += OnTimeOver;
        if (Device != null)
        {
            Device.OnRotationDone += OnRotationDone;
            Device.OnStateReceived += OnStateReceived;
            Device.OnRotationFailed += OnRotationFailed;
        }
        else Debug.LogWarning("MetalDeviceLink 없음 - 원판 회전 없이 진행");

        Screen.sleepTimeout = SleepTimeout.NeverSleep;
        if (warningPanel != null) warningPanel.Hide();
        GoTo(State.Idle);
    }

    private void OnDestroy()
    {
        if (GameTimer.Instance != null) GameTimer.Instance.OnTimeOver -= OnTimeOver;
        if (Device != null)
        {
            Device.OnRotationDone -= OnRotationDone;
            Device.OnStateReceived -= OnStateReceived;
            Device.OnRotationFailed -= OnRotationFailed;
        }
    }

    private void Update()
    {
        // 종료 중 JsonManager가 먼저 파괴되는 경우
        if (JsonManager.instance == null) return;

        if (Input.anyKeyDown || Input.touchCount > 0)
            lastInputTime = Time.unscaledTime;

        if (Input.GetKeyDown(debugAnswerKey))
        {
            showDebugAnswers = !showDebugAnswers;
            Debug.Log($"[개발자] 정답 위치 표시 {(showDebugAnswers ? "켬" : "끔")}");
            ApplyDebugAnswers();
        }

        if (Input.GetKeyDown(editKey)) ToggleEdit();

        if (Current == State.Play && !finishing && !waitingStage && GameTimer.Instance != null)
        {
            var timer = GameTimer.Instance;
            if (playPanel != null) playPanel.SetTime(timer.CurrentTime, timer.TimeLimit);
        }

        CheckStageResponse();
        CheckIdleTimeout();
    }

    public void GoTo(State next)
    {
        Current = next;
        lastInputTime = Time.unscaledTime;

        SetPanel(idlePanel, next == State.Idle);
        SetPanel(guidePanel, next == State.Guide);
        SetPanel(countdownPanel, next == State.Countdown);
        SetPanel(playPanel, next == State.Play);
        SetPanel(resultPanel, next == State.Result);
        SetPanel(readyPanel, next == State.Ready);
        SetPanel(editPanel, next == State.Edit);

        switch (next)
        {
            case State.Idle:
                stageCheckTime = -1f;
                Resources.UnloadUnusedAssets();
                break;
            case State.Countdown:
                if (countdownPanel != null && Config.countdownSeconds > 0) countdownPanel.Begin(Config.countdownSeconds);
                else GoTo(State.Play);
                break;
            case State.Play:
                BeginPlay();
                break;
            case State.Edit:
                BeginEdit();
                break;
        }
    }

    private void StartExperience()
    {
        if (Current != State.Idle) return;
        if (Stats != null) Stats.BeginSession();
        if (WarningEnabled && (Device == null || !Device.IsDeviceOpen))
        {
            if (Stats != null) Stats.Aborted("controllerError", "Idle");
            ShowControllerWarning(TitleDisconnected, "체험을 시작할 때 컨트롤러 포트가 열려 있지 않습니다.");
            return;
        }
        RequestStageCheck();
        GoTo(State.Guide);
    }

    // "체험 시작하기"를 누를 때 컨트롤러에 현재 단계를 묻는다. 응답(STATE,n)은 안내·카운트다운 동안 받아 둔다.
    private void RequestStageCheck()
    {
        stageCheckTime = -1f;
        if (Device == null || !Device.IsDeviceOpen || Config.stateCheckTimeoutSeconds <= 0f) return;
        stageCheckTime = Time.unscaledTime;
        Device.RequestState();
    }

    private void BeginPlay()
    {
        finishing = false;
        if (playPanel != null) playPanel.SetInteractable(false);
        if (playRoutine != null) StopCoroutine(playRoutine);
        playRoutine = StartCoroutine(BeginPlayRoutine());
    }

    // 정답은 컨트롤러가 알려 준 단계로 정한다. 안내·카운트다운 동안 응답이 없었으면 남은 시간만큼 더 기다리고,
    // 그래도 없으면 PC 저장값으로 진행한다 (체험이 멈추지 않게).
    private IEnumerator BeginPlayRoutine()
    {
        if (Device != null && Device.IsDeviceOpen && Config.stateCheckTimeoutSeconds > 0f)
        {
            if (stageCheckTime < 0f) RequestStageCheck(); // 카운트다운 없이 바로 시작된 경우 등
            waitingStage = true;
            while (Current == State.Play && Device.LastStateTime < stageCheckTime
                   && Time.unscaledTime - stageCheckTime < Config.stateCheckTimeoutSeconds)
                yield return null;
            waitingStage = false;
            if (Current != State.Play) { playRoutine = null; yield break; }

            if (Device.LastStateTime < stageCheckTime)
            {
                if (WarningEnabled)
                {
                    playRoutine = null;
                    AbortNoStageResponse();
                    yield break;
                }
                Device.Note($"[단계 확인] 응답 없음({Config.stateCheckTimeoutSeconds}s) - PC 저장값 {Device.RotationIndex}단계로 진행", true);
            }
        }
        stageCheckTime = -1f;
        playRoutine = null;
        StartPlay();
    }

    // 체험 안내·카운트다운 중에 단계 응답 시간이 지나면 바로 멈춘다 (경고가 켜져 있을 때).
    // 진행 화면에 들어간 뒤의 대기는 BeginPlayRoutine이 처리한다.
    private void CheckStageResponse()
    {
        if (Current != State.Guide && Current != State.Countdown) return;
        if (stageCheckTime < 0f || Device == null || !WarningEnabled) return;
        if (Device.LastStateTime >= stageCheckTime) return;
        if (Time.unscaledTime - stageCheckTime < Config.stateCheckTimeoutSeconds) return;
        AbortNoStageResponse();
    }

    // 단계 확인에 응답이 없음: 정답을 믿을 수 없고 START도 전달되지 않으므로 체험을 시작하지 않는다.
    private void AbortNoStageResponse()
    {
        float timeout = Config.stateCheckTimeoutSeconds;
        Device.Note($"[단계 확인] 응답 없음({timeout}s) - 체험을 멈추고 경고 표시", true);
        if (Stats != null) Stats.Aborted("controllerError", Current.ToString());
        GoTo(State.Idle);
        ShowControllerWarning(TitleNoResponse, $"원판 단계 확인(STATE?)에 {timeout:0.#}초 동안 응답이 없습니다.");
    }

    // 결과 뒤(또는 정답 편집 중) 원판 회전에서 컨트롤러와 통신하지 못함. 흐름은 회전된 것으로 보고 계속 간다.
    private void OnRotationFailed(bool portOpen)
    {
        if (!WarningEnabled) return;
        if (portOpen)
            ShowControllerWarning(TitleNoResponse,
                $"원판 회전 완료 신호(ROT_DONE)를 {Mathf.Max(1f, Config.rotateTimeoutSeconds):0.#}초 동안 받지 못했습니다.");
        else
            ShowControllerWarning(TitleDisconnected, "원판을 돌릴 때 컨트롤러 포트가 열려 있지 않습니다.");
    }

    private void ShowControllerWarning(string title, string detail)
    {
        string message = $"[컨트롤러 경고] {title} - {detail}";
        if (Device != null) Device.Note(message, true);
        else Debug.LogWarning(message);
        if (warningPanel != null) warningPanel.Set(title, detail);
    }

    private void StartPlay()
    {
        if (Device != null) Device.SendStart();
        int rotation = Device != null ? Device.RotationIndex : 0;
        var targets = TargetLayout.GetTargets(Config.baseTargets, Config.gridSize, rotation, Config.rotateClockwise);
        judge.Begin(targets);
        Debug.Log($"체험 시작 - 원판 {rotation}단계, 목표 {judge.TotalCount}개");

        // 목표 개수(8개)를 모두 골라야 정답 확인을 누를 수 있다.
        if (playPanel != null) playPanel.Begin(Config.gridSize, judge.TotalCount);
        if (playPanel != null) playPanel.SetInteractable(true);
        if (playPanel != null) playPanel.SetTime(0f, Config.timeLimitSeconds);
        ApplyDebugAnswers();

        if (GameTimer.Instance != null) GameTimer.Instance.SetTimeLimit(Config.timeLimitSeconds);
        if (GameManager.Instance != null) GameManager.Instance.StartGame();
        if (Stats != null) Stats.PlayStarted(Config.timeLimitSeconds);
    }

    // 정답 확인은 한 번뿐: 고른 칸을 한꺼번에 판정하고 바로 결과 화면으로 간다.
    private void Submit(List<GridPos> positions)
    {
        if (Current != State.Play || finishing || positions == null || positions.Count == 0) return;
        StartCoroutine(Finish(positions, false));
    }

    // 시간이 끝나면 그때까지 고른 칸으로 판정한다.
    private void OnTimeOver()
    {
        if (Current != State.Play || finishing) return;
        var positions = playPanel != null ? playPanel.GetSelection() : new List<GridPos>();
        StartCoroutine(Finish(positions, true));
    }

    private void JudgeAll(List<GridPos> positions)
    {
        var log = new StringBuilder();
        foreach (var p in positions)
            log.Append($"{TargetLayout.ToLabel(p.x, p.y)}:{judge.Judge(p.x, p.y)} ");
        Debug.Log($"정답 확인 {positions.Count}칸 - 정답 {judge.FoundCount}/{judge.TotalCount}, 오답 {judge.WrongCount} → {log}");
    }

    private IEnumerator Finish(List<GridPos> positions, bool timeOver)
    {
        finishing = true;
        float seconds = GameTimer.Instance != null ? GameTimer.Instance.CurrentTime : 0f;
        if (timeOver && GameTimer.Instance != null) seconds = GameTimer.Instance.TimeLimit;
        JudgeAll(positions);
        if (GameManager.Instance != null) GameManager.Instance.EndGame();

        // 정답공개: 장치 LED (화면은 결과 격자에서 보여 준다)
        if (playPanel != null) playPanel.SetInteractable(false);
        if (Device != null) Device.LedOn();

        var data = new ResultData
        {
            success = judge.IsAllFound,
            seconds = seconds,
            foundCount = judge.FoundCount,
            totalCount = judge.TotalCount,
            wrongCount = judge.WrongCount,
            gridSize = Config.gridSize,
        };
        foreach (var p in judge.Targets)
            (judge.IsFound(p.x, p.y) ? data.found : data.missed).Add(p);
        data.wrong.AddRange(judge.WrongPositions);
        // 결과 화면에서 고른 순서대로 하나씩 보여 준다 (같은 칸은 한 번만)
        var seen = new HashSet<int>();
        foreach (var p in positions)
            if (seen.Add(p.y * Config.gridSize + p.x))
                data.picks.Add(new ResultPick { pos = p, correct = judge.IsFound(p.x, p.y) });

        data.mine = ranking.Add(seconds, judge.FoundCount, judge.TotalCount, judge.WrongCount);
        data.rank = ranking.GetRank(data.mine);
        data.top = ranking.GetTop(Config.rankingShowCount);

        if (Stats != null) Stats.Finished(data, timeOver, positions.Count);

        if (timeOver) yield return new WaitForSecondsRealtime(finishHoldSeconds);

        if (resultPanel != null) resultPanel.Set(data);
        GoTo(State.Result);
        if (Stats != null) Stats.ResultShown();
    }

    private void CloseResult()
    {
        if (Current != State.Result) return;
        if (Stats != null) Stats.ResultClosed("home");
        ResetDevice();
    }

    // LED 소등 + 원판 회전. 회전이 끝나면 OnRotationDone에서 대기 화면으로 간다.
    private void ResetDevice()
    {
        GoTo(State.Ready);
        if (Device != null) Device.LedOff();

        if (Device != null) Device.Rotate();
        else OnRotationDone(0);
    }

    private void OnRotationDone(int index)
    {
        if (Current == State.Edit)
        {
            Debug.Log($"[정답 편집] 원판 회전 완료 - {index}단계");
            if (editPanel != null) editPanel.RotationDone(index);
            return;
        }
        if (Current != State.Ready) return;
        Debug.Log($"원판 회전 완료 - {index}단계");
        GoTo(State.Idle);
    }

    // 관람객이 떠난 경우: 마지막 입력 후 idleTimeoutSeconds가 지나면 대기 화면으로.
    // 대기 화면, 정답 편집(운영자), 원판 회전 대기(끝나면 알아서 대기 화면), 카운트다운(입력 없이 지나가는 화면),
    // 체험 중(제한 시간이 끝나면 알아서 결과 화면)은 제외.
    private void CheckIdleTimeout()
    {
        if (Config.idleTimeoutSeconds <= 0f || Time.unscaledTime - lastInputTime < Config.idleTimeoutSeconds) return;

        switch (Current)
        {
            case State.Guide:
                Debug.Log("무입력 - 체험 안내에서 대기 화면으로");
                if (Stats != null) Stats.Aborted("idle", "Guide");
                GoTo(State.Idle);
                break;
            case State.Result:
                Debug.Log("무입력 - 결과 화면 닫기");
                if (Stats != null) Stats.ResultClosed("idle");
                ResetDevice();
                break;
        }
    }

    // 체험 중 HOME을 누른 경우: 기록 없이 원판만 돌려 다음 체험을 준비한다.
    private void AbortPlay()
    {
        if (Current != State.Play || finishing) return;
        Debug.Log("체험 중단 - 랭킹 기록 없이 대기 화면으로");
        if (Stats != null) Stats.Aborted("home", "Play");
        if (GameManager.Instance != null) GameManager.Instance.EndGame();
        ResetDevice();
    }

    #region 정답 편집 모드

    private void ToggleEdit()
    {
        if (Current == State.Idle) GoTo(State.Edit);
        else if (Current == State.Edit) ExitEdit();
        else Debug.Log("[정답 편집] 대기 화면에서만 열 수 있습니다.");
    }

    // 장치 LED를 켜서 실제 금속 위치를 보며 입력할 수 있게 한다.
    // 저장된 단계로 먼저 열고, 컨트롤러에 지금 단계를 물어 응답(STATE,n)이 오면 그 단계로 맞춘다.
    private void BeginEdit()
    {
        int stage = Device != null ? Device.RotationIndex : 0;
        Debug.Log($"[정답 편집] 시작 - 원판 {stage}단계 정답 입력 (컨트롤러에 단계 확인 요청)");
        if (editPanel != null) editPanel.Begin(Config.gridSize, Config.baseTargets, Config.baseTargets.Count, Config.rotateClockwise, stage);
        if (Device != null)
        {
            Device.LedOn();
            Device.RequestState();
        }
    }

    private void OnStateReceived(int index)
    {
        if (Current != State.Edit || editPanel == null) return;
        Debug.Log($"[정답 편집] 컨트롤러 응답 - 원판 {index}단계");
        editPanel.StateReceived(index);
    }

    private void RotateForEdit()
    {
        if (Current != State.Edit) return;
        if (Device != null) Device.Rotate();
        else if (editPanel != null) editPanel.RotationDone(0);
    }

    // targets: 입력한 단계에서 0단계로 되돌린 정답. 원판 단계는 컨트롤러 기준 그대로 둔다.
    private void SaveEdit(List<GridPos> targets, bool clockwise)
    {
        if (Current != State.Edit || targets == null || targets.Count == 0) return;

        Config.baseTargets = targets;
        Config.rotateClockwise = clockwise;
        JsonManager.instance.SaveGameDynamicData();

        var labels = new StringBuilder();
        foreach (var p in targets) labels.Append(TargetLayout.ToLabel(p.x, p.y)).Append(' ');
        Debug.Log($"[정답 편집] 저장 - 0단계 정답: {labels}/ {(clockwise ? "시계" : "반시계")} 방향 / 현재 원판 {(Device != null ? Device.RotationIndex : 0)}단계");
        ExitEdit();
    }

    private void ExitEdit()
    {
        if (Current != State.Edit || (editPanel != null && editPanel.IsRotating)) return;
        if (Device != null) Device.LedOff();
        GoTo(State.Idle);
    }

    #endregion

    // 개발자용 정답 위치 표시 (진행 화면에서만)
    private void ApplyDebugAnswers()
    {
        if (playPanel == null || Current != State.Play) return;
        playPanel.ShowDebugTargets(judge.Targets, showDebugAnswers);

        if (!showDebugAnswers) return;
        var labels = new StringBuilder();
        foreach (var p in judge.Targets) labels.Append(TargetLayout.ToLabel(p.x, p.y)).Append(' ');
        Debug.Log($"[개발자] 정답 위치: {labels}");
    }

    private static void SetPanel(PanelBase panel, bool on)
    {
        if (panel == null) return;
        if (on) panel.Show();
        else panel.Hide();
    }
}
