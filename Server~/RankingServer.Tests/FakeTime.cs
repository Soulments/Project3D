namespace RankingServer.Tests;

/// <summary>손으로 움직이는 시계 — 단조 시계(GetTimestamp)와 벽시계(GetUtcNow)를 따로 움직일 수 있다</summary>
internal sealed class FakeTime : TimeProvider
{
    private long _ticks;
    private long _wallOffsetTicks;

    /// <summary>GetUtcNow 호출 시점에 끼어들기 위한 훅. 저장소 lock 안(토큰 검사와 소비 사이)에서 불린다</summary>
    public Action? OnUtcNow { get; set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public override DateTimeOffset GetUtcNow()
    {
        OnUtcNow?.Invoke();
        return DateTimeOffset.UnixEpoch.AddTicks(Interlocked.Read(ref _ticks) + Interlocked.Read(ref _wallOffsetTicks));
    }

    public void Advance(double seconds) => Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
    public void ShiftWallClock(double seconds) => Interlocked.Add(ref _wallOffsetTicks, TimeSpan.FromSeconds(seconds).Ticks);
}
