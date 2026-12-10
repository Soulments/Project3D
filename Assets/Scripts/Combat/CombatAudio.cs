using UnityEngine;

/// <summary>
/// 전투 효과음 재생 — EventBus만 구독하므로 전투 코드는 소리를 모른다
/// AudioSource를 정해진 수만큼 만들어 돌려 쓰고, 모두 사용 중이면 가장 오래된 소리를 끊는다
/// 씬 소속 컴포넌트 (DontDestroyOnLoad 아님)
/// </summary>
public class CombatAudio : MonoBehaviour
{
    [SerializeField] private CombatSfxData _data;

    private AudioSource[] _sources;
    private int _nextSource;

    // 큐별 마지막 재생 시각 — 히트스탑(timeScale 0)과 무관하게 unscaled 시간으로 잰다
    private float _lastHit = float.MinValue;
    private float _lastHurt = float.MinValue;
    private float _lastArea = float.MinValue;
    private float _lastDeath = float.MinValue;

    /// <summary>지금까지 재생한 효과음 수 (검증용)</summary>
    public int PlayedCount { get; private set; }

    void Awake()
    {
        if (_data == null) return;

        _sources = new AudioSource[Mathf.Max(1, _data.voices)];
        for (int i = 0; i < _sources.Length; i++)
        {
            _sources[i] = gameObject.AddComponent<AudioSource>();
            _sources[i].playOnAwake = false;
            _sources[i].spatialBlend = 0f;
        }
    }

    void OnEnable()
    {
        EventBus.OnHitLanded += PlayHit;
        EventBus.OnPlayerDamaged += PlayPlayerHurt;
        EventBus.OnSkillAreaImpact += PlayAreaImpact;
        EventBus.OnEnemyDied += PlayEnemyDeath;
    }

    void OnDisable()
    {
        EventBus.OnHitLanded -= PlayHit;
        EventBus.OnPlayerDamaged -= PlayPlayerHurt;
        EventBus.OnSkillAreaImpact -= PlayAreaImpact;
        EventBus.OnEnemyDied -= PlayEnemyDeath;
    }

    private void PlayHit(Vector3 position) => Play(_data != null ? _data.hit : null, ref _lastHit);

    private void PlayPlayerHurt() => Play(_data != null ? _data.playerHurt : null, ref _lastHurt);

    private void PlayAreaImpact(Vector3 center, float radius) => Play(_data != null ? _data.areaImpact : null, ref _lastArea);

    private void PlayEnemyDeath(GameObject enemy) => Play(_data != null ? _data.enemyDeath : null, ref _lastDeath);

    private void Play(CombatSfxData.Cue cue, ref float lastPlayed)
    {
        if (cue == null || cue.clips == null || cue.clips.Length == 0 || _sources == null) return;
        if (Time.unscaledTime - lastPlayed < cue.minInterval) return;

        AudioClip clip = cue.clips[Random.Range(0, cue.clips.Length)];
        if (clip == null) return;

        lastPlayed = Time.unscaledTime;
        AudioSource source = _sources[_nextSource];
        _nextSource = (_nextSource + 1) % _sources.Length;

        source.clip = clip;
        source.volume = cue.volume * (AudioManager.Instance != null ? AudioManager.Instance.SfxVolume : 1f);
        source.pitch = 1f + Random.Range(-cue.pitchJitter, cue.pitchJitter);
        source.Play();
        PlayedCount++;
    }
}
