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

    /// <summary>상위 top개 조회 (서버 허용 범위 1~100)</summary>
    Task<RankingResult<RankingList>> GetTopAsync(int top, CancellationToken cancellationToken = default);
}
