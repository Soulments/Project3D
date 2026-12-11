using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;

/// <summary>
/// Addressables 실험용 — 씬 시작 시 지정한 주소의 프리팹을 이 위치에 생성하고, 씬을 떠날 때 해제한다
/// </summary>
public class AddressableSpawner : MonoBehaviour
{
    [SerializeField] private string _address = "Boss";

    /// <summary>생성이 끝났는가 (측정이 기다리는 값)</summary>
    public static bool IsReady { get; set; }

    private GameObject _instance;

    private async UniTaskVoid Start()
    {
        var handle = Addressables.InstantiateAsync(_address, transform.position, transform.rotation);
        while (!handle.IsDone) await UniTask.Yield(destroyCancellationToken);

        _instance = handle.Result;
        IsReady = true;
    }

    void OnDestroy()
    {
        if (_instance != null) Addressables.ReleaseInstance(_instance);
    }
}
