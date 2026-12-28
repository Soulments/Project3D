namespace RankingServer;

/// <summary>
/// 요청 값 검증 — 형식(누락·범위)과 비정상 값(음수·상한 초과·비정상적으로 빠른 클리어)을 거른다
/// 여기서는 "그럴듯한 값인가"만 확인한다. 서버가 잰 시간과의 비교는 RunSessions가 한다
/// </summary>
public static class RunValidator
{
    private const int RequestIdMinLength = 8;
    private const int RequestIdMaxLength = 64;

    /// <summary>검증에 성공하면 record 초안(Sequence·SubmittedAt은 저장소가 채움)을, 실패하면 필드별 오류를 돌려준다</summary>
    public static bool TryValidate(
        SubmitRunRequest request,
        RankingOptions options,
        out ValidatedRun run,
        out Dictionary<string, string> errors)
    {
        errors = new Dictionary<string, string>();
        run = default!;

        string requestId = request.RequestId ?? "";
        if (requestId.Length < RequestIdMinLength || requestId.Length > RequestIdMaxLength)
            errors["requestId"] = $"길이는 {RequestIdMinLength}~{RequestIdMaxLength}자여야 합니다.";
        else if (!IsIdChar(requestId))
            errors["requestId"] = "영문, 숫자, '-', '_'만 사용할 수 있습니다.";

        string name = (request.PlayerName ?? "").Trim();
        if (name.Length == 0)
            errors["playerName"] = "비어 있을 수 없습니다.";
        else if (name.Length > options.MaxPlayerNameLength)
            errors["playerName"] = $"{options.MaxPlayerNameLength}자 이하여야 합니다.";
        else if (name.Any(char.IsControl))
            errors["playerName"] = "제어 문자는 사용할 수 없습니다.";

        if (request.IsCleared is null)
            errors["isCleared"] = "필수 값입니다.";

        if (request.ElapsedSeconds is not double elapsed)
            errors["elapsedSeconds"] = "필수 값입니다.";
        else if (!double.IsFinite(elapsed))
            errors["elapsedSeconds"] = "유한한 숫자여야 합니다.";
        else if (elapsed < 0)
            errors["elapsedSeconds"] = "음수일 수 없습니다.";
        else if (elapsed > options.MaxElapsedSeconds)
            errors["elapsedSeconds"] = $"{options.MaxElapsedSeconds}초를 넘을 수 없습니다.";
        else if (request.IsCleared == true && elapsed < options.MinClearSeconds)
            errors["elapsedSeconds"] = $"클리어 시간이 {options.MinClearSeconds}초 미만입니다(비정상).";

        if (request.KillCount is not int kills)
            errors["killCount"] = "필수 값입니다.";
        else if (kills < 0 || kills > options.MaxKillCount)
            errors["killCount"] = $"0~{options.MaxKillCount} 범위여야 합니다.";
        else if (request.IsCleared == true && kills < 1)
            errors["killCount"] = "클리어한 판은 처치 수가 1 이상이어야 합니다(보스 포함).";

        if (request.TotalDeaths is not int deaths)
            errors["totalDeaths"] = "필수 값입니다.";
        else if (deaths < 0 || deaths > options.MaxTotalDeaths)
            errors["totalDeaths"] = $"0~{options.MaxTotalDeaths} 범위여야 합니다.";

        if (errors.Count > 0) return false;

        run = new ValidatedRun(requestId, name, request.IsCleared!.Value, request.ElapsedSeconds!.Value, request.KillCount!.Value, request.TotalDeaths!.Value, request.RunToken);
        return true;
    }

    private static bool IsIdChar(string id)
    {
        foreach (char c in id)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!ok) return false;
        }
        return true;
    }
}

/// <summary>검증을 통과한 값 — 멱등 키(RequestId)와 내용 비교의 기준</summary>
public sealed record ValidatedRun(string RequestId, string PlayerName, bool IsCleared, double ElapsedSeconds, int KillCount, int TotalDeaths, string? RunToken);
