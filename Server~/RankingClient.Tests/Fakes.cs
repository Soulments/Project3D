namespace RankingClientTests;

/// <summary>스크립트대로 응답하는 가짜 전송 계층 — 요청을 기록하고, 취소 토큰이 취소됐는지도 기록한다</summary>
internal sealed class FakeTransport : IHttpTransport
{
    public delegate Task<HttpResponse> Step(HttpRequest request, CancellationToken ct);

    private readonly Queue<Step> _steps = new();
    private readonly Step? _fallback;

    public List<HttpRequest> Requests { get; } = new();

    /// <summary>각 시도에 넘겨진 토큰 — 타임아웃/취소 시 진행 중인 요청이 실제로 중단 신호를 받았는지 확인하는 용도</summary>
    public List<CancellationToken> Tokens { get; } = new();

    public FakeTransport(params Step[] steps)
    {
        foreach (Step s in steps) _steps.Enqueue(s);
    }

    /// <summary>스크립트를 다 쓴 뒤에도 계속 같은 동작을 하는 전송 계층</summary>
    public FakeTransport(Step repeatForever) { _fallback = repeatForever; }

    public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        Tokens.Add(cancellationToken);
        Step step = _steps.Count > 0 ? _steps.Dequeue() : _fallback ?? throw new InvalidOperationException("스크립트에 없는 추가 시도가 발생했습니다.");
        return step(request, cancellationToken);
    }

    public static Step Respond(int status, string body = "{}") => (_, _) => Task.FromResult(new HttpResponse(status, body));
    public static Step Offline(string message = "connection refused") => (_, _) => Task.FromException<HttpResponse>(new HttpTransportException(message));
    public static Step Throw(Exception ex) => (_, _) => Task.FromException<HttpResponse>(ex);

    /// <summary>취소될 때까지 응답하지 않는다 (취소되면 OperationCanceledException)</summary>
    public static Step Hang() => async (_, ct) =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        return new HttpResponse(200, "");
    };

    /// <summary>취소되면 OperationCanceledException이 아니라 다른 예외로 끝나는 전송 계층 — 타임아웃 뒤 Task가 faulted로 끝나도 새지 않는지 확인용</summary>
    public static Step HangThenFaultOnCancel() => async (_, ct) =>
    {
        try { await Task.Delay(Timeout.Infinite, ct); }
        catch (OperationCanceledException) { throw new InvalidOperationException("abort 중 예외"); }
        return new HttpResponse(200, "");
    };
}

/// <summary>
/// 가짜 지연 — 실제로 기다리지 않는다. 코어는 타임아웃 타이머와 재시도 대기에 같은 IAsyncDelay를 쓰므로
/// 길이가 옵션의 Timeout과 같은 호출은 "타임아웃 타이머", 다른 길이는 "백오프 대기"로 구분한다
/// </summary>
internal sealed class FakeDelay : IAsyncDelay
{
    private readonly TimeSpan _timeout;
    private int _timerCalls;

    /// <summary>타이머가 즉시 만료되는 시도 번호(1부터). 여기 없는 시도의 타이머는 취소될 때까지 만료되지 않는다</summary>
    public HashSet<int> ExpireTimerOnAttempt { get; } = new();
    public bool ExpireAllTimers { get; set; }

    /// <summary>요청된 백오프 대기 길이 기록</summary>
    public List<TimeSpan> Backoffs { get; } = new();

    /// <summary>백오프 대기가 시작될 때 호출 — 대기 중 취소 시나리오용</summary>
    public Action? OnBackoff { get; set; }

    public FakeDelay(TimeSpan timeout) { _timeout = timeout; }

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay == _timeout)
        {
            _timerCalls++;
            if (ExpireAllTimers || ExpireTimerOnAttempt.Contains(_timerCalls)) return Task.CompletedTask;
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }

        Backoffs.Add(delay);
        OnBackoff?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}

/// <summary>통합 테스트용 실제 대기 구현 (Unity에서는 UniTaskDelay가 이 역할)</summary>
internal sealed class RealDelay : IAsyncDelay
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}

/// <summary>통합 테스트용 HttpClient 전송 계층 (Unity에서는 UnityWebRequestTransport가 이 역할)</summary>
internal class HttpClientTransport : IHttpTransport
{
    private readonly HttpClient _http = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    public virtual async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
        if (request.Body != null)
            message.Content = new StringContent(request.Body, System.Text.Encoding.UTF8, "application/json");

        try
        {
            using HttpResponseMessage response = await _http.SendAsync(message, cancellationToken);
            return new HttpResponse((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
        }
        catch (HttpRequestException ex)
        {
            throw new HttpTransportException(ex.Message, ex);
        }
    }
}

/// <summary>첫 요청은 서버가 처리하지만 응답이 유실된 것처럼 실패시킨다 — 재시도 시 중복 등록 방지를 검증하기 위한 전송 계층</summary>
internal sealed class DropFirstResponseTransport : HttpClientTransport
{
    private int _calls;
    public int Calls => _calls;

    public override async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        HttpResponse real = await base.SendAsync(request, cancellationToken);
        if (Interlocked.Increment(ref _calls) == 1)
            throw new HttpTransportException("응답 수신 전에 연결이 끊어졌습니다(시뮬레이션)");
        return real;
    }
}
