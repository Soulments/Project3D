using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

/// <summary>
/// 스킬 커맨드 — 스킬별 차이는 SkillData가 정하고, 이 클래스는 시전 → 타격 → 쿨타임을 처리한다
/// 타격 순간은 애니메이션 이벤트(OnSkillImpact)가 알려준다
/// </summary>
public class SkillCommand : ISkillCommand
{
    private const int MaxAreaTargets = 32;
    private static readonly int AttackHash = Animator.StringToHash("Attack");

    private readonly SkillData _data;
    private readonly int _skillIndex;
    private readonly Animator _animator;
    private readonly CharacterStatData _statData;
    private readonly Transform _owner;
    private readonly HitBox _hitBox;
    private readonly SkillSequencer _sequencer;
    private readonly LayerMask _targetLayers;
    private readonly int _triggerHash;

    private readonly Collider[] _overlaps = new Collider[MaxAreaTargets];
    private readonly HashSet<IDamageable> _damaged = new HashSet<IDamageable>();

    private bool _isReady = true;
    private bool _isCombo;
    private CancellationTokenSource _cts = new CancellationTokenSource();

    public SkillCommand(SkillData data, int skillIndex, Animator animator, CharacterStatData statData,
        Transform owner, HitBox hitBox, SkillSequencer sequencer, LayerMask targetLayers)
    {
        _data = data;
        _skillIndex = skillIndex;
        _animator = animator;
        _statData = statData;
        _owner = owner;
        _hitBox = hitBox;
        _sequencer = sequencer;
        _targetLayers = targetLayers;
        _triggerHash = Animator.StringToHash(data.animatorTrigger);
    }

    /// <summary>타격 전 입력 잠금의 최대 시간 (초)</summary>
    public float CastTimeout => _data.castTimeout;

    public int SkillIndex => _skillIndex;

    public bool CanExecute() => _isReady;

    /// <summary>
    /// 시전 — 콤보 여부는 시전 시점에 확정한다 (타격까지 걸리는 시간이 콤보 판정에 영향을 주지 않도록)
    /// </summary>
    public void Execute()
    {
        _isCombo = _sequencer.TryConsumeCombo(_data.comboFromSkill);

        // 직전 공격의 HitBox와 대기 중인 트리거를 정리해야 데미지가 섞이지 않는다
        _hitBox.gameObject.SetActive(false);
        _hitBox.Damage = Damage;
        _animator.ResetTrigger(AttackHash);
        _animator.SetTrigger(_triggerHash);

        CooldownAsync(_cts.Token).Forget();
    }

    /// <summary>타격 순간 — 범위 스킬은 여기서 판정한다 (무기 스킬은 HitBox가 처리)</summary>
    public void Impact()
    {
        // 문구와 카메라 쉐이크가 타격과 겹치도록 시전이 아닌 타격 순간에 알린다
        if (_isCombo)
            EventBus.ComboTriggered(_skillIndex == 2 ? ComboType.Skill1To2 : ComboType.Skill2To3);

        if (_data.hitShape != SkillHitShape.Area) return;

        _hitBox.gameObject.SetActive(false);

        float radius = _data.radius * (_isCombo ? _data.comboRadiusMultiplier : 1f);
        Vector3 center = _owner.position + _owner.forward * _data.forwardOffset;
        EventBus.SkillAreaImpact(center, radius);

        // 캐릭터 발 높이가 아니라 몸통 높이에서 겹침을 검사한다
        int count = Physics.OverlapSphereNonAlloc(
            center + Vector3.up, radius, _overlaps, _targetLayers, QueryTriggerInteraction.Collide);

        _damaged.Clear();
        for (int i = 0; i < count; i++)
        {
            var target = _overlaps[i].GetComponentInParent<IDamageable>();
            if (target == null || !target.IsAlive || !_damaged.Add(target)) continue;

            Vector3 hitPosition = _overlaps[i].bounds.center;
            target.TakeDamage(Damage);

            if (_isCombo && _data.comboStunSeconds > 0f && target.IsAlive
                && _overlaps[i].GetComponentInParent<IStunnable>() is IStunnable stunnable)
            {
                stunnable.Stun(_data.comboStunSeconds);
            }

            EventBus.HitLanded(hitPosition);
        }
    }

    private float Damage
        => _statData.attackPower * _data.damageMultiplier * (_isCombo ? _data.comboDamageMultiplier : 1f);

    /// <summary>UniTask 기반 쿨타임 — 진행 상황을 EventBus로 알린다</summary>
    private async UniTaskVoid CooldownAsync(CancellationToken token)
    {
        _isReady = false;
        float cooldown = _data.cooldown;
        float elapsed = 0f;

        while (elapsed < cooldown)
        {
            EventBus.SkillCooldownChanged(_skillIndex, cooldown, elapsed);
            await UniTask.Yield(PlayerLoopTiming.Update, token);
            elapsed += Time.deltaTime;
        }

        _isReady = true;
        EventBus.SkillCooldownChanged(_skillIndex, cooldown, cooldown);
    }

    public void Dispose()
    {
        if (_cts == null) return;
        _cts.Cancel();
        _cts.Dispose();
        _cts = null;
    }
}
