using System.Threading;
using Cysharp.Threading.Tasks;

/// <summary>
/// 게임 코드가 쓰는 랭킹 진입점 — ServiceLocator로 조회하고 UniTask로 await한다
/// RunResult(게임 타입)를 전송용 RunSubmission으로 바꾸는 일과 요청 ID 보존을 맡고, 나머지는 IRankingClient(코어)에 위임한다
///
/// 사용 예 (결과 씬 연결은 별도 작업):
///   if (ServiceLocator.TryGet(out RankingService ranking))
///   {
///       var result = await ranking.SubmitAsync(session.LastResult, "Player", token);
///       if (!result.IsSuccess) { /* result.Failure로 안내 문구 결정 — 흐름은 계속 진행 */ }
///   }
/// </summary>
public class RankingService
{
    private readonly IRankingClient _client;

    // 같은 결과를 같은 이름으로 다시 보낼 때(RETRY 버튼 등) 같은 요청 ID를 쓰기 위한 캐시
    private RunResult _lastResult;
    private string _lastPlayerName;
    private RunSubmission _lastSubmission;

    public RankingService(IRankingClient client)
        => _client = client;

    /// <summary>앱 시작 시 기본 설정(localhost:5080)으로 등록 — SceneLoader와 같은 방식. 서버 주소를 바꾸려면 Configure를 호출한다</summary>
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void RegisterPersistentService()
        => Configure(new RankingClientOptions());

    /// <summary>설정을 바꿔 서비스를 다시 등록한다 (서버 주소, 타임아웃, 재시도 횟수 등)</summary>
    public static void Configure(RankingClientOptions options)
    {
        var client = new RankingClient(new UnityWebRequestTransport(), new UniTaskDelay(), options);
        ServiceLocator.Register(new RankingService(client));
    }

    /// <summary>
    /// 결과 등록 — 실패해도 예외 없이 RankingResult로 돌려준다. 네트워크 요청이 끝나길 기다릴 수도, Forget 할 수도 있다
    /// 같은 result와 playerName으로 다시 호출하면 같은 요청 ID를 쓰므로 서버에서 중복 등록되지 않는다
    /// </summary>
    public UniTask<RankingResult<SubmitReceipt>> SubmitAsync(RunResult result, string playerName, CancellationToken cancellationToken = default)
    {
        if (result == null)
            return UniTask.FromResult(RankingResult<SubmitReceipt>.Fail(RankingFailure.Rejected, "RunResult가 null입니다.", 0));

        if (!ReferenceEquals(result, _lastResult) || playerName != _lastPlayerName)
        {
            _lastResult = result;
            _lastPlayerName = playerName;
            _lastSubmission = RunSubmission.Create(playerName ?? "", result.IsCleared, result.ElapsedSeconds, result.KillCount, result.TotalDeaths);
        }

        return _client.SubmitRunAsync(_lastSubmission, cancellationToken).AsUniTask();
    }

    /// <summary>상위 top개 조회</summary>
    public UniTask<RankingResult<RankingList>> GetTopAsync(int top = 10, CancellationToken cancellationToken = default)
        => _client.GetTopAsync(top, cancellationToken).AsUniTask();
}
