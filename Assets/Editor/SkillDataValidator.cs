using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// SkillData 검사 — 값만 보고는 알 수 없는, Play 해 봐야 드러나던 설정 실수를 찾는다
/// (트리거 오타, 타격 이벤트 누락, 타격 전에 풀리는 입력 잠금, 적용되지 않는 콤보 값)
/// </summary>
public static class SkillDataValidator
{
    private const int SkillSlots = 3;

    public readonly struct Issue
    {
        public readonly MessageType Type;
        public readonly string Message;

        public Issue(MessageType type, string message)
        {
            Type = type;
            Message = message;
        }
    }

    /// <summary>스킬 트리거가 재생하는 클립에서 읽은 타격 정보</summary>
    public readonly struct ClipTiming
    {
        public readonly AnimationClip Clip;

        /// <summary>OnSkillImpact까지의 시간(초). 이벤트가 없으면 -1</summary>
        public readonly float ImpactSeconds;

        public readonly bool OpensWeaponHitBox;

        public ClipTiming(AnimationClip clip, float impactSeconds, bool opensWeaponHitBox)
        {
            Clip = clip;
            ImpactSeconds = impactSeconds;
            OpensWeaponHitBox = opensWeaponHitBox;
        }
    }

    public static List<Issue> Validate(SkillData data, AnimatorController controller)
    {
        var issues = new List<Issue>();
        void Error(string message) => issues.Add(new Issue(MessageType.Error, message));
        void Warn(string message) => issues.Add(new Issue(MessageType.Warning, message));

        if (data.damageMultiplier <= 0f) Error("데미지 배율이 0 이하입니다.");
        if (data.cooldown <= 0f) Error("쿨타임이 0 이하입니다.");
        if (data.hitShape == SkillHitShape.Area && data.radius <= 0f) Error("범위 스킬인데 반경이 0 이하입니다.");

        if (data.comboFromSkill < 0 || data.comboFromSkill > SkillSlots)
            Error($"콤보 선행 스킬은 0(없음)~{SkillSlots} 이어야 합니다.");
        else if (data.comboFromSkill > 0)
        {
            bool area = data.hitShape == SkillHitShape.Area;
            bool hasBonus = data.comboDamageMultiplier > 1f
                || (area && (data.comboRadiusMultiplier > 1f || data.comboStunSeconds > 0f));
            if (!hasBonus) Warn("콤보를 설정했지만 늘어나는 효과가 없습니다.");

            // 범위·기절 보너스는 범위 판정 경로에서만 적용된다 (SkillCommand.Impact)
            if (!area && (data.comboRadiusMultiplier != 1f || data.comboStunSeconds > 0f))
                Warn("무기 판정 스킬에서는 콤보 범위 배율과 기절이 적용되지 않습니다.");
        }

        ValidateAnimation(data, controller, Error, Warn);
        return issues;
    }

    private static void ValidateAnimation(SkillData data, AnimatorController controller,
        System.Action<string> error, System.Action<string> warn)
    {
        if (controller == null)
        {
            warn("플레이어 Animator Controller를 찾지 못해 애니메이션 검사를 건너뜁니다.");
            return;
        }

        bool isTrigger = controller.parameters.Any(
            p => p.name == data.animatorTrigger && p.type == AnimatorControllerParameterType.Trigger);
        if (!isTrigger)
        {
            error($"{controller.name}에 '{data.animatorTrigger}' 트리거가 없습니다.");
            return;
        }

        if (!TryGetTiming(controller, data.animatorTrigger, out ClipTiming timing))
        {
            error($"'{data.animatorTrigger}' 트리거로 들어가는 상태나 클립이 없습니다.");
            return;
        }

        if (data.hitShape == SkillHitShape.Weapon && !timing.OpensWeaponHitBox)
            error($"{timing.Clip.name}에 OnAttackStart 이벤트가 없어 무기 판정이 켜지지 않습니다.");

        if (timing.ImpactSeconds < 0f)
        {
            string message = $"{timing.Clip.name}에 OnSkillImpact 이벤트가 없습니다.";
            if (data.hitShape == SkillHitShape.Area) error(message + " 범위 데미지가 들어가지 않습니다.");
            else warn(message + " 콤보가 이어지지 않습니다.");
        }
        else if (data.castTimeout < timing.ImpactSeconds)
        {
            warn($"입력 잠금({data.castTimeout:0.00}초)이 타격({timing.ImpactSeconds:0.00}초)보다 먼저 풀립니다.");
        }
    }

    /// <summary>트리거 조건을 가진 전이의 도착 상태에서 클립과 이벤트 시각을 읽는다</summary>
    public static bool TryGetTiming(AnimatorController controller, string trigger, out ClipTiming timing)
    {
        timing = default;
        if (controller == null) return false;

        AnimatorStateMachine machine = controller.layers[0].stateMachine;
        AnimatorState state = machine.anyStateTransitions
            .Concat<AnimatorStateTransition>(machine.states.SelectMany(s => s.state.transitions))
            .Where(t => t.destinationState != null && t.conditions.Any(c => c.parameter == trigger))
            .Select(t => t.destinationState)
            .FirstOrDefault();
        if (state == null || !(state.motion is AnimationClip clip)) return false;

        float speed = state.speed > 0f ? state.speed : 1f;
        AnimationEvent[] events = AnimationUtility.GetAnimationEvents(clip);
        float impact = events
            .Where(e => e.functionName == nameof(AnimationEventReceiver.OnSkillImpact))
            .Select(e => e.time / speed)
            .DefaultIfEmpty(-1f)
            .First();
        bool opensHitBox = events.Any(e => e.functionName == nameof(AnimationEventReceiver.OnAttackStart));

        timing = new ClipTiming(clip, impact, opensHitBox);
        return true;
    }
}
