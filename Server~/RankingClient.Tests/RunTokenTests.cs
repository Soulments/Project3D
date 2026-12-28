using RankingServer;

namespace RankingClientTests;

/// <summary>판 토큰 — 시작/종료 호출, RunSubmission 전달, RunTokenSession의 토큰 사용 판단, 실제 서버 통합</summary>
public static partial class TestMain
{
    private const string Token = "{\"runToken\":\"abc123\"}";

    private static async Task RunTokenTests()
    {
        await Run("start/finish send the expected requests and parse the token", StartFinishRequests);
        await Run("finish retries the same url, errors are values", FinishRetryAndErrors);
        await Run("submission carries runToken only when set", SubmissionToken);
        await Run("[token session] prompt start and finish keep the token", SessionPrompt);
        await Run("[token session] slow or retried calls drop the token", SessionDelayed);
        await Run("[token session] finish waits for start and counts that wait", SessionFinishDuringStart);
        await Run("[token session] each call is sent once, finish without start sends nothing", SessionOnce);
    }

    private static async Task RunTokenIntegrationTests()
    {
        await Run("[integration] token run is registered as verified", IntegrationVerified);
        await Run("[integration] lost finish response is retried and the token still works", IntegrationLostFinish);
        await Run("[integration] token errors map to Rejected", IntegrationTokenRejected);
    }

    private static async Task StartFinishRequests()
    {
        var transport = new FakeTransport(FakeTransport.Respond(201, Token), FakeTransport.Respond(200, Token));
        RankingClient client = Make(transport, out _);

        var start = await client.StartRunAsync();
        True(start.IsSuccess, "start: " + start.Message);
        Eq("abc123", start.Value, "token");
        var finish = await client.FinishRunAsync(start.Value);
        True(finish.IsSuccess, "finish: " + finish.Message);

        Eq("POST http://test.local:5080/runs/start", transport.Requests[0].Method + " " + transport.Requests[0].Url, "start request");
        Eq("POST http://test.local:5080/runs/abc123/finish", transport.Requests[1].Method + " " + transport.Requests[1].Url, "finish request");
        True(transport.Requests.All(r => r.Body == null), "no bodies");

        // 토큰에 경로 문자가 있어도 다른 경로를 만들지 않는다
        var odd = new FakeTransport(FakeTransport.Respond(200, Token));
        await Make(odd, out _).FinishRunAsync("a/../b?c");
        Eq("http://test.local:5080/runs/a%2F..%2Fb%3Fc/finish", odd.Requests.Single().Url, "escaped");

        foreach (string bad in new[] { "{}", "{\"runToken\":\"\"}", "{\"runToken\":5}", "nope" })
        {
            var result = await Make(new FakeTransport(FakeTransport.Respond(201, bad)), out _).StartRunAsync();
            Eq(RankingFailure.InvalidResponse, result.Failure, $"body <{bad}>");
        }
    }

    private static async Task FinishRetryAndErrors()
    {
        var transport = new FakeTransport(FakeTransport.Offline(), FakeTransport.Respond(503), FakeTransport.Respond(200, Token));
        var result = await Make(transport, out _).FinishRunAsync("abc123");
        True(result.IsSuccess, "succeeds on third attempt");
        Eq(3, result.Attempts, "attempts");
        Eq(1, transport.Requests.Select(r => r.Url).Distinct().Count(), "same token on every attempt");

        var gone = new FakeTransport(FakeTransport.Respond(404, "{\"error\":\"run_not_found\"}"));
        var notFound = await Make(gone, out _).FinishRunAsync("abc123");
        Eq(RankingFailure.Rejected, notFound.Failure, "404 kind");
        Eq("run_not_found", notFound.ErrorCode, "404 code");
        Eq(1, notFound.Attempts, "404 not retried");

        var full = new FakeTransport(FakeTransport.Respond(507, "{\"error\":\"too_many_pending_runs\"}"));
        Eq(1, (await Make(full, out _).StartRunAsync()).Attempts, "507 not retried");

        var never = new FakeTransport(FakeTransport.Respond(200, Token));
        RankingClient client = Make(never, out _);
        Eq(RankingFailure.Rejected, (await client.FinishRunAsync("")).Failure, "empty token");
        await ThrowsAsync<ArgumentNullException>(() => client.FinishRunAsync(null!), "null token is a programming error");
        Eq(0, never.Requests.Count, "network untouched");
    }

    private static async Task SubmissionToken()
    {
        var transport = new FakeTransport(FakeTransport.Respond(201, Receipt));
        RankingClient client = Make(transport, out _);
        await client.SubmitRunAsync(RunSubmission.Create("Hero", true, 100f, 6, 0, "abc123"));
        await client.SubmitRunAsync(RunSubmission.Create("Hero", true, 100f, 6, 0));
        await client.SubmitRunAsync(new RunSubmission("req-0001", "Hero", true, 100f, 6, 0, ""));

        var withToken = MiniJson.AsObject(MiniJson.Parse(transport.Requests[0].Body), "body");
        Eq("abc123", MiniJson.GetString(withToken, "runToken"), "runToken");
        True(!transport.Requests[1].Body.Contains("runToken"), "omitted when null");
        True(!transport.Requests[2].Body.Contains("runToken"), "omitted when empty");
    }

    // ── RunTokenSession ───────────────────────────────

    /// <summary>응답마다 정해진 만큼 가짜 시계를 움직이는 전송 단계</summary>
    private static FakeTransport.Step Slow(Action advance, int status = 200) => (_, _) =>
    {
        advance();
        return Task.FromResult(new HttpResponse(status, Token));
    };

    private static async Task<(string? Token, FakeTransport Transport)> PlaySession(params (double Seconds, int Status)[] responses)
    {
        TimeSpan now = TimeSpan.FromSeconds(10);
        var transport = new FakeTransport(responses.Select(r => Slow(() => now += TimeSpan.FromSeconds(r.Seconds), r.Status)).ToArray());
        var session = new RunTokenSession(Make(transport, out _), () => now);
        await session.StartAsync();
        now += TimeSpan.FromSeconds(100); // 플레이
        return (await session.FinishAsync(), transport);
    }

    private static async Task SessionPrompt()
    {
        Eq("abc123", (await PlaySession((0.1, 201), (0.1, 200))).Token, "fast");
        Eq("abc123", (await PlaySession((1.5, 201), (1.5, 200))).Token, "exactly at the limit");
    }

    private static async Task SessionDelayed()
    {
        var slowStart = await PlaySession((1.6, 201), (0.1, 200));
        True(slowStart.Token == null, "slow start");
        Eq(1, slowStart.Transport.Requests.Count, "no finish call for an unusable token");

        True((await PlaySession((0.1, 201), (1.6, 200))).Token == null, "slow finish");
        True((await PlaySession((0, 503), (0, 201), (0, 200))).Token == null, "retried start");
        True((await PlaySession((0, 201), (0, 503), (0, 200))).Token == null, "retried finish");
        True((await PlaySession((0, 507))).Token == null, "start failed");
        True((await PlaySession((0, 201), (0, 404))).Token == null, "finish failed");
    }

    private static async Task SessionFinishDuringStart()
    {
        // 0.2초에 판이 끝나고 1.4초에 시작 응답이 온다 → 종료 쪽 지연 = 대기 1.2초 + 종료 호출 시간
        foreach ((double finishSeconds, string? expected) in new[] { (0.2, "abc123"), (0.5, (string?)null) })
        {
            TimeSpan now = TimeSpan.Zero;
            var startResponse = new TaskCompletionSource<HttpResponse>();
            var transport = new FakeTransport((_, _) => startResponse.Task,
                Slow(() => now += TimeSpan.FromSeconds(finishSeconds)));
            var session = new RunTokenSession(Make(transport, out _), () => now);
            _ = session.StartAsync();
            now = TimeSpan.FromSeconds(0.2);
            Task<string> finish = session.FinishAsync();
            Eq(1, transport.Requests.Count, "finish not sent before the token arrives");

            now = TimeSpan.FromSeconds(1.4);
            startResponse.SetResult(new HttpResponse(201, Token));
            Eq(expected, await finish, $"finish call takes {finishSeconds}s");
            Eq(2, transport.Requests.Count, "finish sent once the token arrived");
        }
    }

    private static async Task SessionOnce()
    {
        var transport = new FakeTransport(FakeTransport.Respond(201, Token), FakeTransport.Respond(200, Token));
        var session = new RunTokenSession(Make(transport, out _));
        True(await session.FinishAsync() == null, "finish without start");
        Eq(0, transport.Requests.Count, "nothing sent");

        await session.StartAsync();
        await session.StartAsync();
        Eq("abc123", await session.FinishAsync(), "token");
        Eq("abc123", await session.FinishAsync(), "same result again");
        Eq(2, transport.Requests.Count, "one start, one finish");
    }

    // ── 실제 서버와 통합 ──────────────────────────────

    // 실제 시간을 기다리지 않도록 클리어 하한을 0으로 둔다
    private static void NoMinClear(RankingOptions options) => options.MinClearSeconds = 0;

    private static async Task IntegrationVerified()
    {
        var (app, url) = await StartServer(o => { NoMinClear(o); o.RequireRunToken = true; });
        await using (app)
        {
            var transport = new HttpClientTransport();
            var client = new RankingClient(transport, new RealDelay(), new RankingClientOptions { BaseUrl = url });

            var session = new RunTokenSession(client);
            await session.StartAsync();
            string token = await session.FinishAsync();
            True(token != null, "token usable against a local server");

            var submission = RunSubmission.Create("Hero", true, 0.5f, 6, 0, token);
            var first = await client.SubmitRunAsync(submission);
            True(first.IsSuccess, "submit: " + first.Message);
            var again = await client.SubmitRunAsync(submission);
            True(again.IsSuccess && again.Value.IsDuplicate, "retry after the token was consumed");

            var raw = await transport.SendAsync(new HttpRequest("GET", url + "/rankings"), CancellationToken.None);
            True(raw.Body.Contains("\"verified\":true"), "stored as verified: " + raw.Body);
            var top = await client.GetTopAsync(10);
            True(top.IsSuccess && top.Value.Entries.Count == 1, "parser ignores the verified field: " + top.Message);
        }
    }

    private static async Task IntegrationLostFinish()
    {
        var (app, url) = await StartServer(NoMinClear);
        await using (app)
        {
            var options = new RankingClientOptions { BaseUrl = url, BaseDelay = TimeSpan.FromMilliseconds(10) };
            var plain = new RankingClient(new HttpClientTransport(), new RealDelay(), options);
            string token = (await plain.StartRunAsync()).Value;

            var finish = await new RankingClient(new DropFirstResponseTransport(), new RealDelay(), options).FinishRunAsync(token);
            True(finish.IsSuccess, "finish: " + finish.Message);
            Eq(2, finish.Attempts, "attempts");
            True((await plain.SubmitRunAsync(RunSubmission.Create("Hero", true, 0.5f, 6, 0, token))).IsSuccess, "submit");
        }
    }

    private static async Task IntegrationTokenRejected()
    {
        var (app, url) = await StartServer(o => o.RequireRunToken = true);
        await using (app)
        {
            var client = new RankingClient(new HttpClientTransport(), new RealDelay(), new RankingClientOptions { BaseUrl = url });

            var none = await client.SubmitRunAsync(RunSubmission.Create("A", true, 100f, 6, 0));
            Eq("run_token_required", none.ErrorCode, "required");

            string token = (await client.StartRunAsync()).Value;
            var early = await client.SubmitRunAsync(RunSubmission.Create("A", true, 100f, 6, 0, token));
            Eq("run_not_finished", early.ErrorCode, "not finished");

            True((await client.FinishRunAsync(token)).IsSuccess, "finish");
            var liar = await client.SubmitRunAsync(RunSubmission.Create("A", true, 100f, 6, 0, token));
            Eq(RankingFailure.Rejected, liar.Failure, "kind");
            Eq("elapsed_mismatch", liar.ErrorCode, "mismatch");
            Eq(1, liar.Attempts, "not retried");

            var unknown = await client.FinishRunAsync("0000");
            Eq("run_not_found", unknown.ErrorCode, "unknown finish");
        }
    }
}
