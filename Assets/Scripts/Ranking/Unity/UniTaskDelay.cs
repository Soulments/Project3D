using System;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;

/// <summary>
/// IAsyncDelay의 UniTask 구현 — PlayerLoop 기반이라 스레드 타이머가 없는 WebGL에서도 동작한다
/// unscaled 시간이므로 히트스탑(timeScale 0) 중에도 타임아웃·재시도 대기가 흐른다
/// </summary>
public sealed class UniTaskDelay : IAsyncDelay
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        => UniTask.Delay(delay, ignoreTimeScale: true, cancellationToken: cancellationToken).AsTask();
}
