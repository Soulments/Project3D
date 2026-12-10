using System;
using UnityEngine;

/// <summary>
/// 전투 효과음 설정 — 상황별 클립 목록과 음량. 클립이 여러 개면 무작위로 골라 반복감을 줄인다
/// </summary>
[CreateAssetMenu(fileName = "CombatSfx", menuName = "Data/CombatSfx")]
public class CombatSfxData : ScriptableObject
{
    [Serializable]
    public class Cue
    {
        public AudioClip[] clips;

        [Range(0f, 1f)] public float volume = 1f;

        /// <summary>재생마다 음높이를 ±이 값만큼 흔든다</summary>
        [Range(0f, 0.3f)] public float pitchJitter = 0.08f;

        /// <summary>같은 큐를 다시 재생하기까지의 최소 간격 (초) — 범위 공격이 여러 적을 칠 때 소리가 겹쳐 커지지 않게 한다</summary>
        public float minInterval = 0.05f;
    }

    /// <summary>플레이어의 공격이 맞음</summary>
    public Cue hit;

    /// <summary>플레이어가 맞음</summary>
    public Cue playerHurt;

    /// <summary>범위 스킬 타격</summary>
    public Cue areaImpact;

    /// <summary>적 사망</summary>
    public Cue enemyDeath;

    /// <summary>동시에 낼 수 있는 효과음 수 (모바일 오디오 채널 예산 8 이하)</summary>
    [Range(1, 8)] public int voices = 8;
}
