using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// 랭킹 서버 클라이언트 코어 — 타임아웃, 지수 백오프 재시도, 실패 분류를 맡는다
/// UnityEngine에 의존하지 않으며 전송(IHttpTransport)과 지연(IAsyncDelay)을 주입받아 가짜로 테스트할 수 있다
///
/// 재시도 규칙
///   재시도: 네트워크 실패(Offline), 시도당 타임아웃(Timeout), HTTP 408/429/500/502/503/504
///   재시도 안 함: 그 외 4xx(Rejected), 2xx인데 본문을 해석할 수 없음(InvalidResponse), 예상 못한 예외, 취소
///   등록(POST)을 재시도해도 안전한 이유: 모든 시도가 같은 RequestId를 보내고 서버가 이 값으로 중복을 막는다
/// </summary>
public sealed class RankingClient : IRankingClient
{
    private readonly IHttpTransport _transport;
    private readonly IAsyncDelay _delay;
    private readonly RankingClientOptions _options;
    private readonly Func<double> _random;
    private readonly string _baseUrl;

    /// <param name="random">0~1 난수 공급자 — 백오프 편차용. 생략하면 System.Random, 테스트에서는 고정 값을 넣는다</param>
    public RankingClient(IHttpTransport transport, IAsyncDelay delay, RankingClientOptions options = null, Func<double> random = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _delay = delay ?? throw new ArgumentNullException(nameof(delay));
        _options = options ?? new RankingClientOptions();
        _random = random ?? new System.Random().NextDouble;
        _baseUrl = _options.BaseUrl.TrimEnd('/');
    }

    public Task<RankingResult<SubmitReceipt>> SubmitRunAsync(RunSubmission submission, CancellationToken cancellationToken = default)
    {
        if (submission == null) throw new ArgumentNullException(nameof(submission));

        // 전송할 수 없는 값(NaN/Infinity는 JSON으로 표현 불가)은 네트워크를 타지 않고 바로 거절한다
        if (float.IsNaN(submission.ElapsedSeconds) || float.IsInfinity(submission.ElapsedSeconds))
            return Task.FromResult(RankingResult<SubmitReceipt>.Fail(RankingFailure.Rejected, "ElapsedSeconds가 유한한 숫자가 아닙니다.", 0));

        var request = new HttpRequest("POST", _baseUrl + "/runs", BuildSubmitBody(submission));
        return SendWithRetryAsync(request, ParseReceipt, cancellationToken);
    }

    public Task<RankingResult<string>> StartRunAsync(CancellationToken cancellationToken = default)
        => SendWithRetryAsync(new HttpRequest("POST", _baseUrl + "/runs/start"), ParseRunToken, cancellationToken);

    public Task<RankingResult<string>> FinishRunAsync(string runToken, CancellationToken cancellationToken = default)
    {
        if (runToken == null) throw new ArgumentNullException(nameof(runToken));
        if (runToken.Length == 0)
            return Task.FromResult(RankingResult<string>.Fail(RankingFailure.Rejected, "runToken이 비어 있습니다.", 0));

        var request = new HttpRequest("POST", _baseUrl + "/runs/" + Uri.EscapeDataString(runToken) + "/finish");
        return SendWithRetryAsync(request, ParseRunToken, cancellationToken);
    }

    public Task<RankingResult<RankingList>> GetTopAsync(int top, CancellationToken cancellationToken = default)
    {
        if (top < 1)
            return Task.FromResult(RankingResult<RankingList>.Fail(RankingFailure.Rejected, "top은 1 이상이어야 합니다.", 0));

        var request = new HttpRequest("GET", _baseUrl + "/rankings?top=" + top.ToString(CultureInfo.InvariantCulture));
        return SendWithRetryAsync(request, ParseRankingList, cancellationToken);
    }

    // ── 재시도 루프 ────────────────────────────────────

    private async Task<RankingResult<T>> SendWithRetryAsync<T>(HttpRequest request, Func<string, T> parse, CancellationToken ct)
    {
        int maxAttempts = Math.Max(1, _options.MaxAttempts);
        int attempts = 0;

        while (true)
        {
            if (ct.IsCancellationRequested)
                return RankingResult<T>.Fail(RankingFailure.Canceled, "취소되었습니다.", attempts);

            attempts++;
            Attempt attempt = await AttemptOnceAsync(request, ct);

            if (attempt.Response != null)
            {
                HttpResponse response = attempt.Response;
                if (response.StatusCode >= 200 && response.StatusCode < 300)
                {
                    try
                    {
                        return RankingResult<T>.Success(parse(response.Body), attempts, response.StatusCode);
                    }
                    catch (Exception ex) // 파서는 순수 함수라 어떤 예외든 "해석 불가"로 묶어 호출자에게 예외가 새지 않게 한다
                    {
                        return RankingResult<T>.Fail(RankingFailure.InvalidResponse, "응답 본문을 해석할 수 없습니다: " + ex.Message, attempts, response.StatusCode);
                    }
                }

                attempt = ClassifyErrorResponse(response);
            }

            if (!attempt.Retryable || attempts >= maxAttempts)
                return RankingResult<T>.Fail(attempt.Failure, attempt.Message, attempts, attempt.StatusCode, attempt.ErrorCode);

            try
            {
                await _delay.DelayAsync(ComputeBackoff(attempts), ct);
            }
            catch (OperationCanceledException)
            {
                return RankingResult<T>.Fail(RankingFailure.Canceled, "재시도 대기 중 취소되었습니다.", attempts);
            }
        }
    }

    /// <summary>
    /// 한 번의 시도 — 전송과 타임아웃 타이머를 경쟁시킨다
    /// 타이머가 먼저 끝나면 연결된 취소 토큰으로 진행 중인 요청을 중단시키고 Timeout으로 분류한다
    /// </summary>
    private async Task<Attempt> AttemptOnceAsync(HttpRequest request, CancellationToken ct)
    {
        using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            Task<HttpResponse> send;
            try
            {
                send = _transport.SendAsync(request, linked.Token);
            }
            catch (Exception ex)
            {
                return FromException(ex, ct);
            }

            Task timer = _delay.DelayAsync(_options.Timeout, linked.Token);
            Task winner = await Task.WhenAny(send, timer);

            if (winner == send)
            {
                linked.Cancel(); // 남은 타이머 정리
                _ = ObserveAsync(timer);
                try
                {
                    return Attempt.FromResponse(await send);
                }
                catch (Exception ex)
                {
                    return FromException(ex, ct);
                }
            }

            // 타이머가 먼저 끝남 — 호출자 취소이거나 타임아웃. 어느 쪽이든 진행 중인 요청은 중단시킨다
            linked.Cancel();
            _ = ObserveAsync(send);

            if (ct.IsCancellationRequested)
                return Attempt.Failed(RankingFailure.Canceled, "취소되었습니다.", retryable: false);
            if (timer.IsFaulted)
                return Attempt.Failed(RankingFailure.Unexpected, "타임아웃 타이머 오류: " + timer.Exception.GetBaseException().Message, retryable: false);
            return Attempt.Failed(RankingFailure.Timeout, $"{_options.Timeout.TotalSeconds:0.#}초 안에 응답이 없습니다.", retryable: true);
        }
    }

    private static Attempt FromException(Exception ex, CancellationToken ct)
    {
        if (ex is OperationCanceledException)
        {
            // 호출자가 취소했다면 Canceled, 아니라면 전송 계층이 스스로 중단한 것(예: HttpClient 자체 타임아웃)이라 Timeout으로 본다
            return ct.IsCancellationRequested
                ? Attempt.Failed(RankingFailure.Canceled, "취소되었습니다.", retryable: false)
                : Attempt.Failed(RankingFailure.Timeout, "전송 계층이 요청을 중단했습니다.", retryable: true);
        }
        if (ex is HttpTransportException)
            return Attempt.Failed(RankingFailure.Offline, "서버에 연결하지 못했습니다: " + ex.Message, retryable: true);
        return Attempt.Failed(RankingFailure.Unexpected, "예상하지 못한 오류: " + ex.GetType().Name + ": " + ex.Message, retryable: false);
    }

    /// <summary>끝내 observe하지 않은 Task의 예외가 UnobservedTaskException으로 새지 않게 삼킨다</summary>
    private static async Task ObserveAsync(Task task)
    {
        try { await task; }
        catch { /* 이미 결과가 정해진 뒤의 취소/오류는 무시 */ }
    }

    private static Attempt ClassifyErrorResponse(HttpResponse response)
    {
        string code = "";
        string detail = "";
        try
        {
            if (MiniJson.Parse(response.Body) is Dictionary<string, object> obj)
            {
                if (obj.TryGetValue("error", out object e) && e is string es) code = es;
                if (obj.TryGetValue("message", out object m) && m is string ms) detail = ms;
            }
        }
        catch (FormatException) { /* 본문이 JSON이 아니면 상태 코드만 쓴다 */ }

        int status = response.StatusCode;
        string message = $"HTTP {status}" + (code.Length > 0 ? $" {code}" : "") + (detail.Length > 0 ? $": {detail}" : "");

        RankingFailure failure;
        if (status == 408) failure = RankingFailure.Timeout;
        else if (status == 429 || status >= 500) failure = RankingFailure.ServerError;
        else if (status >= 400) failure = RankingFailure.Rejected;
        else failure = RankingFailure.InvalidResponse; // 1xx/3xx — 이 API에서는 나오지 않는 응답

        return new Attempt(null, failure, message, IsRetryableStatus(status), status, code);
    }

    private static bool IsRetryableStatus(int status)
        => status == 408 || status == 429 || status == 500 || status == 502 || status == 503 || status == 504;

    /// <summary>attempt번째 시도가 실패한 뒤의 대기 시간 — BaseDelay × 2^(attempt-1), MaxDelay 상한, ±JitterRatio 편차</summary>
    private TimeSpan ComputeBackoff(int attempt)
    {
        double ms = _options.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1);
        ms = Math.Min(ms, _options.MaxDelay.TotalMilliseconds);

        double jitter = Math.Max(0, Math.Min(1, _options.JitterRatio));
        if (jitter > 0)
            ms *= 1 + (_random() * 2 - 1) * jitter;

        return TimeSpan.FromMilliseconds(Math.Max(0, ms));
    }

    // ── 요청/응답 변환 ─────────────────────────────────

    private static string BuildSubmitBody(RunSubmission s)
    {
        var sb = new StringBuilder(128);
        sb.Append("{\"requestId\":").Append(MiniJson.Quote(s.RequestId));
        sb.Append(",\"playerName\":").Append(MiniJson.Quote(s.PlayerName));
        sb.Append(",\"isCleared\":").Append(s.IsCleared ? "true" : "false");
        // float의 "R" 서식은 왕복 가능한 최단 표현이라 123.4f가 123.4000015…로 부풀지 않는다
        sb.Append(",\"elapsedSeconds\":").Append(s.ElapsedSeconds.ToString("R", CultureInfo.InvariantCulture));
        sb.Append(",\"killCount\":").Append(s.KillCount.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"totalDeaths\":").Append(s.TotalDeaths.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(s.RunToken))
            sb.Append(",\"runToken\":").Append(MiniJson.Quote(s.RunToken));
        sb.Append('}');
        return sb.ToString();
    }

    private static SubmitReceipt ParseReceipt(string body)
    {
        Dictionary<string, object> obj = MiniJson.AsObject(MiniJson.Parse(body), "등록 응답");
        string requestId = MiniJson.GetString(obj, "requestId");
        int? rank = MiniJson.GetNullableInt(obj, "rank");
        if (rank.HasValue && rank.Value < 1) throw new FormatException("rank는 1 이상이어야 합니다.");
        return new SubmitReceipt(requestId, rank, MiniJson.GetInt(obj, "totalRanked"), MiniJson.GetBool(obj, "duplicate"));
    }

    private static string ParseRunToken(string body)
    {
        string token = MiniJson.GetString(MiniJson.AsObject(MiniJson.Parse(body), "판 토큰 응답"), "runToken");
        if (token.Length == 0) throw new FormatException("runToken이 비어 있습니다.");
        return token;
    }

    private static RankingList ParseRankingList(string body)
    {
        Dictionary<string, object> obj = MiniJson.AsObject(MiniJson.Parse(body), "랭킹 응답");
        List<object> raw = MiniJson.GetArray(obj, "entries");

        var entries = new List<RankingEntry>(raw.Count);
        foreach (object item in raw)
        {
            Dictionary<string, object> e = MiniJson.AsObject(item, "랭킹 항목");
            entries.Add(new RankingEntry(
                MiniJson.GetInt(e, "rank"),
                MiniJson.GetString(e, "playerName"),
                (float)MiniJson.GetDouble(e, "elapsedSeconds"),
                MiniJson.GetInt(e, "killCount")));
        }
        return new RankingList(entries, MiniJson.GetInt(obj, "totalRanked"));
    }

    /// <summary>한 번의 시도 결과 — 응답을 받았거나(Response), 실패로 분류됐거나</summary>
    private sealed class Attempt
    {
        public readonly HttpResponse Response;
        public readonly RankingFailure Failure;
        public readonly string Message;
        public readonly bool Retryable;
        public readonly int StatusCode;
        public readonly string ErrorCode;

        public Attempt(HttpResponse response, RankingFailure failure, string message, bool retryable, int statusCode, string errorCode)
        {
            Response = response;
            Failure = failure;
            Message = message;
            Retryable = retryable;
            StatusCode = statusCode;
            ErrorCode = errorCode;
        }

        public static Attempt FromResponse(HttpResponse response)
            => new Attempt(response, RankingFailure.None, "", false, response.StatusCode, "");

        public static Attempt Failed(RankingFailure failure, string message, bool retryable)
            => new Attempt(null, failure, message, retryable, 0, "");
    }
}

/// <summary>
/// 한 판의 토큰 — 시작·종료 호출이 모두 지연 없이 성공한 판에만 토큰을 돌려준다. 판마다 새로 만든다
///
/// 서버는 요청이 도착한 시각으로 시간을 재므로, 호출이 늦게 도착하면 정상 플레이도 허용 오차를 넘어 거절된다
/// 첫 시도에 MaxCallDelay 안에 성공하지 못하면 토큰을 버리고, 그 판은 토큰 없이(미검증) 등록한다
/// 호출 지연은 각각 0~MaxCallDelay라 서버와 클라이언트의 시간 차이도 MaxCallDelay를 넘지 않는다
/// </summary>
public sealed class RunTokenSession
{
    /// <summary>서버의 ElapsedToleranceSeconds(기본 2초)보다 작아야 한다</summary>
    public static readonly TimeSpan MaxCallDelay = TimeSpan.FromSeconds(1.5);

    private readonly IRankingClient _client;
    private readonly Func<TimeSpan> _clock;
    private Task<string> _start;
    private Task<string> _finish;

    /// <param name="clock">단조 증가하는 경과 시간. 생략하면 Stopwatch, 테스트에서는 가짜를 넣는다</param>
    public RunTokenSession(IRankingClient client, Func<TimeSpan> clock = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        if (clock == null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            clock = () => watch.Elapsed;
        }
        _clock = clock;
    }

    /// <summary>판을 시작하는 순간에 부른다. 기다리지 않아도 된다</summary>
    public Task StartAsync(CancellationToken cancellationToken = default)
        => _start ??= StartCoreAsync(cancellationToken);

    /// <summary>
    /// 클리어·사망한 순간에 부른다. 등록에 쓸 토큰을, 쓸 수 없으면 null을 돌려준다
    /// 다시 부르면 처음 호출의 결과를 돌려준다. 씬 전환에 취소되는 토큰을 넘기면 종료 호출이 끊긴다
    /// </summary>
    public Task<string> FinishAsync(CancellationToken cancellationToken = default)
    {
        if (_start == null) return Task.FromResult<string>(null);
        return _finish ??= FinishCoreAsync(_clock(), cancellationToken);
    }

    private async Task<string> StartCoreAsync(CancellationToken cancellationToken)
    {
        TimeSpan startedAt = _clock();
        RankingResult<string> result = await _client.StartRunAsync(cancellationToken);
        return IsPrompt(result, startedAt) ? result.Value : null;
    }

    private async Task<string> FinishCoreAsync(TimeSpan endedAt, CancellationToken cancellationToken)
    {
        // 시작 응답을 기다리는 시간도 종료 호출의 지연에 들어가므로 endedAt부터 잰다
        string token = await _start;
        if (token == null) return null;

        RankingResult<string> result = await _client.FinishRunAsync(token, cancellationToken);
        return IsPrompt(result, endedAt) ? token : null;
    }

    private bool IsPrompt(RankingResult<string> result, TimeSpan since)
        => result.IsSuccess && result.Attempts == 1 && _clock() - since <= MaxCallDelay;
}
