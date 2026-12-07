using System;
using System.Collections.Generic;
using UnityEngine;

// 숨은 금속 찾기 관람 통계 화면의 숫자 (화면은 Exhibit Kit 의 StatsPanel, 기록은 MetalStats).
//  체험 수         : "체험 시작하기"를 누른 횟수
//  결과까지 간 체험: success·submit·timeout (성공률·평균 맞춘 개수·평균 탐색 시간·시간 초과 비율의 기준)
//  중도 이탈       : home·idle (체험 수 기준)
//  날짜별 막대 값  : "12회 · 성공 25%"
//  항목별 막대     : 끝난 방식 6종류
public class MetalStatsReport : MonoBehaviour, IStatsReportBuilder
{
    private static readonly (string key, string label)[] EndTypes =
    {
        ("success", "모두 찾음"),
        ("submit", "정답 확인 (일부 맞춤)"),
        ("timeout", "시간 초과"),
        ("home", "체험 중 HOME"),
        ("idle", "안내에서 떠남"),
        ("controllerError", "컨트롤러 오류"),
    };

    public string SessionsKind => MetalStats.SessionsKind;

    public void Build(StatsReport report, IReadOnlyList<Dictionary<string, string>> rows, IReadOnlyList<int> dayIndex, DateTime from, int days)
    {
        var perDay = new int[days];
        var donePerDay = new int[days];
        var successPerDay = new int[days];
        var endCounts = new int[EndTypes.Length];
        int done = 0, success = 0, timeout = 0, drop = 0, foundSum = 0, totalSum = 0;
        float playSum = 0f;

        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            int day = dayIndex[r];
            string end = StatsMath.Get(row, "endType");
            perDay[day]++;
            for (int i = 0; i < EndTypes.Length; i++)
                if (EndTypes[i].key == end) endCounts[i]++;

            if (end == "home" || end == "idle") drop++;
            if (end != "success" && end != "submit" && end != "timeout") continue;

            done++;
            donePerDay[day]++;
            if (end == "success") { success++; successPerDay[day]++; }
            if (end == "timeout") timeout++;
            foundSum += StatsMath.Int(row, "found");
            totalSum += StatsMath.Int(row, "total");
            playSum += StatsMath.Float(row, "playSeconds");
        }

        int sessions = rows.Count;
        report.AddTile("체험 수", $"{sessions}회");
        report.AddTile("성공률 (8개 모두)", done > 0 ? $"{StatsMath.Percent(success, done)}%" : "-");
        report.AddTile("평균 맞춘 개수", done > 0 ? $"{(float)foundSum / done:0.0} / {(float)totalSum / done:0}" : "-");
        report.AddTile("평균 탐색 시간", done > 0 ? $"{playSum / done:0}초" : "-");
        report.AddTile("시간 초과 비율", done > 0 ? $"{StatsMath.Percent(timeout, done)}%" : "-");
        report.AddTile("중도 이탈 (HOME·떠남)", sessions > 0 ? $"{StatsMath.Percent(drop, sessions)}%" : "-");

        for (int i = 0; i < days; i++)
            if (donePerDay[i] > 0)
                report.SetDayValue(i, $"{perDay[i]}회 · 성공 {StatsMath.Percent(successPerDay[i], donePerDay[i])}%");

        report.categoryHeader = "끝난 방식";
        for (int i = 0; i < EndTypes.Length; i++)
        {
            float ratio = sessions > 0 ? (float)endCounts[i] / sessions : 0f;
            report.AddCategory(EndTypes[i].label, ratio, $"{endCounts[i]}회 ({StatsMath.Percent(endCounts[i], sessions)}%)");
        }
    }
}
