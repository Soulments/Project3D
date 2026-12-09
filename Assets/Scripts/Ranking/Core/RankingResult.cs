/// <summary>실패 분류 — UI가 이 값으로 안내 문구와 재시도 버튼 노출을 정한다</summary>
public enum RankingFailure
{
    None,

    /// <summary>서버에 연결하지 못함 (오프라인, DNS 실패, 연결 거부 등) — 재시도 대상</summary>
    Offline,

    /// <summary>시도마다 정한 제한 시간 안에 응답이 없음 — 재시도 대상</summary>
    Timeout,

    /// <summary>서버 오류(5xx) 또는 요청 과다(429) — 재시도 대상, 모두 실패하면 이 값</summary>
    ServerError,

    /// <summary>서버가 요청을 받아들이지 않음(4xx: 검증 실패, ID 충돌 등) — 같은 요청을 다시 보내도 소용없어 재시도하지 않는다</summary>
    Rejected,

    /// <summary>서버가 성공을 응답했지만 본문을 해석할 수 없음 — 재시도하지 않는다</summary>
    InvalidResponse,

    /// <summary>호출한 쪽이 취소함 (씬 전환 등) — 오류가 아니므로 로그를 남기지 않아도 된다</summary>
    Canceled,

    /// <summary>예상하지 못한 예외 — 재시도하지 않는다</summary>
    Unexpected,
}

/// <summary>
/// 호출 결과 — 예외를 던지는 대신 성공/실패를 값으로 돌려줘 UI 흐름이 멈추지 않게 한다
/// </summary>
public sealed class RankingResult<T>
{
    public bool IsSuccess { get; }

    /// <summary>성공했을 때의 값 (실패 시 default)</summary>
    public T Value { get; }

    public RankingFailure Failure { get; }

    /// <summary>사람이 읽는 실패 사유 (로그/디버그용 — 사용자 문구는 Failure로 정한다)</summary>
    public string Message { get; }

    /// <summary>서버가 준 오류 코드(validation_failed 등). 없으면 빈 문자열</summary>
    public string ErrorCode { get; }

    /// <summary>마지막으로 받은 HTTP 상태 코드. 응답을 받지 못했으면 0</summary>
    public int StatusCode { get; }

    /// <summary>실제로 보낸 시도 횟수 (재시도 포함)</summary>
    public int Attempts { get; }

    private RankingResult(bool isSuccess, T value, RankingFailure failure, string message, string errorCode, int statusCode, int attempts)
    {
        IsSuccess = isSuccess;
        Value = value;
        Failure = failure;
        Message = message ?? "";
        ErrorCode = errorCode ?? "";
        StatusCode = statusCode;
        Attempts = attempts;
    }

    public static RankingResult<T> Success(T value, int attempts, int statusCode)
        => new RankingResult<T>(true, value, RankingFailure.None, "", "", statusCode, attempts);

    public static RankingResult<T> Fail(RankingFailure failure, string message, int attempts, int statusCode = 0, string errorCode = "")
        => new RankingResult<T>(false, default(T), failure, message, errorCode, statusCode, attempts);
}
