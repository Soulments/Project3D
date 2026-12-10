using UnityEngine;

/// <summary>
/// 범위 스킬 타격 범위를 바닥 원으로 잠깐 보여준다 — 콤보로 반경이 커진 것이 눈에 보이게 하는 용도
/// 원 하나를 재사용하므로 풀이 필요 없다
/// </summary>
public class SkillRangeIndicator : MonoBehaviour
{
    [SerializeField] private Transform _disc;
    [SerializeField] private float _showSeconds = 0.35f;
    [SerializeField] private float _groundOffset = 0.03f;

    private float _remaining;
    private float _diameter;

    void Awake()
        => _disc.gameObject.SetActive(false);

    void OnEnable()
        => EventBus.OnSkillAreaImpact += Show;

    void OnDisable()
        => EventBus.OnSkillAreaImpact -= Show;

    private void Show(Vector3 center, float radius)
    {
        _diameter = radius * 2f;
        _remaining = _showSeconds;
        _disc.position = center + Vector3.up * _groundOffset;
        _disc.gameObject.SetActive(true);
        Apply(0f);
    }

    void Update()
    {
        if (_remaining <= 0f) return;

        // 히트스탑(timeScale 0) 중에도 원은 계속 퍼진다
        _remaining -= Time.unscaledDeltaTime;
        if (_remaining <= 0f)
        {
            _disc.gameObject.SetActive(false);
            return;
        }

        Apply(1f - _remaining / _showSeconds);
    }

    /// <summary>앞 40% 동안 최대 크기까지 퍼진 뒤 유지</summary>
    private void Apply(float t)
    {
        float scale = _diameter * Mathf.Lerp(0.4f, 1f, Mathf.Clamp01(t / 0.4f));
        _disc.localScale = new Vector3(scale, 0.01f, scale);
    }
}
