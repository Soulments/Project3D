using System.Collections;
using UnityEngine;

/// <summary>
/// 스킬 실행 관리 컴포넌트 — Command Pattern
/// PlayerController의 입력을 받아 각 스킬 커맨드 실행
/// </summary>
public class SkillHandler : MonoBehaviour
{
    [SerializeField] private Animator _animator;
    [SerializeField] private CharacterStatData _statData;
    [SerializeField] private SkillSequencer _sequencer;
    [SerializeField] private HitBox _hitBox;

    [Header("스킬 1~3")]
    [SerializeField] private SkillData[] _skillData;
    [SerializeField] private LayerMask _targetLayers;

    private PlayerHealth _health;
    private PlayerController _controller;
    private PlayerInputActions _input;
    private ISkillCommand _basicAttack;
    private static readonly int AttackHash = Animator.StringToHash("Attack");

    private SkillCommand[] _skills;

    // 타격 전인 스킬 — 이 동안은 다른 공격 입력을 받지 않는다
    private SkillCommand _casting;
    private float _castDeadline;

    /// <summary>스킬 모션이 타격 전인가 — 점프 등 모션을 끊는 입력을 막는 데 쓴다</summary>
    public bool IsCasting => _casting != null && Time.time < _castDeadline;

    /// <summary>
    /// 스킬 커맨드 인스턴스 생성 및 입력 구독
    /// </summary>
    IEnumerator Start()
    {
        _health = GetComponent<PlayerHealth>();
        _controller = GetComponent<PlayerController>();
        // transform을 ownerTransform으로 전달
        _basicAttack = new BasicAttackCommand(_animator, _statData, transform, _hitBox);
        _skills = new SkillCommand[_skillData.Length];
        for (int i = 0; i < _skillData.Length; i++)
        {
            _skills[i] = new SkillCommand(_skillData[i], i + 1, _animator, _statData,
                transform, _hitBox, _sequencer, _targetLayers);
        }

        _input = new PlayerInputActions();
        _input.Player.Disable();
        yield return null;
        _input.Player.Enable();

        _input.Player.Attack.performed += ctx => TryExecute(_basicAttack);
        _input.Player.Skill1.performed += ctx => TryExecuteSkill(0);
        _input.Player.Skill2.performed += ctx => TryExecuteSkill(1);
        _input.Player.Skill3.performed += ctx => TryExecuteSkill(2);
    }

    void OnDisable()
    {
        _input?.Player.Disable();
        _basicAttack?.Dispose();
        if (_skills == null) return;
        foreach (SkillCommand skill in _skills)
            skill.Dispose();
    }

    /// <summary>
    /// 애니메이션 이벤트의 타격 순간 — 범위 판정, 콤보 윈도우 시작, 입력 잠금 해제
    /// </summary>
    public void OnSkillImpact()
    {
        if (_casting == null) return;

        SkillCommand skill = _casting;
        _casting = null;
        if (_health != null && !_health.IsAlive) return;

        skill.Impact();
        _sequencer.OnSkillImpact(skill.SkillIndex);
    }

    /// <summary>
    /// 피격으로 기본공격 모션이 끊길 때 호출 — 종료 이벤트가 오지 않으므로 HitBox를 직접 끈다
    /// </summary>
    public void CancelBasicAttack()
    {
        _hitBox.gameObject.SetActive(false);
        _animator.ResetTrigger(AttackHash);
    }

    private void TryExecuteSkill(int slot)
    {
        if (_skills == null || slot >= _skills.Length) return;

        SkillCommand skill = _skills[slot];
        if (!TryExecute(skill)) return;

        _casting = skill;
        _castDeadline = Time.time + skill.CastTimeout;
    }

    /// <summary>
    /// 생존 / 경직 / 시전 중 / CanExecute 확인 후 커맨드 실행
    /// </summary>
    private bool TryExecute(ISkillCommand command)
    {
        if (_health != null && !_health.IsAlive) return false; // 사망 후 공격 불가
        if (_controller != null && _controller.IsStaggered) return false;
        if (IsCasting || !command.CanExecute()) return false;
        command.Execute();
        return true;
    }
}