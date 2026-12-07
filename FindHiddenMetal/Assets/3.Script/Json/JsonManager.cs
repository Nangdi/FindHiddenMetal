using System;
using System.Collections.Generic;

// 숨은 금속 찾기 설정. 읽기·저장·기본값 복사는 Exhibit Kit(ExhibitConfig)이 한다.
// 공통 값(무입력 복귀, 소리, 창 맨 위, 커서)은 부모 클래스(ExhibitSettingData / ExhibitDynamicData)에 있다.
public class JsonManager : ExhibitConfig<GameSettingData, GameDynamicData>
{
    public static JsonManager instance => Instance as JsonManager;
}

// gameSettingData.json - 설정창(SettingsPanelUI)에 토글로 나오는 bool 값.
// public bool 필드를 추가하면 설정창에서 토글로 다룰 수 있다.
[Serializable]
public class GameSettingData : ExhibitSettingData
{
    // 컨트롤러 이상 경고 패널 사용 여부. 체험 시작 때 포트가 닫혀 있거나 단계 확인(STATE?)에 응답이 없을 때,
    // 결과 뒤 원판 회전 완료(ROT_DONE)를 받지 못했을 때 경고를 띄운다. 장치 없이 개발할 때만 끈다. ESC 설정창 토글.
    public bool controllerWarning = true;
}

// 격자 좌표. x = 열(0 = 왼쪽, A열), y = 행(0 = 위쪽, 1행).
[Serializable]
public class GridPos
{
    public int x;
    public int y;

    public GridPos() { }
    public GridPos(int x, int y) { this.x = x; this.y = y; }
}

// Setting.json - 숨은 금속 찾기 운영값. 파일을 직접 열어 고친다. 정답 배치와 회전 방향은 정답 편집 모드(F3)에서도 바꾼다.
// idleTimeoutSeconds(체험 안내·결과 화면에 적용, 체험 중에는 적용 안 함)와 소리 값은 부모 클래스에 있다.
[Serializable]
public class GameDynamicData : ExhibitDynamicData
{
    // 격자 한 변의 칸 수 (12 → 12x12). 바꾸면 Static_Play/Static_Result.png의 격자 그림도 바꿔야 한다.
    public int gridSize = 12;
    // 제한 시간(초). 0 이하이면 무제한.
    public float timeLimitSeconds = 120f;
    // 체험 방법 → 체험 시작 사이 카운트다운(초). 0 이하이면 바로 시작.
    public int countdownSeconds = 3;
    // 원판 회전 완료 신호(ROT_DONE)를 기다리는 최대 시간(초). 넘으면 회전된 것으로 보고 진행.
    public float rotateTimeoutSeconds = 15f;
    // 체험 시작 전 컨트롤러에 현재 단계(STATE?)를 묻고 응답(STATE,n)을 기다리는 최대 시간(초).
    // "체험 시작하기"를 누를 때 묻고, 안내·카운트다운 동안 받은 단계로 정답을 정한다.
    // 넘으면 컨트롤러 경고(controllerWarning)가 켜져 있으면 체험을 멈추고 경고, 꺼져 있으면 PC 저장값을 쓴다.
    // 0이면 묻지 않고 저장값을 쓴다. ESC 설정창에서도 바꾼다.
    public float stateCheckTimeoutSeconds = 2f;
    // 원판 회전 방향 (위에서 봤을 때 시계 방향이면 true)
    public bool rotateClockwise = true;
    // 랭킹 보관 기간(일). 지난 기록은 삭제한다.
    public int rankingKeepDays = 3;
    // 랭킹 표시 인원 (미정, 임시값)
    public int rankingShowCount = 5;
    // 결과 화면에서 고른 칸을 하나씩 맞음/틀림으로 보여 주는 간격(초). 0이면 한꺼번에 보여 준다. ESC 설정창에서도 바꾼다.
    public float revealStepSeconds = 0.6f;
    // 회전 0단계일 때 탐지목표물 8개의 격자 좌표. 정답 편집 모드(F3)에서 실제 원판을 보고 입력한다.
    public List<GridPos> baseTargets = new List<GridPos>
    {
        new GridPos(2, 2), new GridPos(5, 1), new GridPos(8, 2), new GridPos(10, 5),
        new GridPos(7, 6), new GridPos(2, 8), new GridPos(5, 10), new GridPos(9, 9),
    };
}
