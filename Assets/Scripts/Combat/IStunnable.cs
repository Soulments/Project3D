/// <summary>
/// 기절시킬 수 있는 대상 — 스킬 코드가 적 AI 구현을 알지 않도록 분리
/// </summary>
public interface IStunnable
{
    /// <summary>seconds 동안 행동 불가. 기절에 면역인 대상은 무시한다</summary>
    void Stun(float seconds);
}
