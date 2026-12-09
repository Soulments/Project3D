using System;
using System.Threading;
using System.Threading.Tasks;

/// <summary>전송 계층이 보내는 요청 — 본문은 JSON 문자열이고 Content-Type은 전송 계층이 application/json으로 붙인다</summary>
public sealed class HttpRequest
{
    public string Method { get; }
    public string Url { get; }

    /// <summary>JSON 본문. 없으면 null (GET)</summary>
    public string Body { get; }

    public HttpRequest(string method, string url, string body = null)
    {
        Method = method ?? throw new ArgumentNullException(nameof(method));
        Url = url ?? throw new ArgumentNullException(nameof(url));
        Body = body;
    }
}

/// <summary>전송 계층이 받은 응답 — 4xx/5xx도 예외가 아니라 이 값으로 돌려준다</summary>
public sealed class HttpResponse
{
    public int StatusCode { get; }
    public string Body { get; }

    public HttpResponse(int statusCode, string body)
    {
        StatusCode = statusCode;
        Body = body ?? "";
    }
}

/// <summary>응답을 받지 못한 네트워크 수준 실패 (연결 실패, DNS, 중단 등) — 코어는 이를 Offline으로 분류하고 재시도한다</summary>
public class HttpTransportException : Exception
{
    public HttpTransportException(string message) : base(message) { }
    public HttpTransportException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// HTTP 전송 추상화 — 실제 구현(UnityWebRequest)과 코어 로직(재시도·타임아웃)을 분리하는 경계
/// 구현은 취소 토큰이 취소되면 진행 중인 요청을 중단하고 OperationCanceledException으로 끝내야 한다
/// 응답을 받았다면 상태 코드와 무관하게 HttpResponse로 돌려주고, 응답이 없을 때만 HttpTransportException을 던진다
/// </summary>
public interface IHttpTransport
{
    Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// 지연(타임아웃 타이머, 재시도 대기) 추상화
/// Task.Delay·CancelAfter는 스레드 타이머를 쓰므로 스레드가 없는 WebGL에서 동작하지 않는다.
/// Unity에서는 PlayerLoop 기반 UniTask.Delay로 구현하고, 테스트에서는 가짜로 대체해 시간을 기다리지 않는다
/// 취소되면 OperationCanceledException(또는 취소된 Task)으로 끝나야 한다
/// </summary>
public interface IAsyncDelay
{
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}
