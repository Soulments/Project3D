using UnityEngine;

/// <summary>
/// 캐릭터 시각 효과 수치 — 색과 노이즈 크기는 재질에서, 시간은 여기서 조절한다
/// </summary>
[CreateAssetMenu(fileName = "CharacterEffects", menuName = "Data/CharacterEffects")]
public class CharacterEffectData : ScriptableObject
{
    /// <summary>피격 플래시가 사라지는 데 걸리는 시간 (초)</summary>
    public float flashSeconds = 0.15f;

    /// <summary>적 사망 후 디졸브를 시작하기까지 (초) — 쓰러지는 모션을 먼저 보여준다</summary>
    public float dissolveDelay = 1f;

    /// <summary>디졸브가 끝까지 진행되는 시간 (초) — delay와 합이 EnemyHealth의 despawn 시간 이하여야 한다</summary>
    public float dissolveSeconds = 1.4f;
}
