using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// 랭킹 서버 클라이언트 — 모든 메서드는 예외를 던지지 않고 RankingResult로 성공/실패를 돌려준다
/// (호출 인자가 null인 프로그래밍 오류만 예외)
/// </summary>
public interface IRankingClient
{
    /// <summary>기록 등록. 재시도해도 submission.RequestId가 같아 서버에서 중복 등록되지 않는다</summary>
    Task<RankingResult<SubmitReceipt>> SubmitRunAsync(RunSubmission submission, CancellationToken cancellationToken = default);

    /// <summary>
    /// 판 시작을 알리고 판 토큰을 받는다. 서버는 이 호출부터 시간을 잰다
    /// 재시도하면 서버에 토큰이 더 생길 수 있지만, 쓰지 않은 토큰은 만료되어 사라진다
    /// </summary>
    Task<RankingResult<string>> StartRunAsync(CancellationToken cancellationToken = default);

    /// <summary>판 종료(클리어·사망)를 알린다. 서버는 처음 받은 끝 시각을 유지하므로 재시도해도 안전하다</summary>
    Task<RankingResult<string>> FinishRunAsync(string runToken, CancellationToken cancellationToken = default);

    /// <summary>상위 top개 조회 (서버 허용 범위 1~100)</summary>
    Task<RankingResult<RankingList>> GetTopAsync(int top, CancellationToken cancellationToken = default);
}
