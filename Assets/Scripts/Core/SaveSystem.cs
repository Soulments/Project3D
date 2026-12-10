using System;
using System.IO;
using UnityEngine;

/// <summary>
/// JSON 저장 서비스 — persistentDataPath의 save.json을 읽고 쓴다
/// 앱 시작 시 한 번 ServiceLocator에 등록되고 씬을 넘어 유지된다
/// 값이 바뀌면 표시만 해 두고, 화면을 벗어날 때·백그라운드 진입·종료 시에 파일로 쓴다 (최고 기록은 즉시)
/// </summary>
public class SaveSystem
{
    private const string FileName = "save.json";

    private readonly string _path;
    private bool _dirty;

    public SaveData Data { get; }

    public SaveSystem(string path)
    {
        _path = path;
        Data = Load(path);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void RegisterPersistentService()
    {
        var save = new SaveSystem(Path.Combine(Application.persistentDataPath, FileName));
        ServiceLocator.Register(save);
        Application.quitting += save.SaveIfDirty;
    }

    /// <summary>클리어 기록이 최고 기록이면 갱신하고 바로 저장한다</summary>
    /// <returns>최고 기록을 새로 세웠는지</returns>
    public bool TryRecordClear(float seconds)
    {
        if (seconds <= 0f) return false;
        if (Data.bestClearSeconds > 0f && seconds >= Data.bestClearSeconds) return false;

        Data.bestClearSeconds = seconds;
        _dirty = true;
        SaveIfDirty();
        return true;
    }

    public void SetBgmVolume(float volume)
    {
        Data.bgmVolume = Mathf.Clamp01(volume);
        _dirty = true;
    }

    public void SetSfxVolume(float volume)
    {
        Data.sfxVolume = Mathf.Clamp01(volume);
        _dirty = true;
    }

    public void SetPlayerName(string playerName)
    {
        Data.playerName = playerName;
        _dirty = true;
    }

    /// <summary>바뀐 값이 있으면 파일로 쓴다 — 실패하면 다음 기회에 다시 시도한다</summary>
    public void SaveIfDirty()
    {
        if (!_dirty) return;

        try
        {
            // 쓰는 도중 앱이 꺼져도 파일이 반쯤 남지 않게 임시 파일에 쓴 뒤 바꿔치기한다
            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonUtility.ToJson(Data, true));
            if (File.Exists(_path)) File.Delete(_path);
            File.Move(temp, _path);
            _dirty = false;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            Debug.LogWarning($"[Save] 저장 실패: {e.Message}");
        }
    }

    /// <summary>파일이 없거나 깨졌으면 기본값으로 시작한다</summary>
    private static SaveData Load(string path)
    {
        try
        {
            // 바꿔치기 도중 꺼졌다면 임시 파일만 남아 있을 수 있다
            string source = File.Exists(path) ? path : path + ".tmp";
            if (!File.Exists(source)) return new SaveData();

            SaveData data = JsonUtility.FromJson<SaveData>(File.ReadAllText(source));
            if (data == null) return new SaveData();

            data.bgmVolume = Mathf.Clamp01(data.bgmVolume);
            data.sfxVolume = Mathf.Clamp01(data.sfxVolume);
            data.bestClearSeconds = Mathf.Max(0f, data.bestClearSeconds);
            if (string.IsNullOrEmpty(data.playerName)) data.playerName = "Player";
            return data;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
        {
            Debug.LogWarning($"[Save] 저장 파일을 읽지 못해 기본값 사용: {e.Message}");
            return new SaveData();
        }
    }
}
