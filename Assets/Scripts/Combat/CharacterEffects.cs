using UnityEngine;

/// <summary>
/// 캐릭터의 일시 효과(피격 플래시, 사망 디졸브, 선딜 틴트)를 렌더러에 적용한다
/// MaterialPropertyBlock을 여기서만 다뤄 효과끼리 서로 덮어쓰지 않게 하고,
/// 효과가 없을 때는 블록을 제거해 SRP Batcher가 다시 묶을 수 있게 한다
/// 재질은 CharacterDissolve Shader Graph를 써야 플래시와 디졸브가 보인다
/// </summary>
public class CharacterEffects : MonoBehaviour
{
    // 노이즈 최댓값(1)까지 모두 잘라내도록 1보다 약간 크게 올린다
    private const float FullyDissolved = 1.01f;

    [SerializeField] private CharacterEffectData _data;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int FlashAmountId = Shader.PropertyToID("_FlashAmount");
    private static readonly int DissolveAmountId = Shader.PropertyToID("_DissolveAmount");

    private SkinnedMeshRenderer[] _renderers;
    private Color[] _baseColors;
    private MaterialPropertyBlock _block;
    private EnemyHealth _enemyHealth;
    private bool _isPlayer;

    private float _flashRemaining;
    private float _dissolveElapsed = -1f;
    private Color _tintColor;
    private float _tintWeight;
    private bool _tinted;
    private bool _dirty;

    /// <summary>현재 디졸브 진행도 (0이면 온전한 상태)</summary>
    public float DissolveAmount => _dissolveElapsed < 0f || _data == null
        ? 0f
        : Mathf.Clamp01((_dissolveElapsed - _data.dissolveDelay) / Mathf.Max(0.01f, _data.dissolveSeconds)) * FullyDissolved;

    /// <summary>현재 플래시 세기 (0~1)</summary>
    public float FlashAmount => _data == null ? 0f : Mathf.Clamp01(_flashRemaining / Mathf.Max(0.01f, _data.flashSeconds));

    void Awake()
    {
        _block = new MaterialPropertyBlock();
        _renderers = GetComponentsInChildren<SkinnedMeshRenderer>();
        _enemyHealth = GetComponent<EnemyHealth>();
        _isPlayer = GetComponent<PlayerHealth>() != null;

        // 재질의 원래 색(변종 틴트 포함)에서 경고색으로 섞는다
        _baseColors = new Color[_renderers.Length];
        for (int i = 0; i < _renderers.Length; i++)
        {
            Material material = _renderers[i].sharedMaterial;
            _baseColors[i] = material != null && material.HasProperty(BaseColorId)
                ? material.GetColor(BaseColorId)
                : Color.white;
        }
    }

    void OnEnable()
    {
        if (_enemyHealth != null)
        {
            _enemyHealth.Damaged += Flash;
            EventBus.OnEnemyDied += OnEnemyDied;
        }
        if (_isPlayer)
            EventBus.OnPlayerDamaged += Flash;
    }

    void OnDisable()
    {
        if (_enemyHealth != null)
        {
            _enemyHealth.Damaged -= Flash;
            EventBus.OnEnemyDied -= OnEnemyDied;
        }
        if (_isPlayer)
            EventBus.OnPlayerDamaged -= Flash;

        _flashRemaining = 0f;
        _dissolveElapsed = -1f;
        _tinted = false;
        Apply();
    }

    /// <summary>원래 색에서 color 쪽으로 weight(0~1)만큼 물들인다</summary>
    public void SetTint(Color color, float weight)
    {
        _tintColor = color;
        _tintWeight = weight;
        _tinted = true;
        Apply();
    }

    public void ClearTint()
    {
        if (!_tinted) return;
        _tinted = false;
        Apply();
    }

    private void Flash()
    {
        if (_data == null) return;
        _flashRemaining = _data.flashSeconds;
        Apply();
    }

    private void OnEnemyDied(GameObject enemy)
    {
        if (enemy != gameObject || _data == null) return;

        Flash();
        _dissolveElapsed = 0f;
    }

    void Update()
    {
        // 히트스탑(timeScale 0) 중에는 deltaTime이 0이라 플래시가 정지 화면에 남는다
        if (_flashRemaining > 0f)
        {
            _flashRemaining -= Time.deltaTime;
            _dirty = true;
        }
        if (_dissolveElapsed >= 0f)
        {
            _dissolveElapsed += Time.deltaTime;
            _dirty = true;
        }

        if (_dirty) Apply();
    }

    private void Apply()
    {
        _dirty = false;
        if (_renderers == null) return;

        float flash = FlashAmount;
        float dissolve = DissolveAmount;
        bool active = _tinted || flash > 0f || dissolve > 0f;

        for (int i = 0; i < _renderers.Length; i++)
        {
            if (_renderers[i] == null) continue;
            if (!active)
            {
                _renderers[i].SetPropertyBlock(null);
                continue;
            }

            _block.Clear();
            if (_tinted)
                _block.SetColor(BaseColorId, Color.Lerp(_baseColors[i], _tintColor, _tintWeight));
            _block.SetFloat(FlashAmountId, flash);
            _block.SetFloat(DissolveAmountId, dissolve);
            _renderers[i].SetPropertyBlock(_block);
        }
    }
}
