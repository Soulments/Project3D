using System;
using System.Collections.Generic;

/// <summary>
/// 서버에 등록할 한 판의 기록 — RunResult를 직접 참조하지 않는 전송용 값 객체 (UnityEngine/게임 타입 비의존)
/// RequestId는 생성 시 한 번 정해지고 재시도마다 그대로 쓰인다 — 서버가 이 값으로 중복 등록을 막는다
/// </summary>
public sealed class RunSubmission
{
    public string RequestId { get; }
    public string PlayerName { get; }
    public bool IsCleared { get; }
    public float ElapsedSeconds { get; }
    public int KillCount { get; }
    public int TotalDeaths { get; }

    /// <summary>서버가 발급한 판 토큰. 없으면 null이고, 서버는 그 기록을 미검증으로 저장한다</summary>
    public string RunToken { get; }

    public RunSubmission(string requestId, string playerName, bool isCleared, float elapsedSeconds, int killCount, int totalDeaths,
        string runToken = null)
    {
        RequestId = requestId ?? throw new ArgumentNullException(nameof(requestId));
        PlayerName = playerName ?? throw new ArgumentNullException(nameof(playerName));
        IsCleared = isCleared;
        ElapsedSeconds = elapsedSeconds;
        KillCount = killCount;
        TotalDeaths = totalDeaths;
        RunToken = runToken;
    }

    /// <summary>새 요청 ID(GUID)를 발급해 만든다. 같은 기록을 다시 보낼 때는 새로 만들지 말고 이 객체를 재사용한다</summary>
    public static RunSubmission Create(string playerName, bool isCleared, float elapsedSeconds, int killCount, int totalDeaths,
        string runToken = null)
        => new RunSubmission(Guid.NewGuid().ToString("N"), playerName, isCleared, elapsedSeconds, killCount, totalDeaths, runToken);
}

/// <summary>등록 결과 — 서버가 돌려준 순위 정보</summary>
public sealed class SubmitReceipt
{
    public string RequestId { get; }

    /// <summary>순위(1부터). 클리어하지 못한 기록은 순위에 오르지 않아 null</summary>
    public int? Rank { get; }

    public int TotalRanked { get; }

    /// <summary>이미 등록된 요청의 재시도라 서버가 기존 결과를 돌려준 경우 true</summary>
    public bool IsDuplicate { get; }

    public SubmitReceipt(string requestId, int? rank, int totalRanked, bool isDuplicate)
    {
        RequestId = requestId;
        Rank = rank;
        TotalRanked = totalRanked;
        IsDuplicate = isDuplicate;
    }
}

public sealed class RankingEntry
{
    public int Rank { get; }
    public string PlayerName { get; }
    public float ElapsedSeconds { get; }
    public int KillCount { get; }

    public RankingEntry(int rank, string playerName, float elapsedSeconds, int killCount)
    {
        Rank = rank;
        PlayerName = playerName;
        ElapsedSeconds = elapsedSeconds;
        KillCount = killCount;
    }
}

public sealed class RankingList
{
    public IReadOnlyList<RankingEntry> Entries { get; }

    /// <summary>순위에 오른 전체 기록 수 (Entries는 그중 상위 일부)</summary>
    public int TotalRanked { get; }

    public RankingList(IReadOnlyList<RankingEntry> entries, int totalRanked)
    {
        Entries = entries;
        TotalRanked = totalRanked;
    }
}
