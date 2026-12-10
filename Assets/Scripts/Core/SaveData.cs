using System;

/// <summary>
/// 저장 파일 내용 — JsonUtility로 직렬화하므로 public 필드만 담는다
/// 던전이 하나라 진행 상황은 없고, 최고 기록과 설정만 남긴다
/// </summary>
[Serializable]
public class SaveData
{
    public int version = 1;

    /// <summary>최고 클리어 시간(초). 0이면 아직 클리어한 적 없음</summary>
    public float bestClearSeconds;

    public float bgmVolume = 0.6f;
    public float sfxVolume = 1f;

    /// <summary>랭킹에 마지막으로 등록한 이름</summary>
    public string playerName = "Player";
}
