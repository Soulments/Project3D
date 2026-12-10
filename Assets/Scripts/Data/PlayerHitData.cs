using UnityEngine;

/// <summary>
/// 플레이어 피격 리액션 수치
/// </summary>
[CreateAssetMenu(fileName = "PlayerHit", menuName = "Data/PlayerHit")]
public class PlayerHitData : ScriptableObject
{
    /// <summary>경직 시간 (초) — 이동·공격·점프 불가. 피격 모션이 빠져나가기 시작하는 시점에 맞춘다</summary>
    public float staggerSeconds = 0.45f;

    /// <summary>경직이 다시 걸리지 않는 시간 (초, 경직 시작 기준) — 여러 적에게 맞아도 계속 묶이지 않게 한다. 데미지는 그대로 받는다</summary>
    public float staggerCooldown = 2f;
}
