using UnityEngine;

/// <summary>
/// BGM 재생과 음량 설정 — 씬을 넘어 끊기지 않고 흘러야 해서 Singleton이다 (GameManager와 함께 2개)
/// 어느 씬에서 시작해도 있도록 각 씬에 프리팹을 두고, 중복은 Singleton이 제거한다
/// 음량 값은 SaveSystem이 가진다. 효과음 재생은 씬 소속 CombatAudio가 맡는다
/// </summary>
[RequireComponent(typeof(AudioSource))]
public class AudioManager : Singleton<AudioManager>
{
    [SerializeField] private AudioClip _bgmClip;

    private AudioSource _bgm;
    private SaveSystem _save;

    public float BgmVolume => _save != null ? _save.Data.bgmVolume : 1f;
    public float SfxVolume => _save != null ? _save.Data.sfxVolume : 1f;

    protected override void Awake()
    {
        base.Awake();
        if (Instance != this) return;

        ServiceLocator.TryGet(out _save);

        _bgm = GetComponent<AudioSource>();
        _bgm.playOnAwake = false;
        _bgm.loop = true;
        _bgm.spatialBlend = 0f;
        _bgm.volume = BgmVolume;
        _bgm.clip = _bgmClip;
        if (_bgmClip != null) _bgm.Play();
    }

    public void SetBgmVolume(float volume)
    {
        if (_save == null) return;
        _save.SetBgmVolume(volume);
        if (_bgm != null) _bgm.volume = _save.Data.bgmVolume;
    }

    public void SetSfxVolume(float volume)
    {
        if (_save != null) _save.SetSfxVolume(volume);
    }

    /// <summary>앱이 포커스를 잃거나 되찾을 때 BGM을 멈추고 이어 재생한다</summary>
    public void SetBgmPaused(bool paused)
    {
        if (_bgm == null) return;

        if (paused) _bgm.Pause();
        else _bgm.UnPause();
    }
}
