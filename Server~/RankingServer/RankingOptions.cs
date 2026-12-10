namespace RankingServer;

/// <summary>검증 한계와 저장 설정 — appsettings.json의 "Ranking" 섹션에 대응</summary>
public sealed class RankingOptions
{
    /// <summary>클리어 시간 하한(초). 이보다 빠른 클리어는 비정상으로 보고 거부</summary>
    public double MinClearSeconds { get; set; } = 5;

    /// <summary>경과 시간 상한(초). 클리어 여부와 무관하게 이보다 긴 값은 거부</summary>
    public double MaxElapsedSeconds { get; set; } = 3600;

    public int MaxKillCount { get; set; } = 1000;
    public int MaxTotalDeaths { get; set; } = 1000;
    public int MaxPlayerNameLength { get; set; } = 16;

    /// <summary>POST /runs 본문 크기 상한(바이트)</summary>
    public int MaxBodyBytes { get; set; } = 2048;

    /// <summary>저장할 수 있는 최대 기록 수. 인증이 없으므로 메모리 무한 증가를 막는 안전장치</summary>
    public int MaxStoredRuns { get; set; } = 10_000;

    public int DefaultTop { get; set; } = 10;
    public int MaxTop { get; set; } = 100;

    /// <summary>JSON Lines 저장 파일 경로. null이면 메모리에만 저장(재시작 시 소실)</summary>
    public string? StorePath { get; set; }
}
