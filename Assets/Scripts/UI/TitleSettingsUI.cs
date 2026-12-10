using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 타이틀 화면의 설정 — BGM·효과음 음량 슬라이더와 최고 기록 표시
/// 음량은 움직이는 즉시 적용하고, 파일 저장은 화면을 벗어날 때 한 번만 한다
/// </summary>
public class TitleSettingsUI : MonoBehaviour
{
    [SerializeField] private Slider _bgmSlider;
    [SerializeField] private Slider _sfxSlider;
    [SerializeField] private TMP_Text _bestText;

    void OnEnable()
    {
        _bgmSlider.onValueChanged.AddListener(OnBgmChanged);
        _sfxSlider.onValueChanged.AddListener(OnSfxChanged);
    }

    void OnDisable()
    {
        _bgmSlider.onValueChanged.RemoveListener(OnBgmChanged);
        _sfxSlider.onValueChanged.RemoveListener(OnSfxChanged);

        if (ServiceLocator.TryGet(out SaveSystem save)) save.SaveIfDirty();
    }

    void Start()
    {
        if (!ServiceLocator.TryGet(out SaveSystem save)) return;

        _bgmSlider.SetValueWithoutNotify(save.Data.bgmVolume);
        _sfxSlider.SetValueWithoutNotify(save.Data.sfxVolume);
        _bestText.text = save.Data.bestClearSeconds > 0f
            ? $"BEST  {ResultUI.FormatTime(save.Data.bestClearSeconds)}"
            : "BEST  --:--.-";
    }

    private void OnBgmChanged(float value)
    {
        if (AudioManager.Instance != null) AudioManager.Instance.SetBgmVolume(value);
    }

    private void OnSfxChanged(float value)
    {
        if (AudioManager.Instance != null) AudioManager.Instance.SetSfxVolume(value);
    }
}
