using System;

/// <summary>랭킹 클라이언트 설정 — 시도당 타임아웃과 지수 백오프 재시도</summary>
public sealed class RankingClientOptions
{
    /// <summary>서버 주소(끝의 '/' 유무 무관). 실기기에서는 localhost가 기기 자신을 가리키므로 PC의 IP로 바꿔야 한다</summary>
    public string BaseUrl { get; set; } = "http://localhost:5080";

    /// <summary>한 번의 시도가 기다리는 최대 시간. 재시도를 포함한 최악의 총 대기는 MaxAttempts × Timeout + 백오프 합</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>총 시도 횟수 (최초 1회 + 재시도). 1이면 재시도하지 않는다</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>첫 재시도 전 대기 시간. 이후 2배씩 늘어난다 (BaseDelay, 2×, 4× …)</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>백오프 대기 상한</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>대기 시간에 ±비율만큼 무작위 편차를 준다(0~1). 여러 클라이언트가 같은 순간에 재시도해 서버에 몰리는 것을 흩는다</summary>
    public double JitterRatio { get; set; } = 0.2;
}
