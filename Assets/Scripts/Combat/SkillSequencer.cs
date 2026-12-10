using UnityEngine;

/// <summary>
/// 스킬 콤보 판정 — 앞 스킬이 타격한 뒤 콤보 윈도우 안에 이어지는 스킬을 쓰면 콤보
/// 어떤 스킬이 어떤 스킬 뒤에 이어지는지는 SkillData.comboFromSkill이 정한다
/// 기본공격은 콤보를 끊지 않는다
/// </summary>
public class SkillSequencer : MonoBehaviour
{
    [SerializeField] private float _comboWindowSeconds = 2f;

    private int _lastSkillIndex;
    private float _lastImpactTime = float.NegativeInfinity;

    /// <summary>스킬이 타격한 순간 호출 — 콤보 윈도우를 새로 연다</summary>
    public void OnSkillImpact(int skillIndex)
    {
        _lastSkillIndex = skillIndex;
        _lastImpactTime = Time.time;
    }

    /// <summary>
    /// 시전하는 스킬이 콤보인지 판정하고, 콤보면 윈도우를 소비한다
    /// 콤보 연출 이벤트는 타격 순간에 SkillCommand가 발행한다
    /// </summary>
    /// <param name="comboFromSkill">이 스킬이 이어받는 스킬 번호 (0이면 콤보 없음)</param>
    public bool TryConsumeCombo(int comboFromSkill)
    {
        if (comboFromSkill == 0 || _lastSkillIndex != comboFromSkill) return false;
        if (Time.time - _lastImpactTime > _comboWindowSeconds) return false;

        _lastSkillIndex = 0;
        return true;
    }
}
