using TMPro;
using UnityEngine;

/// <summary>
/// 콤보 성공 문구 — EventBus.OnComboTriggered를 구독해 잠깐 표시
/// </summary>
public class ComboTextUI : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI _label;
    [SerializeField] private float _showSeconds = 0.9f;

    private float _remaining;

    void Awake()
        => _label.gameObject.SetActive(false);

    void OnEnable()
        => EventBus.OnComboTriggered += Show;

    void OnDisable()
        => EventBus.OnComboTriggered -= Show;

    private void Show(ComboType type)
    {
        _label.text = type == ComboType.Skill1To2 ? "COMBO!  1 > 2" : "COMBO!  2 > 3";
        _remaining = _showSeconds;
        _label.gameObject.SetActive(true);
    }

    void Update()
    {
        if (_remaining <= 0f) return;

        // 히트스탑 영향을 받지 않도록 unscaled 시간 사용
        _remaining -= Time.unscaledDeltaTime;
        if (_remaining <= 0f)
            _label.gameObject.SetActive(false);
    }
}
