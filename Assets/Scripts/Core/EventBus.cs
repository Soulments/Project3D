using System;
using UnityEngine;

/// <summary>SkillSequencer가 발행하는 콤보 타입</summary>
public enum ComboType { Skill1To2, Skill2To3 }

public static class EventBus
{
    // ── 플레이어 관련 이벤트 ──────────────────────────────

    /// <summary>플레이어 HP 변경 (현재 HP, 최대 HP)</summary>
    public static event Action<float, float> OnPlayerHPChanged;

    /// <summary>플레이어가 데미지를 받고 살아남음 — 피격 리액션용</summary>
    public static event Action OnPlayerDamaged;
    public static void PlayerDamaged() => OnPlayerDamaged?.Invoke();

    /// <summary>플레이어 사망</summary>
    public static event Action OnPlayerDied;

    // ── 적 관련 이벤트 ───────────────────────────────────

    /// <summary>적 사망 — 사망한 적의 GameObject 전달</summary>
    public static event Action<GameObject> OnEnemyDied;

    /// <summary>보스 페이즈 전환 — 새 페이즈 인덱스(0부터). 히트스탑/카메라 쉐이크 연출 트리거</summary>
    public static event Action<int> OnBossPhaseChanged;

    /// <summary>보스 처치 — 던전 클리어 판정용</summary>
    public static event Action OnBossDefeated;

    // ── 전투 이벤트 ──────────────────────────────────────

    /// <summary>공격 히트 — 히트스탑 / 카메라 쉐이크 트리거용 (Phase 2)</summary>
    public static event Action<Vector3> OnHitLanded;
    public static void HitLanded(Vector3 hitPosition) => OnHitLanded?.Invoke(hitPosition);

    // ── 발행 메서드 ──────────────────────────────────────

    /// <summary>
    /// 플레이어 HP 변경 이벤트 발행
    /// </summary>
    /// <param name="current">현재 HP</param>
    /// <param name="max">최대 HP</param>
    public static void PlayerHPChanged(float current, float max)
        => OnPlayerHPChanged?.Invoke(current, max);

    /// <summary>플레이어 사망 이벤트 발행</summary>
    public static void PlayerDied()
        => OnPlayerDied?.Invoke();

    /// <summary>
    /// 적 사망 이벤트 발행
    /// </summary>
    /// <param name="enemy">사망한 적의 GameObject</param>
    public static void EnemyDied(GameObject enemy)
        => OnEnemyDied?.Invoke(enemy);

    /// <summary>보스 페이즈 전환 이벤트 발행</summary>
    public static void BossPhaseChanged(int phase)
        => OnBossPhaseChanged?.Invoke(phase);

    /// <summary>보스 처치 이벤트 발행</summary>
    public static void BossDefeated()
        => OnBossDefeated?.Invoke();

    // ── 스킬 관련 이벤트 ─────────────────────────────────

    /// <summary>스킬 쿨타임 변경 (스킬 인덱스, 총 쿨타임, 경과 시간)</summary>
    public static event Action<int, float, float> OnSkillCooldownChanged;

    /// <summary>스킬 쿨타임 변경 이벤트 발행</summary>
    public static void SkillCooldownChanged(int skillIndex, float total, float elapsed)
        => OnSkillCooldownChanged?.Invoke(skillIndex, total, elapsed);

    public static event Action<ComboType> OnComboTriggered;

    /// <summary>
    /// 유효한 스킬 콤보 시퀀스 감지 시 발행
    /// </summary>
    public static void ComboTriggered(ComboType type)
        => OnComboTriggered?.Invoke(type);

    /// <summary>범위 스킬 타격 (중심, 반경) — 범위 표시 연출용</summary>
    public static event Action<Vector3, float> OnSkillAreaImpact;

    public static void SkillAreaImpact(Vector3 center, float radius)
        => OnSkillAreaImpact?.Invoke(center, radius);
}