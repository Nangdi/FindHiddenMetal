using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

// 숨은 금속 찾기 관람 통계 (게임 진행 → 기록 연결). 파일 쓰기는 StatsRecorder.
// FlowController가 단계마다 부르고, 체험 1회가 끝날 때 요약 1줄로 기록한다 (체험 중에는 메모리에만 모음).
// 동작 1건씩 남기는 이벤트 파일은 만들지 않는다. 칸 선택 등 상호작용은 요약 줄의 횟수 열로 남긴다.
// 각 열의 뜻은 아래 열 정의에서 Stats/README.txt로 만든다 (앱을 켤 때마다 덮어씀).
public class MetalStats : MonoBehaviour
{
    public const string SessionsKind = "sessions";
    private const string ReadmeName = "README.txt";

    #region 열 정의 (README와 CSV 헤더가 같은 곳을 본다)

    private struct Column
    {
        public readonly string name;
        public readonly string meaning;
        public Column(string name, string meaning) { this.name = name; this.meaning = meaning; }
    }

    private static readonly Column[] SessionColumns =
    {
        new Column("session", "체험 번호 = 시작 시각 (yyyyMMdd-HHmmss). 같은 초에 다시 시작하면 뒤에 -2, -3…"),
        new Column("date", "'체험 시작하기'를 누른 날짜 (yyyy-MM-dd)"),
        new Column("startTime", "'체험 시작하기'를 누른 시각 (HH:mm:ss)"),
        new Column("endTime", "기록한 시각 (HH:mm:ss). 결과 화면까지 갔으면 결과 화면을 나간 시각"),
        new Column("endType", "끝난 방식: success(8개 모두 찾음) / submit(정답 확인, 일부만 맞춤) / timeout(시간 초과) / " +
                              "home(체험 중 HOME) / idle(체험 안내에서 무입력 복귀) / controllerError(컨트롤러 경고로 중단) / quit(앱 종료)"),
        new Column("guideSeconds", "체험 안내 화면에 머문 시간(초)"),
        new Column("playSeconds", "탐색(격자 선택) 시간(초). 탐색 전에 끝났으면 빈 칸"),
        new Column("timeLimit", "그때 설정된 제한 시간(초)"),
        new Column("remainSeconds", "판정할 때 남은 시간(초). 0에 가까우면 시간이 부족했다는 뜻. 판정 전에 끝났으면 빈 칸"),
        new Column("found", "맞춘 금속 개수. 판정 전에 끝났으면 빈 칸"),
        new Column("total", "숨은 금속 개수"),
        new Column("wrong", "금속이 없는 칸을 고른 개수 (오답)"),
        new Column("picked", "판정할 때 골라 둔 칸 수"),
        new Column("selectCount", "칸을 고른 횟수 (누른 횟수, 다시 고른 것 포함)"),
        new Column("deselectCount", "고른 칸을 다시 눌러 취소한 횟수"),
        new Column("rank", "결과 화면의 순위 (1 = 1위)"),
        new Column("resultSeconds", "결과 화면에 머문 시간(초)"),
        new Column("resultExit", "결과 화면을 나간 방식: home(HOME 버튼) / idle(무입력 복귀) / quit(앱 종료). 결과 화면 전에 끝났으면 빈 칸"),
        new Column("fullCount", "고를 수 있는 칸 수를 다 채운 뒤 다른 칸을 눌러 무시된 횟수"),
    };

    public static readonly string[] SessionHeader = SessionColumns.Select(c => c.name).ToArray();

    #endregion

    public static MetalStats Instance { get; private set; }

    private bool active;          // 체험이 진행 중 (아직 기록하지 않음)
    private string session;
    private string lastSessionBase;
    private int sameSecondCount;
    private DateTime startTime;
    private float startClock, guideEndClock = -1f, playStartClock = -1f, resultStartClock = -1f;
    private string endType = "";
    private float playSeconds = -1f, timeLimit, remainSeconds = -1f;
    private int found = -1, total = -1, wrong = -1, picked = -1, rank = -1;
    private int selectCount, deselectCount, fullCount;

    private void Awake()
    {
        Instance = this;
    }

    private void Start()
    {
        WriteReadme();
        Debug.Log($"[Stats] 관람 통계 폴더: {StatsRecorder.Folder}");
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // 앱을 끌 때 끝나지 않은 체험도 남긴다
    private void OnApplicationQuit()
    {
        if (!active) return;
        if (resultStartClock >= 0f) ResultClosed("quit");
        else Aborted("quit", "-");
    }

    // "체험 시작하기"
    public void BeginSession()
    {
        if (active) Aborted("quit", "-"); // 앞 체험이 정리되지 않은 경우 (정상 흐름에서는 없음)
        active = true;
        startTime = DateTime.Now;
        // 체험 번호 = 시작 시각. 같은 초에 다시 시작하면(컨트롤러 오류 직후 등) 뒤에 -2, -3…
        string id = startTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        sameSecondCount = id == lastSessionBase ? sameSecondCount + 1 : 1;
        lastSessionBase = id;
        session = sameSecondCount > 1 ? $"{id}-{sameSecondCount}" : id;
        startClock = Time.unscaledTime;
        guideEndClock = playStartClock = resultStartClock = -1f;
        endType = "";
        playSeconds = remainSeconds = -1f;
        timeLimit = 0f;
        found = total = wrong = picked = rank = -1;
        selectCount = deselectCount = fullCount = 0;
    }

    public void GuideConfirmed()
    {
        if (!active || guideEndClock >= 0f) return;
        guideEndClock = Time.unscaledTime;
    }

    public void PlayStarted(float limit)
    {
        if (!active) return;
        playStartClock = Time.unscaledTime;
        timeLimit = limit;
    }

    public void CellTapped(PlayPanel.CellTap tap, GridPos pos)
    {
        if (!active) return;
        switch (tap)
        {
            case PlayPanel.CellTap.Select: selectCount++; break;
            case PlayPanel.CellTap.Deselect: deselectCount++; break;
            default: fullCount++; break;
        }
    }

    // 판정이 끝났을 때 (정답 확인 또는 시간 초과). 결과 화면을 나갈 때 기록한다.
    public void Finished(ResultData data, bool timeOver, int pickedCount)
    {
        if (!active) return;
        endType = data.success ? "success" : timeOver ? "timeout" : "submit";
        playSeconds = data.seconds;
        remainSeconds = timeLimit > 0f ? Mathf.Max(0f, timeLimit - data.seconds) : -1f;
        found = data.foundCount;
        total = data.totalCount;
        wrong = data.wrongCount;
        picked = pickedCount;
        rank = data.rank;
    }

    public void ResultShown()
    {
        if (active) resultStartClock = Time.unscaledTime;
    }

    // 결과 화면을 나감: exit = home / idle / quit
    public void ResultClosed(string exit)
    {
        if (!active) return;
        float resultSeconds = resultStartClock >= 0f ? Time.unscaledTime - resultStartClock : -1f;
        Write(resultSeconds, exit);
    }

    // 결과 화면 전에 끝남: type = home / idle / controllerError / quit. screen은 호출 쪽 구분용(기록하지 않음)
    public void Aborted(string type, string screen)
    {
        if (!active) return;
        endType = type;
        if (playStartClock >= 0f && playSeconds < 0f) playSeconds = Time.unscaledTime - playStartClock;
        Write(-1f, "");
    }

    private void Write(float resultSeconds, string resultExit)
    {
        active = false;
        float guideSeconds = (guideEndClock >= 0f ? guideEndClock : Time.unscaledTime) - startClock;
        var row = new[]
        {
            session,
            startTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            startTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            endType,
            Num(guideSeconds),
            Num(playSeconds),
            timeLimit > 0f ? Num(timeLimit) : "",
            Num(remainSeconds),
            Int(found), Int(total), Int(wrong), Int(picked),
            Int(selectCount), Int(deselectCount),
            Int(rank),
            Num(resultSeconds),
            resultExit,
            Int(fullCount),
        };
        StatsRecorder.Append(SessionsKind, SessionHeader, row);
        Debug.Log($"[Stats] 체험 기록 {session} - {endType}{(resultExit != "" ? $", 결과 {resultExit}" : "")}, 선택 {selectCount}/취소 {deselectCount}/무시 {fullCount}");
    }

    // 값이 없으면(음수) 빈 칸
    private static string Num(float v) => v < 0f ? "" : v.ToString("0.0", CultureInfo.InvariantCulture);
    private static string Int(int v) => v < 0 ? "" : v.ToString(CultureInfo.InvariantCulture);

    #region 설명 파일

    // Stats/README.txt (UTF-8 BOM). 앱을 켤 때마다 현재 열 정의로 덮어쓴다. 실패해도 로그만 남긴다.
    private static void WriteReadme()
    {
        try
        {
            Directory.CreateDirectory(StatsRecorder.Folder);
            File.WriteAllText(Path.Combine(StatsRecorder.Folder, ReadmeName), BuildReadme(), new UTF8Encoding(true));
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[Stats] {ReadmeName} 쓰기 실패: {ex.Message}");
        }
    }

    private static string BuildReadme()
    {
        var sb = new StringBuilder();
        sb.AppendLine("「숨은 금속 찾기」 관람 통계");
        sb.AppendLine("이 파일은 앱을 켤 때마다 다시 만들어집니다 (고쳐도 덮어써짐).");
        sb.AppendLine();
        sb.AppendLine("■ 공통");
        sb.AppendLine("- 파일 이름: YYYY-MM_<종류>.csv. 기록하는 순간의 달 기준으로 한 달마다 새 파일이 생깁니다.");
        sb.AppendLine("- 엑셀에서 바로 열 수 있습니다 (UTF-8 BOM). 첫 줄은 열 이름입니다. 값이 없는 칸은 비어 있습니다.");
        sb.AppendLine("- 설정창(ESC)·정답 편집(F3)·통계 화면 같은 운영자 조작은 기록하지 않습니다.");
        sb.AppendLine("- 통계 화면: 화면 좌측 상단을 2초 안에 5번 터치하면 최근 7일 요약이 열립니다.");
        sb.AppendLine();
        sb.AppendLine($"■ YYYY-MM_{SessionsKind}.csv");
        sb.AppendLine("'체험 시작하기'를 누른 체험 1회당 1줄. 체험이 끝날 때 기록합니다.");
        sb.AppendLine("결과 화면까지 간 체험(success·submit·timeout)은 결과 화면을 나갈 때, 그 전에 끝난 체험은 끝난 순간 기록합니다.");
        sb.AppendLine("앱이 꺼질 때 끝나지 않은 체험이 있으면 quit으로 기록합니다.");
        foreach (Column c in SessionColumns)
            sb.AppendLine($"  - {c.name}: {c.meaning}");
        return sb.ToString();
    }

    #endregion
}
