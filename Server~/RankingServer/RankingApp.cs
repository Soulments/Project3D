using System.Text.Json;

namespace RankingServer;

/// <summary>엔드포인트 구성 — Program.cs와 테스트가 같은 앱을 만들 수 있도록 팩토리로 분리</summary>
public static class RankingApp
{
    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web);

    public static WebApplication Build(string[] args, Action<RankingOptions>? configure = null, TimeProvider? time = null)
    {
        var builder = WebApplication.CreateBuilder(args);

        var options = builder.Configuration.GetSection("Ranking").Get<RankingOptions>() ?? new RankingOptions();
        configure?.Invoke(options);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(time ?? TimeProvider.System);
        builder.Services.AddSingleton<RunSessions>();
        builder.Services.AddSingleton<RunStore>();

        // 엔드포인트가 직접 크기를 검사해 JSON 오류를 돌려주고, Kestrel 한도는 그보다 약간 크게 둔 2차 안전장치
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = options.MaxBodyBytes + 1024);

        WebApplication app = builder.Build();

        app.UseExceptionHandler(handler => handler.Run(async context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new ErrorResponse("internal_error", "서버 내부 오류입니다."));
        }));

        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

        app.MapGet("/rankings", (HttpContext context, RunStore store, RankingOptions opt) =>
        {
            int top = opt.DefaultTop;
            string? raw = context.Request.Query["top"].FirstOrDefault();
            if (raw is not null && (!int.TryParse(raw, out top) || top < 1 || top > opt.MaxTop))
            {
                return Error(StatusCodes.Status422UnprocessableEntity, "validation_failed", "top 값이 올바르지 않습니다.",
                    new Dictionary<string, string> { ["top"] = $"1~{opt.MaxTop} 사이의 정수여야 합니다." });
            }

            var (total, entries) = store.Top(top);
            return Results.Ok(new RankingListResponse(total, entries));
        });

        app.MapPost("/runs/start", (RunSessions sessions) =>
        {
            string? token = sessions.Start();
            // 자리는 만료 시간이 지나야 나므로 재시도 대상(429·503)이 아니라 저장 한도와 같은 507을 쓴다
            return token is null
                ? Error(StatusCodes.Status507InsufficientStorage, "too_many_pending_runs", "대기 중인 판이 한도에 도달했습니다.")
                : Results.Json(new RunTokenResponse(token), statusCode: StatusCodes.Status201Created);
        });

        app.MapPost("/runs/{token}/finish", (string token, RunSessions sessions) =>
            sessions.Finish(token)
                ? Results.Ok(new RunTokenResponse(token))
                : Error(StatusCodes.Status404NotFound, "run_not_found", "없거나 만료되었거나 이미 등록에 쓰인 판입니다."));

        app.MapPost("/runs", async (HttpContext context, RunStore store, RankingOptions opt) =>
        {
            string? contentType = context.Request.ContentType;
            if (contentType is null || !contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                return Error(StatusCodes.Status415UnsupportedMediaType, "unsupported_media_type", "Content-Type은 application/json이어야 합니다.");

            if (context.Request.ContentLength is long declared && declared > opt.MaxBodyBytes)
                return TooLarge(context, opt);

            byte[]? body = await ReadBodyAsync(context.Request.Body, opt.MaxBodyBytes, context.RequestAborted);
            if (body is null) return TooLarge(context, opt);

            SubmitRunRequest? request;
            try
            {
                request = JsonSerializer.Deserialize<SubmitRunRequest>(body, RequestJson);
            }
            catch (JsonException)
            {
                return Error(StatusCodes.Status400BadRequest, "invalid_json", "JSON 형식이 올바르지 않거나 필드 타입이 맞지 않습니다.");
            }
            if (request is null)
                return Error(StatusCodes.Status400BadRequest, "invalid_json", "본문이 비어 있습니다.");

            if (!RunValidator.TryValidate(request, opt, out ValidatedRun run, out Dictionary<string, string> errors))
                return Error(StatusCodes.Status422UnprocessableEntity, "validation_failed", "요청 값이 올바르지 않습니다.", errors);

            AddResult result = store.TryAdd(run);
            return result.Status switch
            {
                AddStatus.Added => Results.Json(new SubmitRunResponse(run.RequestId, result.Rank, result.TotalRanked, false), statusCode: StatusCodes.Status201Created),
                AddStatus.Duplicate => Results.Json(new SubmitRunResponse(run.RequestId, result.Rank, result.TotalRanked, true), statusCode: StatusCodes.Status200OK),
                AddStatus.Conflict => Error(StatusCodes.Status409Conflict, "request_id_conflict", "같은 requestId로 다른 내용이 이미 등록되어 있습니다."),
                AddStatus.TokenRequired => Error(StatusCodes.Status422UnprocessableEntity, "run_token_required", "runToken이 필요합니다."),
                AddStatus.TokenInvalid => Error(StatusCodes.Status422UnprocessableEntity, "run_token_invalid", "없거나 만료되었거나 이미 사용한 runToken입니다."),
                AddStatus.RunNotFinished => Error(StatusCodes.Status422UnprocessableEntity, "run_not_finished", "종료 호출이 없는 판입니다."),
                AddStatus.ElapsedMismatch => Error(StatusCodes.Status422UnprocessableEntity, "elapsed_mismatch", "elapsedSeconds가 서버가 잰 시간과 맞지 않습니다."),
                // 재시도해도 소용없는 상태이므로 재시도 대상인 503이 아니라 507을 쓴다
                _ => Error(StatusCodes.Status507InsufficientStorage, "store_full", "저장 한도에 도달했습니다."),
            };
        });

        return app;
    }

    /// <summary>한도를 넘으면 null — Content-Length가 없거나(chunked) 거짓이어도 실제 읽은 바이트로 판단한다</summary>
    private static async Task<byte[]?> ReadBodyAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[512];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > maxBytes) return null;
                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            // chunked 전송은 Kestrel 한도가 먼저 걸릴 수 있다 — 전역 핸들러가 500으로 바꾸지 않도록 같은 413으로 처리
            return null;
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// 본문을 끝까지 읽지 않고 거절하므로 연결을 닫는다고 알린다.
    /// 알리지 않으면 클라이언트가 곧 끊길 연결을 재사용해 다음 요청이 실패할 수 있다
    /// </summary>
    private static IResult TooLarge(HttpContext context, RankingOptions opt)
    {
        context.Response.Headers.Connection = "close";
        return Error(StatusCodes.Status413PayloadTooLarge, "payload_too_large", $"본문은 {opt.MaxBodyBytes}바이트 이하여야 합니다.");
    }

    private static IResult Error(int status, string code, string message, IReadOnlyDictionary<string, string>? fields = null)
        => Results.Json(new ErrorResponse(code, message, fields), statusCode: status);
}
