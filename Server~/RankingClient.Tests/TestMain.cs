using System.Net;
using System.Net.Sockets;
using System.Text;
using RankingServer;

namespace RankingClientTests;

/// <summary>
/// 클라이언트 코어 테스트 (콘솔 어서션) — 가짜 IHttpTransport/IAsyncDelay로 재시도·타임아웃·실패 분기를 검증하고,
/// 마지막에 실제 서버와 붙여 전송 형식과 재시도 중복 방지를 검증한다
/// 실행: dotnet run --project RankingClient.Tests
/// </summary>
public static partial class TestMain
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    private const string Receipt = "{\"requestId\":\"r1\",\"rank\":3,\"totalRanked\":10,\"duplicate\":false}";

    public static async Task<int> Main()
    {
        // 어떤 Task의 예외도 끝내 관찰되지 않은 채 남지 않았는지 마지막에 확인하기 위한 감시
        var unobserved = new List<string>();
        TaskScheduler.UnobservedTaskException += (_, e) => { lock (unobserved) unobserved.Add(e.Exception.GetBaseException().Message); };

        // MiniJson
        await Run("MiniJson parses values, escapes and unicode", MiniJsonParses);
        await Run("MiniJson rejects malformed input and deep nesting", MiniJsonRejects);
        await Run("MiniJson.Quote round-trips special characters", MiniJsonQuote);

        // 재시도/타임아웃/실패 분기
        await Run("submit succeeds on first attempt and sends the expected request", SubmitSuccess);
        await Run("unranked (failed run) receipt has null rank", SubmitUnranked);
        await Run("5xx then success retries with the same request id and body", RetrySameRequestId);
        await Run("offline retries with exponential backoff then reports Offline", OfflineBackoff);
        await Run("backoff is capped by MaxDelay", BackoffCap);
        await Run("jitter scales the delay within the ratio", Jitter);
        await Run("timeout aborts the in-flight request and retries", TimeoutThenSuccess);
        await Run("all attempts timing out reports Timeout", AllTimeouts);
        await Run("4xx is rejected without retry and keeps the server error code", RejectedNoRetry);
        await Run("retryable and non-retryable status codes", StatusClassification);
        await Run("unparsable 2xx body is InvalidResponse without retry", InvalidResponses);
        await Run("cancellation before, during an attempt and during backoff", Cancellation);
        await Run("unexpected exceptions become Unexpected, not thrown", UnexpectedExceptions);
        await Run("transport faulting after a timeout does not leak", FaultAfterTimeout);
        await Run("MaxAttempts 1 never retries", NoRetryWhenSingleAttempt);
        await Run("invalid local input is rejected without touching the network", LocalValidation);
        await Run("GetTopAsync builds the url and parses entries", GetTop);
        await Run("float elapsed time is serialized without precision noise", FloatFormatting);

        await RunTokenTests();

        await RunPresenterTests();

        // 실제 서버와 통합
        await Run("[integration] submit and read back through the real server", IntegrationRoundTrip);
        await Run("[integration] lost response is retried without double registration", IntegrationLostResponse);
        await Run("[integration] server validation error maps to Rejected", IntegrationRejected);
        await Run("[integration] unreachable server maps to Offline", IntegrationOffline);
        await Run("[integration] unresponsive server maps to Timeout with real timers", IntegrationRealTimeout);
        await Run("[integration] special characters in names survive the round trip", IntegrationNames);
        await RunTokenIntegrationTests();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Run("no unobserved task exceptions were left behind", () =>
        {
            lock (unobserved) True(unobserved.Count == 0, "unobserved: " + string.Join("; ", unobserved));
            return Task.CompletedTask;
        });

        Console.WriteLine();
        Console.WriteLine($"passed: {_passed}, failed: {Failures.Count}");
        foreach (string f in Failures) Console.WriteLine("  FAIL " + f);
        return Failures.Count == 0 ? 0 : 1;
    }

    // ── MiniJson ───────────────────────────────────────

    private static Task MiniJsonParses()
    {
        var obj = MiniJson.AsObject(MiniJson.Parse(" { \"a\" : [1, -2.5, 1e3, true, false, null, \"x\"], \"b\": {\"c\": \"\\u00e9\\n\\\"q\\\"\\\\\\/\"}, \"e\": [] , \"f\": {} } "), "root");
        var a = MiniJson.GetArray(obj, "a");
        Eq(7, a.Count, "array length");
        Eq(1.0, (double)a[0]!, "int as double");
        Eq(-2.5, (double)a[1]!, "negative fraction");
        Eq(1000.0, (double)a[2]!, "exponent");
        Eq(true, (bool)a[3]!, "true");
        Eq(false, (bool)a[4]!, "false");
        True(a[5] == null, "null");
        Eq("x", (string)a[6]!, "string");
        Eq("é\n\"q\"\\/", MiniJson.GetString(MiniJson.AsObject(obj["b"], "b"), "c"), "escapes");
        Eq(0, MiniJson.GetArray(obj, "e").Count, "empty array");
        Eq(0, MiniJson.AsObject(obj["f"], "f").Count, "empty object");

        // 정수 접근자
        var ints = MiniJson.AsObject(MiniJson.Parse("{\"i\":5,\"n\":null,\"f\":1.5}"), "ints");
        Eq(5, MiniJson.GetInt(ints, "i"), "GetInt");
        True(MiniJson.GetNullableInt(ints, "n") == null, "nullable null");
        True(MiniJson.GetNullableInt(ints, "missing") == null, "nullable missing");
        Throws<FormatException>(() => MiniJson.GetInt(ints, "f"), "fractional int");
        Throws<FormatException>(() => MiniJson.GetString(ints, "i"), "wrong type");
        return Task.CompletedTask;
    }

    private static Task MiniJsonRejects()
    {
        string[] bad =
        {
            "", "   ", "{", "}", "[1,]", "{\"a\":}", "{\"a\" 1}", "{a:1}", "{\"a\":1,}", "[1 2]", "tru", "nul", "01", "1.", ".5", "-", "1e", "+1",
            "\"unterminated", "\"bad\\q\"", "\"\\u12\"", "\"\\uZZZZ\"", "\"tab\there\"", "{} extra", "1e999", "NaN", "Infinity",
        };
        foreach (string s in bad)
            Throws<FormatException>(() => MiniJson.Parse(s), $"input <{s}>");

        string deep = new string('[', 100) + new string(']', 100);
        Throws<FormatException>(() => MiniJson.Parse(deep), "deep nesting");
        Throws<FormatException>(() => MiniJson.Parse(null!), "null input");
        return Task.CompletedTask;
    }

    private static Task MiniJsonQuote()
    {
        string[] samples = { "", "plain", "quote\"s", "back\\slash", "line\nbreak\ttab\r", "ctrl\u0001\u001f", "한글 이름 😀", "</script>" };
        foreach (string s in samples)
        {
            string round = (string)MiniJson.Parse(MiniJson.Quote(s))!;
            Eq(s, round, $"round trip <{s}>");
        }
        return Task.CompletedTask;
    }

    // ── 재시도 / 타임아웃 / 실패 분기 ────────────────────

    private static RankingClient Make(FakeTransport transport, out FakeDelay delay, Action<RankingClientOptions>? configure = null, Func<double>? random = null)
    {
        var options = new RankingClientOptions { BaseUrl = "http://test.local:5080/", JitterRatio = 0 };
        configure?.Invoke(options);
        delay = new FakeDelay(options.Timeout);
        return new RankingClient(transport, delay, options, random);
    }

    private static RunSubmission Sample(string id = "req-0001", string name = "Hero", float elapsed = 123.4f)
        => new RunSubmission(id, name, true, elapsed, 6, 0);

    private static async Task SubmitSuccess()
    {
        var transport = new FakeTransport(FakeTransport.Respond(201, Receipt));
        RankingClient client = Make(transport, out FakeDelay delay);

        var result = await client.SubmitRunAsync(Sample());
        True(result.IsSuccess, "success");
        Eq(RankingFailure.None, result.Failure, "failure");
        Eq(1, result.Attempts, "attempts");
        Eq(201, result.StatusCode, "status");
        Eq(3, result.Value.Rank, "rank");
        Eq(10, result.Value.TotalRanked, "totalRanked");
        Eq(false, result.Value.IsDuplicate, "duplicate");
        Eq(0, delay.Backoffs.Count, "no backoff");

        HttpRequest req = transport.Requests.Single();
        Eq("POST", req.Method, "method");
        Eq("http://test.local:5080/runs", req.Url, "url (trailing slash trimmed)");
        var body = MiniJson.AsObject(MiniJson.Parse(req.Body), "body");
        Eq("req-0001", MiniJson.GetString(body, "requestId"), "requestId");
        Eq("Hero", MiniJson.GetString(body, "playerName"), "playerName");
        Eq(true, MiniJson.GetBool(body, "isCleared"), "isCleared");
        Eq(6, MiniJson.GetInt(body, "killCount"), "killCount");
        Eq(0, MiniJson.GetInt(body, "totalDeaths"), "totalDeaths");
    }

    private static async Task SubmitUnranked()
    {
        var transport = new FakeTransport(FakeTransport.Respond(201, "{\"requestId\":\"r\",\"rank\":null,\"totalRanked\":4,\"duplicate\":false}"));
        var result = await Make(transport, out _).SubmitRunAsync(Sample());
        True(result.IsSuccess, "success");
        True(result.Value.Rank == null, "rank null");
    }

    private static async Task RetrySameRequestId()
    {
        var transport = new FakeTransport(FakeTransport.Respond(503), FakeTransport.Respond(201, Receipt));
        RankingClient client = Make(transport, out FakeDelay delay);

        var result = await client.SubmitRunAsync(Sample(id: "req-retry-01"));
        True(result.IsSuccess, "eventually succeeds");
        Eq(2, result.Attempts, "attempts");
        Eq(2, transport.Requests.Count, "two requests");
        Eq(transport.Requests[0].Body, transport.Requests[1].Body, "identical body (same request id)");
        True(transport.Requests[1].Body.Contains("\"requestId\":\"req-retry-01\""), "request id present on retry");
        Eq("500", delay.Backoffs.Single().TotalMilliseconds.ToString("0"), "first backoff is BaseDelay");
    }

    private static async Task OfflineBackoff()
    {
        var transport = new FakeTransport(FakeTransport.Offline());
        RankingClient client = Make(transport, out FakeDelay delay);

        var result = await client.SubmitRunAsync(Sample());
        True(!result.IsSuccess, "failure");
        Eq(RankingFailure.Offline, result.Failure, "failure kind");
        Eq(3, result.Attempts, "attempts = MaxAttempts");
        Eq(3, transport.Requests.Count, "requests");
        Eq("500,1000", string.Join(",", delay.Backoffs.Select(b => b.TotalMilliseconds)), "backoff doubles");
        True(result.Message.Contains("connection refused"), "message carries cause");
    }

    private static async Task BackoffCap()
    {
        var transport = new FakeTransport(FakeTransport.Offline());
        RankingClient client = Make(transport, out FakeDelay delay, o =>
        {
            o.MaxAttempts = 6;
            o.BaseDelay = TimeSpan.FromSeconds(1);
            o.MaxDelay = TimeSpan.FromSeconds(3);
        });
        var result = await client.SubmitRunAsync(Sample());
        Eq(6, result.Attempts, "attempts");
        Eq("1000,2000,3000,3000,3000", string.Join(",", delay.Backoffs.Select(b => b.TotalMilliseconds)), "capped");
    }

    private static async Task Jitter()
    {
        // 난수 0 → 1-ratio배, 0.5 → 정확히 1배, 1 → 1+ratio배
        foreach ((double random, double factor) in new[] { (0.0, 0.8), (0.5, 1.0), (1.0, 1.2) })
        {
            var transport = new FakeTransport(FakeTransport.Offline());
            RankingClient client = Make(transport, out FakeDelay delay, o => { o.MaxAttempts = 2; o.JitterRatio = 0.2; }, () => random);
            await client.SubmitRunAsync(Sample());
            Eq(500 * factor, delay.Backoffs.Single().TotalMilliseconds, $"random={random}");
        }
    }

    private static async Task TimeoutThenSuccess()
    {
        var transport = new FakeTransport(FakeTransport.Hang(), FakeTransport.Respond(201, Receipt));
        RankingClient client = Make(transport, out FakeDelay delay);
        delay.ExpireTimerOnAttempt.Add(1); // 첫 시도의 타이머만 만료

        var result = await client.SubmitRunAsync(Sample());
        True(result.IsSuccess, "second attempt succeeds");
        Eq(2, result.Attempts, "attempts");
        True(transport.Tokens[0].IsCancellationRequested, "in-flight request of the timed out attempt was told to abort");
        Eq(transport.Requests[0].Body, transport.Requests[1].Body, "same body");
    }

    private static async Task AllTimeouts()
    {
        var transport = new FakeTransport(FakeTransport.Hang());
        RankingClient client = Make(transport, out FakeDelay delay);
        delay.ExpireAllTimers = true;

        var result = await client.SubmitRunAsync(Sample());
        Eq(RankingFailure.Timeout, result.Failure, "failure kind");
        Eq(3, result.Attempts, "attempts");
        Eq(2, delay.Backoffs.Count, "backoff between attempts");
        True(transport.Tokens.All(t => t.IsCancellationRequested), "every timed out request was aborted");
    }

    private static async Task RejectedNoRetry()
    {
        var transport = new FakeTransport(FakeTransport.Respond(422, "{\"error\":\"validation_failed\",\"message\":\"요청 값이 올바르지 않습니다.\",\"fields\":{\"elapsedSeconds\":\"음수\"}}"));
        RankingClient client = Make(transport, out FakeDelay delay);

        var result = await client.SubmitRunAsync(Sample());
        Eq(RankingFailure.Rejected, result.Failure, "failure kind");
        Eq(1, result.Attempts, "no retry");
        Eq(422, result.StatusCode, "status");
        Eq("validation_failed", result.ErrorCode, "error code");
        True(result.Message.Contains("요청 값이 올바르지 않습니다"), "server message kept");
        Eq(0, delay.Backoffs.Count, "no backoff");

        // 본문이 JSON이 아니어도(프록시 오류 페이지 등) 상태 코드로 분류한다
        var html = new FakeTransport(FakeTransport.Respond(404, "<html>not found</html>"));
        var notFound = await Make(html, out _).SubmitRunAsync(Sample());
        Eq(RankingFailure.Rejected, notFound.Failure, "404 kind");
        Eq("HTTP 404", notFound.Message, "404 message");

        var conflict = new FakeTransport(FakeTransport.Respond(409, "{\"error\":\"request_id_conflict\",\"message\":\"x\"}"));
        var conflictResult = await Make(conflict, out _).SubmitRunAsync(Sample());
        Eq(RankingFailure.Rejected, conflictResult.Failure, "409 kind");
        Eq(1, conflictResult.Attempts, "409 not retried");
    }

    private static async Task StatusClassification()
    {
        // (상태 코드, 기대 분류, 재시도 여부)
        var cases = new (int Status, RankingFailure Failure, bool Retried)[]
        {
            (408, RankingFailure.Timeout, true),
            (429, RankingFailure.ServerError, true),
            (500, RankingFailure.ServerError, true),
            (502, RankingFailure.ServerError, true),
            (503, RankingFailure.ServerError, true),
            (504, RankingFailure.ServerError, true),
            (501, RankingFailure.ServerError, false),
            (507, RankingFailure.ServerError, false),
            (400, RankingFailure.Rejected, false),
            (401, RankingFailure.Rejected, false),
            (413, RankingFailure.Rejected, false),
            (415, RankingFailure.Rejected, false),
            (302, RankingFailure.InvalidResponse, false),
        };

        foreach (var c in cases)
        {
            var transport = new FakeTransport(FakeTransport.Respond(c.Status));
            var result = await Make(transport, out _).SubmitRunAsync(Sample());
            Eq(c.Failure, result.Failure, $"{c.Status} kind");
            Eq(c.Retried ? 3 : 1, result.Attempts, $"{c.Status} attempts");
        }
    }

    private static async Task InvalidResponses()
    {
        string[] bodies =
        {
            "not json",
            "[]",
            "{}",
            "{\"requestId\":\"r\",\"rank\":0,\"totalRanked\":1,\"duplicate\":false}",
            "{\"requestId\":\"r\",\"rank\":1.5,\"totalRanked\":1,\"duplicate\":false}",
            "{\"requestId\":\"r\",\"rank\":\"1\",\"totalRanked\":1,\"duplicate\":false}",
            "{\"requestId\":\"r\",\"rank\":1,\"totalRanked\":1}",
            "",
        };
        foreach (string body in bodies)
        {
            var transport = new FakeTransport(FakeTransport.Respond(201, body));
            var result = await Make(transport, out _).SubmitRunAsync(Sample());
            Eq(RankingFailure.InvalidResponse, result.Failure, $"body <{body}>");
            Eq(1, result.Attempts, $"no retry for <{body}>");
            Eq(201, result.StatusCode, "status kept");
        }
    }

    private static async Task Cancellation()
    {
        // 1) 시작 전에 이미 취소됨 — 전송 계층을 부르지 않는다
        var never = new FakeTransport(FakeTransport.Respond(201, Receipt));
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var result = await Make(never, out _).SubmitRunAsync(Sample(), cts.Token);
            Eq(RankingFailure.Canceled, result.Failure, "pre-cancelled kind");
            Eq(0, result.Attempts, "pre-cancelled attempts");
            Eq(0, never.Requests.Count, "transport untouched");
        }

        // 2) 요청이 진행 중일 때 취소
        using (var cts = new CancellationTokenSource())
        {
            var hanging = new FakeTransport(FakeTransport.Hang());
            Task<RankingResult<SubmitReceipt>> pending = Make(hanging, out _).SubmitRunAsync(Sample(), cts.Token);
            await Task.Delay(30);
            True(!pending.IsCompleted, "still waiting");
            cts.Cancel();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Eq(RankingFailure.Canceled, result.Failure, "mid-flight kind");
            Eq(1, hanging.Requests.Count, "no retry after cancel");
            True(hanging.Tokens[0].IsCancellationRequested, "in-flight request aborted");
        }

        // 3) 재시도 대기 중 취소
        using (var cts = new CancellationTokenSource())
        {
            var offline = new FakeTransport(FakeTransport.Offline());
            RankingClient client = Make(offline, out FakeDelay delay);
            delay.OnBackoff = () => cts.Cancel();
            var result = await client.SubmitRunAsync(Sample(), cts.Token);
            Eq(RankingFailure.Canceled, result.Failure, "during-backoff kind");
            Eq(1, offline.Requests.Count, "no further attempt");
        }
    }

    private static async Task UnexpectedExceptions()
    {
        var thrown = new FakeTransport(FakeTransport.Throw(new InvalidOperationException("boom")));
        var result = await Make(thrown, out _).SubmitRunAsync(Sample());
        Eq(RankingFailure.Unexpected, result.Failure, "async exception kind");
        Eq(1, result.Attempts, "not retried");
        True(result.Message.Contains("boom"), "message");

        // SendAsync가 동기적으로 던지는 경우
        var sync = new FakeTransport((_, _) => throw new ArgumentException("sync boom"));
        var syncResult = await Make(sync, out _).SubmitRunAsync(Sample());
        Eq(RankingFailure.Unexpected, syncResult.Failure, "sync exception kind");

        // 전송 계층이 스스로 중단(OperationCanceledException)했지만 호출자는 취소하지 않은 경우 → Timeout으로 재시도
        var selfAborted = new FakeTransport(FakeTransport.Throw(new TaskCanceledException()), FakeTransport.Respond(201, Receipt));
        var recovered = await Make(selfAborted, out _).SubmitRunAsync(Sample());
        True(recovered.IsSuccess, "recovers after self abort");
        Eq(2, recovered.Attempts, "attempts");
    }

    private static async Task FaultAfterTimeout()
    {
        var transport = new FakeTransport(FakeTransport.HangThenFaultOnCancel());
        RankingClient client = Make(transport, out FakeDelay delay, o => o.MaxAttempts = 1);
        delay.ExpireAllTimers = true;

        var result = await client.SubmitRunAsync(Sample());
        Eq(RankingFailure.Timeout, result.Failure, "still classified as timeout");
        // 누수 여부는 마지막의 UnobservedTaskException 감시 테스트가 확인한다
    }

    private static async Task NoRetryWhenSingleAttempt()
    {
        var transport = new FakeTransport(FakeTransport.Offline());
        RankingClient client = Make(transport, out FakeDelay delay, o => o.MaxAttempts = 1);
        var result = await client.SubmitRunAsync(Sample());
        Eq(RankingFailure.Offline, result.Failure, "kind");
        Eq(1, result.Attempts, "attempts");
        Eq(0, delay.Backoffs.Count, "no backoff");

        var zero = Make(new FakeTransport(FakeTransport.Offline()), out _, o => o.MaxAttempts = 0);
        Eq(1, (await zero.SubmitRunAsync(Sample())).Attempts, "MaxAttempts below 1 still tries once");
    }

    private static async Task LocalValidation()
    {
        var transport = new FakeTransport(FakeTransport.Respond(201, Receipt));
        RankingClient client = Make(transport, out _);

        foreach (float bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var result = await client.SubmitRunAsync(Sample(elapsed: bad));
            Eq(RankingFailure.Rejected, result.Failure, $"elapsed {bad}");
            Eq(0, result.Attempts, "no attempt");
        }
        var top = await client.GetTopAsync(0);
        Eq(RankingFailure.Rejected, top.Failure, "top 0");
        Eq(0, transport.Requests.Count, "network untouched");

        await ThrowsAsync<ArgumentNullException>(() => client.SubmitRunAsync(null!), "null submission is a programming error");
    }

    private static async Task GetTop()
    {
        const string body = "{\"totalRanked\":12,\"entries\":[" +
            "{\"rank\":1,\"playerName\":\"Fast\",\"elapsedSeconds\":80.5,\"killCount\":6,\"submittedAt\":\"2026-12-01T00:00:00+00:00\"}," +
            "{\"rank\":2,\"playerName\":\"Next\",\"elapsedSeconds\":95,\"killCount\":7,\"submittedAt\":\"2026-12-01T00:01:00+00:00\"}]}";
        var transport = new FakeTransport(FakeTransport.Respond(200, body));
        var result = await Make(transport, out _).GetTopAsync(5);

        True(result.IsSuccess, "success");
        Eq("http://test.local:5080/rankings?top=5", transport.Requests.Single().Url, "url");
        Eq("GET", transport.Requests.Single().Method, "method");
        True(transport.Requests.Single().Body == null, "no body");
        Eq(12, result.Value.TotalRanked, "total");
        Eq(2, result.Value.Entries.Count, "entries");
        Eq("Fast", result.Value.Entries[0].PlayerName, "name");
        Eq(80.5f, result.Value.Entries[0].ElapsedSeconds, "time");
        Eq(7, result.Value.Entries[1].KillCount, "kills");

        var empty = new FakeTransport(FakeTransport.Respond(200, "{\"totalRanked\":0,\"entries\":[]}"));
        var emptyResult = await Make(empty, out _).GetTopAsync(10);
        True(emptyResult.IsSuccess && emptyResult.Value.Entries.Count == 0, "empty ranking is a success");

        var bad = new FakeTransport(FakeTransport.Respond(200, "{\"totalRanked\":1,\"entries\":[{\"rank\":1}]}"));
        Eq(RankingFailure.InvalidResponse, (await Make(bad, out _).GetTopAsync(10)).Failure, "entry missing fields");
    }

    private static async Task FloatFormatting()
    {
        var transport = new FakeTransport(FakeTransport.Respond(201, Receipt));
        await Make(transport, out _).SubmitRunAsync(Sample(elapsed: 123.4f));
        True(transport.Requests.Single().Body.Contains("\"elapsedSeconds\":123.4,"), "123.4f is sent as 123.4: " + transport.Requests.Single().Body);

        var small = new FakeTransport(FakeTransport.Respond(201, Receipt));
        await Make(small, out _).SubmitRunAsync(Sample(elapsed: 0.00001f));
        var parsed = MiniJson.AsObject(MiniJson.Parse(small.Requests.Single().Body), "body");
        Eq(0.00001f, (float)MiniJson.GetDouble(parsed, "elapsedSeconds"), "tiny value stays valid JSON and round-trips");
    }

    // ── 실제 서버와 통합 ──────────────────────────────

    private static async Task<(WebApplication App, string Url)> StartServer(Action<RankingOptions>? configure = null)
    {
        WebApplication app = RankingApp.Build(new[] { "--urls", "http://127.0.0.1:0", "--Logging:LogLevel:Default=Warning" }, configure);
        await app.StartAsync();
        return (app, app.Urls.First());
    }

    private static async Task IntegrationRoundTrip()
    {
        var (app, url) = await StartServer();
        await using (app)
        {
            var client = new RankingClient(new HttpClientTransport(), new RealDelay(), new RankingClientOptions { BaseUrl = url });

            var first = await client.SubmitRunAsync(RunSubmission.Create("Hero", true, 123.4f, 6, 0));
            True(first.IsSuccess, "submit: " + first.Message);
            Eq(1, first.Value.Rank, "rank");
            Eq(1, first.Attempts, "attempts");

            await client.SubmitRunAsync(RunSubmission.Create("Faster", true, 80.25f, 6, 0));
            await client.SubmitRunAsync(RunSubmission.Create("Dead", false, 30f, 2, 1));

            var top = await client.GetTopAsync(10);
            True(top.IsSuccess, "get: " + top.Message);
            Eq(2, top.Value.TotalRanked, "failed run not ranked");
            Eq("Faster,Hero", string.Join(",", top.Value.Entries.Select(e => e.PlayerName)), "order");
            Eq(80.25f, top.Value.Entries[0].ElapsedSeconds, "time parsed");
            Eq(123.4f, top.Value.Entries[1].ElapsedSeconds, "float survives the wire exactly");

            var dead = await client.SubmitRunAsync(RunSubmission.Create("Dead2", false, 12f, 1, 1));
            True(dead.IsSuccess && dead.Value.Rank == null, "failed run: success with null rank");
        }
    }

    private static async Task IntegrationLostResponse()
    {
        var (app, url) = await StartServer();
        await using (app)
        {
            // 서버는 첫 요청을 처리했지만 클라이언트는 응답을 받지 못한다 → 재시도 → 서버가 중복으로 인식해야 한다
            var transport = new DropFirstResponseTransport();
            var client = new RankingClient(transport, new RealDelay(), new RankingClientOptions { BaseUrl = url, BaseDelay = TimeSpan.FromMilliseconds(10) });

            var result = await client.SubmitRunAsync(RunSubmission.Create("Hero", true, 100f, 6, 0));
            True(result.IsSuccess, "succeeds on retry: " + result.Message);
            Eq(2, result.Attempts, "attempts");
            Eq(true, result.Value.IsDuplicate, "server reported the retry as duplicate");
            Eq(1, result.Value.Rank, "rank");

            var check = await new RankingClient(new HttpClientTransport(), new RealDelay(), new RankingClientOptions { BaseUrl = url }).GetTopAsync(10);
            Eq(1, check.Value.TotalRanked, "registered exactly once");
        }
    }

    private static async Task IntegrationRejected()
    {
        var (app, url) = await StartServer();
        await using (app)
        {
            var client = new RankingClient(new HttpClientTransport(), new RealDelay(), new RankingClientOptions { BaseUrl = url });

            var tooFast = await client.SubmitRunAsync(RunSubmission.Create("Cheat", true, 1f, 6, 0));
            Eq(RankingFailure.Rejected, tooFast.Failure, "too fast clear");
            Eq("validation_failed", tooFast.ErrorCode, "server error code");
            Eq(1, tooFast.Attempts, "not retried");

            var negative = await client.SubmitRunAsync(RunSubmission.Create("Neg", true, -5f, 6, 0));
            Eq(RankingFailure.Rejected, negative.Failure, "negative time");

            var emptyName = await client.SubmitRunAsync(RunSubmission.Create("", true, 50f, 6, 0));
            Eq(RankingFailure.Rejected, emptyName.Failure, "empty name");

            // 같은 요청 ID로 다른 내용 → 409
            var a = new RunSubmission("conflict-id-0001", "A", true, 50f, 6, 0);
            var b = new RunSubmission("conflict-id-0001", "A", true, 40f, 6, 0);
            True((await client.SubmitRunAsync(a)).IsSuccess, "first accepted");
            var conflict = await client.SubmitRunAsync(b);
            Eq(RankingFailure.Rejected, conflict.Failure, "conflict");
            Eq("request_id_conflict", conflict.ErrorCode, "conflict code");
        }
    }

    private static async Task IntegrationOffline()
    {
        // 닫힌 포트를 얻는다: 임시로 열었다가 닫는다
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var options = new RankingClientOptions { BaseUrl = $"http://127.0.0.1:{port}", BaseDelay = TimeSpan.FromMilliseconds(10), MaxDelay = TimeSpan.FromMilliseconds(20) };
        var result = await new RankingClient(new HttpClientTransport(), new RealDelay(), options).SubmitRunAsync(RunSubmission.Create("Hero", true, 100f, 6, 0));
        Eq(RankingFailure.Offline, result.Failure, "kind");
        Eq(3, result.Attempts, "attempts");
    }

    private static async Task IntegrationRealTimeout()
    {
        // 연결은 받지만 영원히 응답하지 않는 서버
        var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var accepted = new List<TcpClient>();
        _ = Task.Run(async () =>
        {
            try { while (true) accepted.Add(await silent.AcceptTcpClientAsync()); }
            catch { /* 종료 시 중단 */ }
        });

        try
        {
            int port = ((IPEndPoint)silent.LocalEndpoint).Port;
            var options = new RankingClientOptions
            {
                BaseUrl = $"http://127.0.0.1:{port}",
                Timeout = TimeSpan.FromMilliseconds(300),
                MaxAttempts = 2,
                BaseDelay = TimeSpan.FromMilliseconds(50),
            };

            var started = DateTime.UtcNow;
            var result = await new RankingClient(new HttpClientTransport(), new RealDelay(), options).SubmitRunAsync(RunSubmission.Create("Hero", true, 100f, 6, 0));
            double seconds = (DateTime.UtcNow - started).TotalSeconds;

            Eq(RankingFailure.Timeout, result.Failure, "kind");
            Eq(2, result.Attempts, "attempts");
            True(seconds >= 0.6 && seconds < 3, $"elapsed {seconds:0.00}s is about 2 x 300ms + backoff, not hanging");
        }
        finally
        {
            silent.Stop();
            foreach (TcpClient c in accepted.ToArray()) c.Dispose();
        }
    }

    private static async Task IntegrationNames()
    {
        var (app, url) = await StartServer();
        await using (app)
        {
            var client = new RankingClient(new HttpClientTransport(), new RealDelay(), new RankingClientOptions { BaseUrl = url });
            string[] names = { "한글이름", "O'Brien \"Q\"", "back\\slash", "😀emoji", "<b>tag</b>" };
            for (int i = 0; i < names.Length; i++)
            {
                var r = await client.SubmitRunAsync(RunSubmission.Create(names[i], true, 50f + i, 6, 0));
                True(r.IsSuccess, $"submit <{names[i]}>: {r.Message}");
            }

            var top = await client.GetTopAsync(10);
            Eq(string.Join("|", names), string.Join("|", top.Value.Entries.Select(e => e.PlayerName)), "names round trip");
        }
    }

    // ── 보조 ─────────────────────────────────────────

    private static async Task Run(string name, Func<Task> test)
    {
        try
        {
            await test();
            _passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            Failures.Add($"{name}: {ex.Message}");
            Console.WriteLine($"FAIL {name}: {ex.Message}");
        }
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{what}: expected <{expected}> but was <{actual}>");
    }

    private static void True(bool condition, string what)
    {
        if (!condition) throw new Exception($"{what}: expected true");
    }

    private static void Throws<TException>(Action action, string what) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        catch (Exception ex) { throw new Exception($"{what}: expected {typeof(TException).Name} but got {ex.GetType().Name}"); }
        throw new Exception($"{what}: expected {typeof(TException).Name} but nothing was thrown");
    }

    private static async Task ThrowsAsync<TException>(Func<Task> action, string what) where TException : Exception
    {
        try { await action(); }
        catch (TException) { return; }
        catch (Exception ex) { throw new Exception($"{what}: expected {typeof(TException).Name} but got {ex.GetType().Name}"); }
        throw new Exception($"{what}: expected {typeof(TException).Name} but nothing was thrown");
    }
}
