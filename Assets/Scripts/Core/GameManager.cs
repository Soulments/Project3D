using UnityEngine;

public class GameManager : Singleton<GameManager>
{
    // 게임 상태 열거형
    public enum GameState { Playing, Paused, GameOver }

    public GameState CurrentState { get; private set; }

    /// <summary>
    /// 초기화 — 게임 상태를 Playing으로 설정
    /// </summary>
    protected override void Awake()
    {
        // 부모 Awake 먼저 호출 (DontDestroyOnLoad 처리)
        base.Awake();
        CurrentState = GameState.Playing;
    }

    /// <summary>
    /// 게임 상태 변경
    /// </summary>
    /// <param name="newState">변경할 게임 상태</param>
    public void SetState(GameState newState)
    {
        CurrentState = newState;
        Debug.Log($"GameState changed: {newState}");
    }

    /// <summary>
    /// 앱 백그라운드 진입/복귀 시 호출
    /// </summary>
    /// <param name="pause">true: 백그라운드 진입 / false: 포그라운드 복귀</param>
    private void OnApplicationPause(bool pause)
    {
        // 모바일은 백그라운드에서 그대로 종료될 수 있으므로 여기서 저장해 둔다
        if (pause && ServiceLocator.TryGet(out SaveSystem save))
            save.SaveIfDirty();
    }

    /// <summary>
    /// 앱 포커스 변경 시 호출
    /// </summary>
    /// <param name="focus">true: 포커스 복귀 / false: 포커스 소실</param>
    private void OnApplicationFocus(bool focus)
    {
        // 포커스를 잃으면 BGM을 멈추고, 돌아오면 이어서 재생한다
        if (AudioManager.Instance != null)
            AudioManager.Instance.SetBgmPaused(!focus);
    }
}