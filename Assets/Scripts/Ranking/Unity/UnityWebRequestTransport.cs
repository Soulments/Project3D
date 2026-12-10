using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using UnityEngine.Networking;

/// <summary>
/// IHttpTransport의 UnityWebRequest 구현 — 얇은 어댑터. 재시도·타임아웃·실패 분류는 RankingClient(코어)가 맡는다
/// 응답을 받으면 4xx/5xx도 HttpResponse로 돌려주고, 연결 실패 등 응답이 없을 때만 HttpTransportException을 던진다
/// 취소 토큰이 취소되면 UniTask가 요청을 중단(Abort)하고 OperationCanceledException으로 끝난다
/// </summary>
public sealed class UnityWebRequestTransport : IHttpTransport
{
    // 코어의 시도당 타임아웃보다 길게 잡은 최후 방어선 — 취소가 어떤 이유로 동작하지 않아도 요청이 영원히 남지 않게 한다
    private readonly int _hardTimeoutSeconds;

    public UnityWebRequestTransport(int hardTimeoutSeconds = 30)
        => _hardTimeoutSeconds = hardTimeoutSeconds;

    public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        => SendCoreAsync(request, cancellationToken).AsTask();

    private async UniTask<HttpResponse> SendCoreAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using (var webRequest = new UnityWebRequest(request.Url, request.Method))
        {
            webRequest.downloadHandler = new DownloadHandlerBuffer();
            webRequest.SetRequestHeader("Accept", "application/json");
            webRequest.timeout = _hardTimeoutSeconds;

            if (request.Body != null)
            {
                webRequest.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(request.Body));
                webRequest.uploadHandler.contentType = "application/json";
            }

            try
            {
                await webRequest.SendWebRequest().WithCancellation(cancellationToken);
            }
            catch (UnityWebRequestException)
            {
                // UniTask는 연결 실패와 4xx/5xx 모두 예외로 알린다 — 구분은 아래에서 webRequest.result로 한다
                // (OperationCanceledException은 잡지 않고 그대로 올려 코어가 취소로 처리하게 한다)
            }

            switch (webRequest.result)
            {
                case UnityWebRequest.Result.Success:
                case UnityWebRequest.Result.ProtocolError:
                    return new HttpResponse((int)webRequest.responseCode, webRequest.downloadHandler.text);

                default: // ConnectionError, DataProcessingError, InProgress
                    throw new HttpTransportException(webRequest.error ?? webRequest.result.ToString());
            }
        }
    }
}
