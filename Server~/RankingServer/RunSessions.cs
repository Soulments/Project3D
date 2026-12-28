using System.Security.Cryptography;

namespace RankingServer;

public enum TokenCheck { Valid, Unknown, NotFinished, ElapsedMismatch }

/// <summary>
/// 대기 중인 판 — 시작·종료 시각을 서버의 단조 시계(TimeProvider.GetTimestamp)로 재고, 등록 때 클라이언트 시간과 비교한다
/// 메모리에만 두므로 서버를 재시작하면 모두 사라진다
/// 검사(Check)와 소비(Consume)의 원자성은 호출하는 RunStore의 lock이 보장한다
/// </summary>
public sealed class RunSessions
{
    private const int TokenBytes = 16;

    private sealed class Session
    {
        public required long StartedAt { get; init; }
        public long? FinishedAt { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _pending = new();
    private readonly RankingOptions _options;
    private readonly TimeProvider _time;

    public RunSessions(RankingOptions options, TimeProvider time)
    {
        _options = options;
        _time = time;
    }

    /// <summary>새 판을 시작하고 토큰을 돌려준다. 대기 중인 판이 한도에 차 있으면 null</summary>
    public string? Start()
    {
        lock (_gate)
        {
            // 만료된 판은 자리가 필요할 때 정리한다 — 그 전에도 대기 수는 한도를 넘지 않는다
            if (_pending.Count >= _options.MaxPendingRuns) RemoveExpired();
            if (_pending.Count >= _options.MaxPendingRuns) return null;

            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(TokenBytes)).ToLowerInvariant();
            _pending.Add(token, new Session { StartedAt = _time.GetTimestamp() });
            return token;
        }
    }

    /// <summary>끝 시각을 기록한다. 두 번째 호출부터는 처음 값을 유지한다. 없거나 만료된 토큰이면 false</summary>
    public bool Finish(string token)
    {
        lock (_gate)
        {
            if (!TryGetAlive(token, out Session? session)) return false;
            session.FinishedAt ??= _time.GetTimestamp();
            return true;
        }
    }

    /// <summary>토큰을 소비하지 않고 검사한다 — 거절된 요청은 값을 고쳐 다시 보낼 수 있다</summary>
    public TokenCheck Check(string token, double claimedSeconds)
    {
        lock (_gate)
        {
            if (!TryGetAlive(token, out Session? session)) return TokenCheck.Unknown;
            if (session.FinishedAt is not long finishedAt) return TokenCheck.NotFinished;

            double measured = _time.GetElapsedTime(session.StartedAt, finishedAt).TotalSeconds;
            return Math.Abs(claimedSeconds - measured) <= _options.ElapsedToleranceSeconds
                ? TokenCheck.Valid
                : TokenCheck.ElapsedMismatch;
        }
    }

    public void Consume(string token)
    {
        lock (_gate) _pending.Remove(token);
    }

    private bool TryGetAlive(string token, out Session session)
    {
        if (!_pending.TryGetValue(token, out session!)) return false;
        if (!IsExpired(session)) return true;
        _pending.Remove(token);
        return false;
    }

    private bool IsExpired(Session session)
        => _time.GetElapsedTime(session.StartedAt).TotalSeconds >= _options.PendingRunTtlSeconds;

    private void RemoveExpired()
    {
        foreach (string token in _pending.Where(p => IsExpired(p.Value)).Select(p => p.Key).ToList())
            _pending.Remove(token);
    }
}
