namespace RankingServer;

/// <summary>POST /runs 요청 본문 — 누락을 구분하려고 값 필드는 모두 nullable</summary>
public sealed class SubmitRunRequest
{
    public string? RequestId { get; set; }
    public string? PlayerName { get; set; }
    public bool? IsCleared { get; set; }
    public double? ElapsedSeconds { get; set; }
    public int? KillCount { get; set; }
    public int? TotalDeaths { get; set; }
    public string? RunToken { get; set; }
}

/// <summary>검증을 통과해 정규화된 한 판의 기록</summary>
public sealed record RunRecord(
    string RequestId,
    string PlayerName,
    bool IsCleared,
    double ElapsedSeconds,
    int KillCount,
    int TotalDeaths,
    DateTimeOffset SubmittedAt,
    long Sequence,
    bool Verified = false);

public sealed record SubmitRunResponse(string RequestId, int? Rank, int TotalRanked, bool Duplicate);

public sealed record RankingEntryDto(int Rank, string PlayerName, double ElapsedSeconds, int KillCount, DateTimeOffset SubmittedAt, bool Verified);

public sealed record RunTokenResponse(string RunToken);

public sealed record RankingListResponse(int TotalRanked, IReadOnlyList<RankingEntryDto> Entries);

public sealed record ErrorResponse(string Error, string Message, IReadOnlyDictionary<string, string>? Fields = null);
