using UnityEngine;

/// <summary>스킬 판정 방식</summary>
public enum SkillHitShape
{
    /// <summary>무기 HitBox — 단일 대상</summary>
    Weapon,

    /// <summary>타격 순간 원형 범위 안의 모든 적</summary>
    Area
}

/// <summary>
/// 스킬 1개의 수치 — 데미지, 쿨타임, 판정, 앞 스킬과의 콤보 보너스
/// </summary>
[CreateAssetMenu(fileName = "Skill", menuName = "Data/Skill")]
public class SkillData : ScriptableObject
{
    [Header("기본")]
    /// <summary>Animator 트리거 이름</summary>
    public string animatorTrigger = "Skill1";

    public SkillHitShape hitShape = SkillHitShape.Weapon;

    /// <summary>플레이어 공격력에 곱하는 배율</summary>
    public float damageMultiplier = 2f;

    /// <summary>쿨타임 (초)</summary>
    public float cooldown = 4f;

    /// <summary>타격 이벤트가 오지 않았을 때(모션이 끊긴 경우) 입력 잠금을 푸는 시간 (초)</summary>
    public float castTimeout = 1.5f;

    [Header("범위 판정 (hitShape = Area)")]
    /// <summary>판정 반경 (m)</summary>
    public float radius = 3f;

    /// <summary>판정 중심을 캐릭터 앞으로 옮기는 거리 (m)</summary>
    public float forwardOffset;

    [Header("콤보")]
    /// <summary>이 번호의 스킬이 타격한 직후 쓰면 콤보 (0이면 콤보 없음)</summary>
    public int comboFromSkill;

    public float comboDamageMultiplier = 1f;
    public float comboRadiusMultiplier = 1f;

    /// <summary>콤보로 맞은 적을 기절시키는 시간 (초)</summary>
    public float comboStunSeconds;
}
