using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace RankingServer.Tests;

/// <summary>
/// 콘솔 어서션 방식 API 테스트 — 외부 테스트 프레임워크 없이, 실제 Kestrel을 임의 포트로 띄우고 HttpClient로 호출한다
/// 실행: dotnet run --project RankingServer.Tests
/// </summary>
public static class TestMain
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    public static async Task<int> Main()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "ranking-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            await Run("health returns ok", Health);
            await Run("valid cleared run is created with rank", ValidRunCreated);
            await Run("duplicate requestId with same payload is idempotent", DuplicateIsIdempotent);
            await Run("same requestId with different payload conflicts", ConflictOnDifferentPayload);
            await Run("validation rejects abnormal values", ValidationRejects);
            await Run("minimum clear time applies only to cleared runs", MinClearTimeOnlyForCleared);
            await Run("malformed json, wrong types, media type and size limits", PayloadChecks);
            await Run("rankings are ordered and tie-broken", RankingOrder);
            await Run("rankings top parameter is validated", TopParameter);
            await Run("failed runs are stored but not ranked", FailedRunNotRanked);
            await Run("parallel duplicate requests register once", ParallelDuplicates);
            await Run("store limit returns 507", StoreFull);
            await Run("records survive restart and tolerate a corrupt line", () => Persistence(tmp));

            // 판 토큰 (서버가 잰 시간)
            await Run("start issues distinct unguessable-looking tokens", StartIssuesTokens);
            await Run("honest run is verified and marked", HonestRunVerified);
            await Run("elapsed time must match the server measurement within tolerance", ElapsedMismatch);
            await Run("server time uses the monotonic clock, not wall clock", MonotonicClock);
            await Run("second finish keeps the first end time", FinishTwice);
            await Run("submit without finish is rejected and can be completed later", NotFinished);
            await Run("unknown token is rejected", UnknownToken);
            await Run("token is consumed once, same request retry stays 200", TokenConsumedOnce);
            await Run("parallel submits with one token register exactly once", ParallelSameToken);
            await Run("expired token is rejected", ExpiredToken);
            await Run("pending run limit returns 507 and expired runs free the slots", PendingLimit);
            await Run("RequireRunToken=false accepts tokenless runs as unverified", TokenOptional);
            await Run("RequireRunToken=true rejects tokenless runs", TokenRequired);
            await Run("full store does not consume the token", StoreFullKeepsToken);
            await Run("verified flag survives restart, old lines load as unverified", () => VerifiedPersistence(tmp));
        }
        finally
        {
            try { Directory.Delete(tmp, recursive: true); } catch { /* 임시 폴더 정리 실패는 무시 */ }
        }

        Console.WriteLine();
        Console.WriteLine($"passed: {_passed}, failed: {Failures.Count}");
        foreach (string f in Failures) Console.WriteLine("  FAIL " + f);
        return Failures.Count == 0 ? 0 : 1;
    }

    // ── 테스트 본문 ─────────────────────────────────────

    private static async Task Health()
    {
        await using var server = await TestServer.StartAsync();
        var res = await server.Http.GetAsync("/health");
        Eq(HttpStatusCode.OK, res.StatusCode, "status");
        Eq("ok", (await Json(res)).GetProperty("status").GetString(), "body");
    }

    private static async Task ValidRunCreated()
    {
        await using var server = await TestServer.StartAsync();
        var res = await server.Post(Body(id: "id-valid-0001", name: "Hero", elapsed: 120.5f, kills: 6));
        Eq(HttpStatusCode.Created, res.StatusCode, "status");
        var json = await Json(res);
        Eq("id-valid-0001", json.GetProperty("requestId").GetString(), "requestId");
        Eq(1, json.GetProperty("rank").GetInt32(), "rank");
        Eq(false, json.GetProperty("duplicate").GetBoolean(), "duplicate");
    }

    private static async Task DuplicateIsIdempotent()
    {
        await using var server = await TestServer.StartAsync();
        string body = Body(id: "id-dup-000001", name: "Hero", elapsed: 90f, kills: 6);
        var first = await server.Post(body);
        var second = await server.Post(body);
        Eq(HttpStatusCode.Created, first.StatusCode, "first status");
        Eq(HttpStatusCode.OK, second.StatusCode, "second status");
        var json = await Json(second);
        Eq(true, json.GetProperty("duplicate").GetBoolean(), "duplicate flag");
        Eq(1, json.GetProperty("rank").GetInt32(), "rank unchanged");

        var list = await Json(await server.Http.GetAsync("/rankings"));
        Eq(1, list.GetProperty("totalRanked").GetInt32(), "no double registration");
        Eq(1, list.GetProperty("entries").GetArrayLength(), "entries");
    }

    private static async Task ConflictOnDifferentPayload()
    {
        await using var server = await TestServer.StartAsync();
        await server.Post(Body(id: "id-conflict-1", name: "Hero", elapsed: 90f, kills: 6));
        var res = await server.Post(Body(id: "id-conflict-1", name: "Hero", elapsed: 60f, kills: 6));
        Eq(HttpStatusCode.Conflict, res.StatusCode, "status");
        Eq("request_id_conflict", (await Json(res)).GetProperty("error").GetString(), "error code");

        var list = await Json(await server.Http.GetAsync("/rankings"));
        Eq(90.0, list.GetProperty("entries")[0].GetProperty("elapsedSeconds").GetDouble(), "original record kept");
    }

    private static async Task ValidationRejects()
    {
        await using var server = await TestServer.StartAsync();

        // (설명, 본문, 오류가 나야 하는 필드)
        var cases = new (string Name, string Body, string Field)[]
        {
            ("negative time", Body(elapsed: -1f), "elapsedSeconds"),
            ("over max time", Body(elapsed: 3600.5f), "elapsedSeconds"),
            ("negative kills", Body(kills: -1), "killCount"),
            ("kills over max", Body(kills: 1001), "killCount"),
            ("negative deaths", Body(deaths: -1), "totalDeaths"),
            ("cleared with zero kills", Body(kills: 0), "killCount"),
            ("empty name", Body(name: "   "), "playerName"),
            ("name too long", Body(name: new string('가', 17)), "playerName"),
            ("name with control char", Body(name: "a\\u0007b"), "playerName"),
            ("short requestId", Body(id: "abc"), "requestId"),
            ("requestId with bad chars", Body(id: "id with space!!"), "requestId"),
            ("missing elapsedSeconds", "{\"requestId\":\"id-missing-001\",\"playerName\":\"A\",\"isCleared\":true,\"killCount\":6,\"totalDeaths\":0}", "elapsedSeconds"),
            ("missing isCleared", "{\"requestId\":\"id-missing-002\",\"playerName\":\"A\",\"elapsedSeconds\":50,\"killCount\":6,\"totalDeaths\":0}", "isCleared"),
        };

        foreach (var c in cases)
        {
            var res = await server.Post(c.Body);
            Eq(HttpStatusCode.UnprocessableEntity, res.StatusCode, c.Name + " status");
            var json = await Json(res);
            Eq("validation_failed", json.GetProperty("error").GetString(), c.Name + " code");
            True(json.GetProperty("fields").TryGetProperty(c.Field, out _), c.Name + " reports field " + c.Field);
        }

        var list = await Json(await server.Http.GetAsync("/rankings"));
        Eq(0, list.GetProperty("totalRanked").GetInt32(), "nothing registered");
    }

    private static async Task MinClearTimeOnlyForCleared()
    {
        await using var server = await TestServer.StartAsync();
        var fast = await server.Post(Body(id: "id-fast-00001", elapsed: 1f, cleared: true));
        Eq(HttpStatusCode.UnprocessableEntity, fast.StatusCode, "cleared in 1s rejected");
        // 사망 판은 짧아도 정상(시작하자마자 죽을 수 있음)
        var earlyDeath = await server.Post(Body(id: "id-death-0001", elapsed: 1f, cleared: false, kills: 0));
        Eq(HttpStatusCode.Created, earlyDeath.StatusCode, "early death accepted");
    }

    private static async Task PayloadChecks()
    {
        await using var server = await TestServer.StartAsync();

        var badJson = await server.PostRaw("{not json", "application/json");
        Eq(HttpStatusCode.BadRequest, badJson.StatusCode, "malformed json");

        var empty = await server.PostRaw("", "application/json");
        Eq(HttpStatusCode.BadRequest, empty.StatusCode, "empty body");

        var nullBody = await server.PostRaw("null", "application/json");
        Eq(HttpStatusCode.BadRequest, nullBody.StatusCode, "null body");

        var stringForNumber = await server.PostRaw(
            "{\"requestId\":\"id-type-00001\",\"playerName\":\"A\",\"isCleared\":true,\"elapsedSeconds\":\"fast\",\"killCount\":6,\"totalDeaths\":0}", "application/json");
        Eq(HttpStatusCode.BadRequest, stringForNumber.StatusCode, "string where number expected");

        var fractionalKills = await server.PostRaw(
            "{\"requestId\":\"id-type-00002\",\"playerName\":\"A\",\"isCleared\":true,\"elapsedSeconds\":50,\"killCount\":1.5,\"totalDeaths\":0}", "application/json");
        Eq(HttpStatusCode.BadRequest, fractionalKills.StatusCode, "fractional int");

        var wrongType = await server.PostRaw(Body(), "text/plain");
        Eq(HttpStatusCode.UnsupportedMediaType, wrongType.StatusCode, "wrong content-type");

        // Content-Length가 한도를 넘는 경우
        string big = Body(name: "A") + new string(' ', 4096);
        var tooLarge = await server.PostRaw(big, "application/json");
        Eq(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode, "content-length over limit");
        Eq("payload_too_large", (await Json(tooLarge)).GetProperty("error").GetString(), "413 error code");

        // Content-Length가 없는 chunked 전송도 실제 읽은 바이트로 막는다
        var chunked = new HttpRequestMessage(HttpMethod.Post, "/runs") { Content = new ChunkedContent(Encoding.UTF8.GetBytes(big)) };
        chunked.Headers.TransferEncodingChunked = true;
        var chunkedRes = await server.Http.SendAsync(chunked);
        Eq(HttpStatusCode.RequestEntityTooLarge, chunkedRes.StatusCode, "chunked over limit");

        var list = await Json(await server.Http.GetAsync("/rankings"));
        Eq(0, list.GetProperty("totalRanked").GetInt32(), "nothing registered");
    }

    private static async Task RankingOrder()
    {
        await using var server = await TestServer.StartAsync();
        await server.Post(Body(id: "id-order-0001", name: "Slow", elapsed: 200f, kills: 6));
        await server.Post(Body(id: "id-order-0002", name: "Fast", elapsed: 80f, kills: 6));
        await server.Post(Body(id: "id-order-0003", name: "TieMoreKills", elapsed: 120f, kills: 9));
        await server.Post(Body(id: "id-order-0004", name: "TieFewKills", elapsed: 120f, kills: 6));
        await server.Post(Body(id: "id-order-0005", name: "TieEarlier", elapsed: 150f, kills: 6));
        await server.Post(Body(id: "id-order-0006", name: "TieLater", elapsed: 150f, kills: 6));

        var list = await Json(await server.Http.GetAsync("/rankings?top=100"));
        string[] names = list.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("playerName").GetString()!).ToArray();
        Eq("Fast,TieMoreKills,TieFewKills,TieEarlier,TieLater,Slow", string.Join(",", names), "order");
        int[] ranks = list.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("rank").GetInt32()).ToArray();
        Eq("1,2,3,4,5,6", string.Join(",", ranks), "ranks are 1..n");
    }

    private static async Task TopParameter()
    {
        await using var server = await TestServer.StartAsync();
        for (int i = 0; i < 12; i++)
            await server.Post(Body(id: $"id-top-{i:00000}", name: $"P{i}", elapsed: 60f + i, kills: 6));

        var byDefault = await Json(await server.Http.GetAsync("/rankings"));
        Eq(10, byDefault.GetProperty("entries").GetArrayLength(), "default top is 10");
        Eq(12, byDefault.GetProperty("totalRanked").GetInt32(), "total counts all ranked");

        var three = await Json(await server.Http.GetAsync("/rankings?top=3"));
        Eq(3, three.GetProperty("entries").GetArrayLength(), "top=3");

        foreach (string bad in new[] { "0", "-1", "101", "abc", "1.5", "" })
        {
            var res = await server.Http.GetAsync("/rankings?top=" + bad);
            Eq(HttpStatusCode.UnprocessableEntity, res.StatusCode, $"top={bad}");
        }
    }

    private static async Task FailedRunNotRanked()
    {
        await using var server = await TestServer.StartAsync();
        var res = await server.Post(Body(id: "id-failed-001", cleared: false, elapsed: 30f, kills: 2));
        Eq(HttpStatusCode.Created, res.StatusCode, "status");
        True((await Json(res)).GetProperty("rank").ValueKind == JsonValueKind.Null, "rank is null");

        var list = await Json(await server.Http.GetAsync("/rankings"));
        Eq(0, list.GetProperty("totalRanked").GetInt32(), "not in ranking");
    }

    private static async Task ParallelDuplicates()
    {
        await using var server = await TestServer.StartAsync();
        string body = Body(id: "id-parallel-01", elapsed: 100f);
        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => server.Post(body)));
        Eq(1, results.Count(r => r.StatusCode == HttpStatusCode.Created), "exactly one 201");
        Eq(39, results.Count(r => r.StatusCode == HttpStatusCode.OK), "others 200");

        var list = await Json(await server.Http.GetAsync("/rankings?top=100"));
        Eq(1, list.GetProperty("totalRanked").GetInt32(), "one record");

        // 서로 다른 ID 병렬 등록은 모두 들어가고 순위가 겹치지 않는다
        var many = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => server.Post(Body(id: $"id-par-many-{i:000}", name: $"P{i}", elapsed: 50f + i))));
        True(many.All(r => r.StatusCode == HttpStatusCode.Created), "all created");
        var all = await Json(await server.Http.GetAsync("/rankings?top=100"));
        Eq(61, all.GetProperty("totalRanked").GetInt32(), "total");
        int distinctRanks = all.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("rank").GetInt32()).Distinct().Count();
        Eq(61, distinctRanks, "unique ranks");
    }

    private static async Task StoreFull()
    {
        await using var server = await TestServer.StartAsync(o => o.MaxStoredRuns = 2);
        Eq(HttpStatusCode.Created, (await server.Post(Body(id: "id-full-00001"))).StatusCode, "1st");
        Eq(HttpStatusCode.Created, (await server.Post(Body(id: "id-full-00002"))).StatusCode, "2nd");
        var third = await server.Post(Body(id: "id-full-00003"));
        Eq(HttpStatusCode.InsufficientStorage, third.StatusCode, "3rd");
        // 이미 등록된 요청의 재시도는 한도와 무관하게 성공해야 한다
        Eq(HttpStatusCode.OK, (await server.Post(Body(id: "id-full-00001"))).StatusCode, "retry of stored request still ok");
    }

    private static async Task Persistence(string tmp)
    {
        string path = Path.Combine(tmp, "runs.jsonl");

        await using (var first = await TestServer.StartAsync(o => o.StorePath = path))
        {
            await first.Post(Body(id: "id-persist-001", name: "A", elapsed: 100f));
            await first.Post(Body(id: "id-persist-002", name: "B", elapsed: 80f));
        }

        // 비정상 종료로 마지막 줄이 잘린 상황을 흉내 낸다
        await File.AppendAllTextAsync(path, "{\"requestId\":\"id-persist-003\",\"playerNa");

        await using (var second = await TestServer.StartAsync(o => o.StorePath = path))
        {
            var list = await Json(await second.Http.GetAsync("/rankings"));
            Eq(2, list.GetProperty("totalRanked").GetInt32(), "restored records");
            Eq("B", list.GetProperty("entries")[0].GetProperty("playerName").GetString(), "order restored");

            // 재시작 후에도 같은 요청 ID는 중복으로 처리된다
            var dup = await second.Post(Body(id: "id-persist-001", name: "A", elapsed: 100f));
            Eq(HttpStatusCode.OK, dup.StatusCode, "duplicate after restart");

            // 새 기록은 이어서 저장되고 순위에 반영된다
            var fresh = await second.Post(Body(id: "id-persist-004", name: "C", elapsed: 70f));
            Eq(HttpStatusCode.Created, fresh.StatusCode, "new record after restart");
            Eq(1, (await Json(fresh)).GetProperty("rank").GetInt32(), "new best rank");
        }
    }

    // ── 판 토큰 ──────────────────────────────────────

    private static async Task StartIssuesTokens()
    {
        await using var server = await TestServer.StartAsync();
        var res = await server.Http.PostAsync("/runs/start", null);
        Eq(HttpStatusCode.Created, res.StatusCode, "status");
        string first = (await Json(res)).GetProperty("runToken").GetString()!;
        string second = await server.StartRun();
        Eq(32, first.Length, "128-bit hex");
        True(first != second, "tokens differ");
    }

    private static async Task HonestRunVerified()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(time: time);
        string token = await server.PlayRun(time, 100);
        time.Advance(60); // 이름 입력 시간은 판 시간에 들어가지 않는다

        var res = await server.Post(Body(elapsed: 100f, token: token));
        Eq(HttpStatusCode.Created, res.StatusCode, "status");
        var list = await Json(await server.Http.GetAsync("/rankings"));
        Eq(true, list.GetProperty("entries")[0].GetProperty("verified").GetBoolean(), "verified");
    }

    private static async Task ElapsedMismatch()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(time: time);

        // 시작 직후 끝내고 긴 시간 주장
        string instant = await server.PlayRun(time, 0);
        await ExpectError(await server.Post(Body(id: "id-long-claim", elapsed: 100f, token: instant)), "elapsed_mismatch", "instant run claiming 100s");
        // MinClearSeconds 이상인 값도 기다리지 않으면 통과하지 못한다
        await ExpectError(await server.Post(Body(id: "id-min-claim0", elapsed: 5f, token: instant)), "elapsed_mismatch", "instant run claiming 5s");

        // 오래 걸린 판에서 짧은 시간 주장
        string slow = await server.PlayRun(time, 100);
        await ExpectError(await server.Post(Body(id: "id-short-claim", elapsed: 50f, token: slow)), "elapsed_mismatch", "100s run claiming 50s");
        await ExpectError(await server.Post(Body(id: "id-below-tol0", elapsed: 97.5f, token: slow)), "elapsed_mismatch", "2.5s below");
        await ExpectError(await server.Post(Body(id: "id-above-tol0", elapsed: 102.5f, token: slow)), "elapsed_mismatch", "2.5s above");

        // 거절은 토큰을 소비하지 않고, 허용 오차 경계는 통과한다
        Eq(HttpStatusCode.Created, (await server.Post(Body(id: "id-edge-low00", elapsed: 98f, token: slow))).StatusCode, "2s below");
        string other = await server.PlayRun(time, 100);
        Eq(HttpStatusCode.Created, (await server.Post(Body(id: "id-edge-high0", elapsed: 102f, token: other))).StatusCode, "2s above");
    }

    private static async Task MonotonicClock()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(time: time);
        string token = await server.StartRun();
        time.ShiftWallClock(3600); // 판 도중 서버의 벽시계가 바뀜 (NTP 보정, 수동 변경)
        time.Advance(100);
        await server.FinishRun(token);
        Eq(HttpStatusCode.Created, (await server.Post(Body(elapsed: 100f, token: token))).StatusCode, "wall clock jump ignored");
    }

    private static async Task FinishTwice()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(time: time);
        string token = await server.PlayRun(time, 100);
        time.Advance(30);
        Eq(HttpStatusCode.OK, (await server.Finish(token)).StatusCode, "second finish succeeds");
        await ExpectError(await server.Post(Body(id: "id-late-end-1", elapsed: 130f, token: token)), "elapsed_mismatch", "later end is ignored");
        Eq(HttpStatusCode.Created, (await server.Post(Body(id: "id-first-end1", elapsed: 100f, token: token))).StatusCode, "first end kept");
    }

    private static async Task NotFinished()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(time: time);
        string token = await server.StartRun();
        time.Advance(100);
        await ExpectError(await server.Post(Body(elapsed: 100f, token: token)), "run_not_finished", "no finish call");
        await server.FinishRun(token);
        Eq(HttpStatusCode.Created, (await server.Post(Body(elapsed: 100f, token: token))).StatusCode, "after finish");
    }

    private static async Task UnknownToken()
    {
        await using var server = await TestServer.StartAsync();
        foreach (string bad in new[] { "0123456789abcdef0123456789abcdef", "" })
            await ExpectError(await server.Post(Body(token: bad)), "run_token_invalid", $"token <{bad}>");

        var finish = await server.Finish("0123456789abcdef0123456789abcdef");
        Eq(HttpStatusCode.NotFound, finish.StatusCode, "finish unknown");
        Eq("run_not_found", (await Json(finish)).GetProperty("error").GetString(), "finish error code");
    }

    private static async Task TokenConsumedOnce()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(time: time);
        string token = await server.PlayRun(time, 100);
        string body = Body(id: "id-consume-01", elapsed: 100f, token: token);

        Eq(HttpStatusCode.Created, (await server.Post(body)).StatusCode, "first");
        var retry = await server.Post(body);
        Eq(HttpStatusCode.OK, retry.StatusCode, "retry after consume");
        Eq(true, (await Json(retry)).GetProperty("duplicate").GetBoolean(), "duplicate");

        await ExpectError(await server.Post(Body(id: "id-consume-02", elapsed: 100f, token: token)), "run_token_invalid", "reuse with another requestId");
        Eq(HttpStatusCode.NotFound, (await server.Finish(token)).StatusCode, "finish after consume");

        var list = await Json(await server.Http.GetAsync("/rankings"));
        Eq(1, list.GetProperty("totalRanked").GetInt32(), "one record");
    }

    private static async Task ParallelSameToken()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(time: time);
        string token = await server.PlayRun(time, 100);

        // 첫 요청을 토큰 검사와 소비 사이에 붙잡아 두고 다른 요청이 그 틈에 들어오는지 본다
        // lock이 있으면 아무도 못 들어와 500ms 뒤 혼자 진행하고, 없으면 두 번째가 들어와 둘 다 등록된다
        int entered = 0;
        using var second = new ManualResetEventSlim();
        time.OnUtcNow = () =>
        {
            if (Interlocked.Increment(ref entered) == 1) second.Wait(TimeSpan.FromMilliseconds(500));
            else second.Set();
        };

        var results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(i => server.Post(Body(id: $"id-race-{i:00000}", elapsed: 100f, token: token))));
        time.OnUtcNow = null;

        Eq(1, results.Count(r => r.StatusCode == HttpStatusCode.Created), "exactly one 201");
        Eq(19, results.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity), "others 422");
        var list = await Json(await server.Http.GetAsync("/rankings?top=100"));
        Eq(1, list.GetProperty("totalRanked").GetInt32(), "one record");
    }

    private static async Task ExpiredToken()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(o => o.PendingRunTtlSeconds = 200, time);
        string finished = await server.PlayRun(time, 100);
        string running = await server.StartRun();
        time.Advance(200);

        await ExpectError(await server.Post(Body(elapsed: 100f, token: finished)), "run_token_invalid", "expired after finish");
        Eq(HttpStatusCode.NotFound, (await server.Finish(running)).StatusCode, "finish after expiry");
    }

    private static async Task PendingLimit()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(o => { o.MaxPendingRuns = 2; o.PendingRunTtlSeconds = 200; }, time);
        await server.StartRun();
        time.Advance(100);
        string second = await server.StartRun();

        var full = await server.Http.PostAsync("/runs/start", null);
        Eq(HttpStatusCode.InsufficientStorage, full.StatusCode, "over limit");
        Eq("too_many_pending_runs", (await Json(full)).GetProperty("error").GetString(), "code");

        time.Advance(100); // 첫 판만 만료
        Eq(HttpStatusCode.Created, (await server.Http.PostAsync("/runs/start", null)).StatusCode, "expired slot reused");
        Eq(HttpStatusCode.InsufficientStorage, (await server.Http.PostAsync("/runs/start", null)).StatusCode, "full again");

        // 등록에 성공하면 자리가 난다
        await server.FinishRun(second);
        Eq(HttpStatusCode.Created, (await server.Post(Body(elapsed: 100f, token: second))).StatusCode, "submit");
        Eq(HttpStatusCode.Created, (await server.Http.PostAsync("/runs/start", null)).StatusCode, "consumed slot reused");
    }

    private static async Task TokenOptional()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(time: time);
        Eq(HttpStatusCode.Created, (await server.Post(Body(id: "id-plain-0001", name: "Plain", elapsed: 100f))).StatusCode, "no token");
        // 토큰을 보냈으면 옵션이 꺼져 있어도 검사한다
        string token = await server.PlayRun(time, 100);
        await ExpectError(await server.Post(Body(id: "id-liar-00001", elapsed: 10f, token: token)), "elapsed_mismatch", "token is still checked");

        var list = await Json(await server.Http.GetAsync("/rankings"));
        Eq(false, list.GetProperty("entries")[0].GetProperty("verified").GetBoolean(), "unverified");
    }

    private static async Task TokenRequired()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(o => o.RequireRunToken = true, time);
        await ExpectError(await server.Post(Body()), "run_token_required", "no token");

        string token = await server.PlayRun(time, 100);
        string body = Body(id: "id-required-1", elapsed: 100f, token: token);
        Eq(HttpStatusCode.Created, (await server.Post(body)).StatusCode, "with token");
        Eq(HttpStatusCode.OK, (await server.Post(body)).StatusCode, "retry");
    }

    private static async Task StoreFullKeepsToken()
    {
        var time = new FakeTime();
        await using var server = await TestServer.StartAsync(o => o.MaxStoredRuns = 0, time);
        string token = await server.PlayRun(time, 100);
        Eq(HttpStatusCode.InsufficientStorage, (await server.Post(Body(elapsed: 100f, token: token))).StatusCode, "full");
        Eq(HttpStatusCode.OK, (await server.Finish(token)).StatusCode, "token still pending");
    }

    private static async Task VerifiedPersistence(string tmp)
    {
        string path = Path.Combine(tmp, "verified.jsonl");
        // verified 필드가 생기기 전에 저장한 줄
        await File.WriteAllTextAsync(path,
            "{\"requestId\":\"id-old-000001\",\"playerName\":\"Old\",\"isCleared\":true,\"elapsedSeconds\":90,\"killCount\":6,\"totalDeaths\":0,\"submittedAt\":\"2026-12-01T00:00:00+00:00\",\"sequence\":1}\n");

        var time = new FakeTime();
        await using (var first = await TestServer.StartAsync(o => o.StorePath = path, time))
        {
            string token = await first.PlayRun(time, 100);
            Eq(HttpStatusCode.Created, (await first.Post(Body(id: "id-new-000001", name: "New", elapsed: 100f, token: token))).StatusCode, "new");
        }

        await using (var second = await TestServer.StartAsync(o => o.StorePath = path, time))
        {
            var entries = (await Json(await second.Http.GetAsync("/rankings"))).GetProperty("entries");
            Eq(false, entries[0].GetProperty("verified").GetBoolean(), "old line");
            Eq(true, entries[1].GetProperty("verified").GetBoolean(), "verified restored");
        }
    }

    // ── 보조 ─────────────────────────────────────────

    private static async Task ExpectError(HttpResponseMessage res, string code, string what)
    {
        Eq(HttpStatusCode.UnprocessableEntity, res.StatusCode, what + " status");
        Eq(code, (await Json(res)).GetProperty("error").GetString(), what + " code");
    }

    /// <summary>기본값이 모두 유효한 요청 본문 — 테스트마다 바꿀 값만 넘긴다. 이스케이프가 필요한 name은 JSON 문자열 그대로 넣는다</summary>
    private static string Body(string id = "id-default-0001", string name = "Hero", float elapsed = 100f, int kills = 6, int deaths = 0, bool cleared = true, string? token = null)
        => "{" +
           (token is null ? "" : $"\"runToken\":\"{token}\",") +
           $"\"requestId\":\"{id}\",\"playerName\":\"{name}\",\"isCleared\":{(cleared ? "true" : "false")}," +
           $"\"elapsedSeconds\":{elapsed.ToString("R", System.Globalization.CultureInfo.InvariantCulture)},\"killCount\":{kills},\"totalDeaths\":{deaths}" +
           "}";

    private static async Task<JsonElement> Json(HttpResponseMessage res)
        => (await res.Content.ReadFromJsonAsync<JsonElement>());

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
}

/// <summary>실제 Kestrel을 임의 포트(127.0.0.1:0)로 띄우는 테스트 서버</summary>
internal sealed class TestServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    public HttpClient Http { get; }

    private TestServer(WebApplication app, HttpClient http) { _app = app; Http = http; }

    public static async Task<TestServer> StartAsync(Action<RankingOptions>? configure = null, TimeProvider? time = null)
    {
        WebApplication app = RankingApp.Build(new[] { "--urls", "http://127.0.0.1:0", "--Logging:LogLevel:Default=Warning" }, configure, time);
        await app.StartAsync();
        string address = app.Urls.First();
        return new TestServer(app, new HttpClient { BaseAddress = new Uri(address) });
    }

    public Task<HttpResponseMessage> Post(string json) => PostRaw(json, "application/json");

    public Task<HttpResponseMessage> PostRaw(string body, string contentType)
        => Http.PostAsync("/runs", new StringContent(body, Encoding.UTF8, contentType));

    public async Task<string> StartRun()
    {
        var res = await Http.PostAsync("/runs/start", null);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("runToken").GetString()!;
    }

    public Task<HttpResponseMessage> Finish(string token) => Http.PostAsync($"/runs/{token}/finish", null);

    public async Task FinishRun(string token) => (await Finish(token)).EnsureSuccessStatusCode();

    /// <summary>시작 → seconds초 경과 → 종료까지 진행한 판의 토큰</summary>
    public async Task<string> PlayRun(FakeTime time, double seconds)
    {
        string token = await StartRun();
        time.Advance(seconds);
        await FinishRun(token);
        return token;
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>Content-Length 없이 스트리밍으로 보내는 본문 — chunked 전송 한도 검사용</summary>
internal sealed class ChunkedContent : HttpContent
{
    private readonly byte[] _bytes;

    public ChunkedContent(byte[] bytes)
    {
        _bytes = bytes;
        Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => stream.WriteAsync(_bytes, 0, _bytes.Length);

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}
