using System.Text.Json;

namespace RankingServer;

public enum AddStatus { Added, Duplicate, Conflict, Full, TokenRequired, TokenInvalid, RunNotFinished, ElapsedMismatch }

public sealed record AddResult(AddStatus Status, RunRecord? Record, int? Rank, int TotalRanked);

/// <summary>
/// 기록 저장소 — 요청 ID(멱등 키)로 중복을 막고, 클리어한 기록만 순위 목록에 올린다
/// 모든 접근은 하나의 lock으로 직렬화한다(소규모 서버 전제). StorePath가 있으면 JSON Lines로 한 줄씩 이어 쓴다
/// </summary>
public sealed class RunStore
{
    private static readonly JsonSerializerOptions LineJson = new(JsonSerializerDefaults.Web);

    // 순위: 짧은 시간 → 많은 처치 → 먼저 등록. Sequence가 있어 동률이어도 순위가 유일하다
    private static readonly Comparer<RunRecord> RankOrder = Comparer<RunRecord>.Create((a, b) =>
    {
        int byTime = a.ElapsedSeconds.CompareTo(b.ElapsedSeconds);
        if (byTime != 0) return byTime;
        int byKills = b.KillCount.CompareTo(a.KillCount);
        if (byKills != 0) return byKills;
        return a.Sequence.CompareTo(b.Sequence);
    });

    private readonly object _gate = new();
    private readonly Dictionary<string, RunRecord> _byRequestId = new();
    private readonly List<RunRecord> _ranked = new(); // RankOrder로 정렬 유지
    private readonly RankingOptions _options;
    private readonly TimeProvider _time;
    private readonly RunSessions _sessions;
    private readonly ILogger<RunStore>? _logger;
    private long _nextSequence = 1;

    public RunStore(RankingOptions options, TimeProvider time, RunSessions sessions, ILogger<RunStore>? logger = null)
    {
        _options = options;
        _time = time;
        _sessions = sessions;
        _logger = logger;
        LoadFromDisk();
    }

    public int TotalCount { get { lock (_gate) return _byRequestId.Count; } }

    public AddResult TryAdd(ValidatedRun run)
    {
        lock (_gate)
        {
            if (_byRequestId.TryGetValue(run.RequestId, out RunRecord? existing))
            {
                // 같은 ID로 같은 내용이 다시 오면 재시도로 보고 기존 결과를 돌려준다. 내용이 다르면 ID 재사용 오류
                bool same = existing.PlayerName == run.PlayerName
                    && existing.IsCleared == run.IsCleared
                    && existing.ElapsedSeconds == run.ElapsedSeconds
                    && existing.KillCount == run.KillCount
                    && existing.TotalDeaths == run.TotalDeaths;
                return same
                    ? new AddResult(AddStatus.Duplicate, existing, RankOf(existing), _ranked.Count)
                    : new AddResult(AddStatus.Conflict, existing, null, _ranked.Count);
            }

            // 토큰 검사는 중복 확인 뒤에 한다 — 토큰이 이미 소비된 등록의 재시도도 중복 응답을 받아야 한다
            AddStatus? rejected = CheckToken(run);
            if (rejected is AddStatus status)
                return new AddResult(status, null, null, _ranked.Count);

            if (_byRequestId.Count >= _options.MaxStoredRuns)
                return new AddResult(AddStatus.Full, null, null, _ranked.Count);

            var record = new RunRecord(run.RequestId, run.PlayerName, run.IsCleared, run.ElapsedSeconds,
                run.KillCount, run.TotalDeaths, _time.GetUtcNow(), _nextSequence, Verified: run.RunToken is not null);

            // 디스크 기록을 먼저 한다 — 실패하면 메모리를 바꾸지 않아 "응답은 실패인데 기록은 남는" 상태를 피한다
            AppendToDisk(record);
            _nextSequence++;
            Insert(record);
            // 저장에 성공한 뒤에만 소비한다. 검사부터 여기까지 _gate 안이라 같은 토큰으로 두 건이 등록되지 않는다
            if (run.RunToken is not null) _sessions.Consume(run.RunToken);
            return new AddResult(AddStatus.Added, record, RankOf(record), _ranked.Count);
        }
    }

    /// <summary>상위 n개와 전체 순위 수를 돌려준다</summary>
    public (int TotalRanked, List<RankingEntryDto> Entries) Top(int n)
    {
        lock (_gate)
        {
            var entries = new List<RankingEntryDto>(Math.Min(n, _ranked.Count));
            for (int i = 0; i < _ranked.Count && i < n; i++)
            {
                RunRecord r = _ranked[i];
                entries.Add(new RankingEntryDto(i + 1, r.PlayerName, r.ElapsedSeconds, r.KillCount, r.SubmittedAt, r.Verified));
            }
            return (_ranked.Count, entries);
        }
    }

    private AddStatus? CheckToken(ValidatedRun run)
    {
        if (run.RunToken is null)
            return _options.RequireRunToken ? AddStatus.TokenRequired : null;

        return _sessions.Check(run.RunToken, run.ElapsedSeconds) switch
        {
            TokenCheck.Valid => null,
            TokenCheck.NotFinished => AddStatus.RunNotFinished,
            TokenCheck.ElapsedMismatch => AddStatus.ElapsedMismatch,
            _ => AddStatus.TokenInvalid,
        };
    }

    private void Insert(RunRecord record)
    {
        _byRequestId[record.RequestId] = record;
        if (!record.IsCleared) return;
        int index = _ranked.BinarySearch(record, RankOrder);
        _ranked.Insert(index < 0 ? ~index : index, record);
    }

    private int? RankOf(RunRecord record)
    {
        if (!record.IsCleared) return null;
        int index = _ranked.BinarySearch(record, RankOrder);
        return index >= 0 ? index + 1 : null;
    }

    private void AppendToDisk(RunRecord record)
    {
        if (string.IsNullOrEmpty(_options.StorePath)) return;
        string? dir = Path.GetDirectoryName(Path.GetFullPath(_options.StorePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string line = JsonSerializer.Serialize(record, LineJson) + "\n";
        using var stream = new FileStream(_options.StorePath, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream);
        writer.Write(line);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    /// <summary>시작 시 저장 파일을 읽는다. 깨진 줄(비정상 종료로 잘린 마지막 줄 등)은 건너뛰고 경고만 남긴다</summary>
    private void LoadFromDisk()
    {
        if (string.IsNullOrEmpty(_options.StorePath) || !File.Exists(_options.StorePath)) return;

        int skipped = 0;
        foreach (string line in File.ReadLines(_options.StorePath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                RunRecord? record = JsonSerializer.Deserialize<RunRecord>(line, LineJson);
                if (record is null || string.IsNullOrEmpty(record.RequestId) || _byRequestId.ContainsKey(record.RequestId))
                {
                    skipped++;
                    continue;
                }
                Insert(record);
                _nextSequence = Math.Max(_nextSequence, record.Sequence + 1);
            }
            catch (JsonException)
            {
                skipped++;
            }
        }

        if (skipped > 0) _logger?.LogWarning("저장 파일에서 읽을 수 없는 줄 {Count}개를 건너뛰었습니다: {Path}", skipped, _options.StorePath);
        _logger?.LogInformation("저장된 기록 {Count}개를 불러왔습니다.", _byRequestId.Count);
    }
}
