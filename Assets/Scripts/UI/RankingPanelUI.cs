using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 결과 화면의 랭킹 패널 — 상위 기록을 보여주고, 클리어한 판은 이름을 입력해 등록한다
/// 네트워크 요청은 기다리지 않고 진행하므로 서버가 없어도 RETRY/TITLE 버튼은 그대로 동작한다
/// </summary>
public class RankingPanelUI : MonoBehaviour
{
    [SerializeField] private TMP_Text _titleText;
    [SerializeField] private TMP_Text _listText;
    [SerializeField] private TMP_Text _statusText;
    [SerializeField] private GameObject _submitRow;
    [SerializeField] private TMP_InputField _nameInput;
    [SerializeField] private Button _submitButton;
    [SerializeField] private Button _reloadButton;
    [SerializeField] private int _topCount = 5;

    private RunResult _result;
    private int _loadVersion;

    void OnEnable()
    {
        _submitButton.onClick.AddListener(OnSubmitClicked);
        _reloadButton.onClick.AddListener(OnReloadClicked);
    }

    void OnDisable()
    {
        _submitButton.onClick.RemoveListener(OnSubmitClicked);
        _reloadButton.onClick.RemoveListener(OnReloadClicked);
    }

    void Start()
    {
        _result = ServiceLocator.TryGet(out GameSession session) ? session.LastResult : null;

        _titleText.text = $"TOP {_topCount}";
        _statusText.text = _result != null && !_result.IsCleared ? "CLEAR THE DUNGEON TO RANK" : "";
        _submitRow.SetActive(_result != null && _result.IsCleared);
        _nameInput.text = ServiceLocator.TryGet(out SaveSystem save) ? save.Data.playerName : "Player";

        LoadTopAsync(destroyCancellationToken).Forget();
    }

    private void OnReloadClicked()
    {
        // 등록 전이라면 이전 등록 실패 문구를 지운다 (등록 후의 순위 표시는 유지)
        if (_submitRow.activeSelf) _statusText.text = "";
        LoadTopAsync(destroyCancellationToken).Forget();
    }

    private void OnSubmitClicked()
        => SubmitAsync(destroyCancellationToken).Forget();

    private async UniTaskVoid SubmitAsync(CancellationToken token)
    {
        if (!ServiceLocator.TryGet(out RankingService ranking)) return;

        string playerName = _nameInput.text.Trim();
        if (playerName.Length == 0)
        {
            _statusText.text = "ENTER A NAME";
            return;
        }

        // 응답만 유실됐을 수 있으므로 이름을 잠가 재시도가 같은 요청 ID를 쓰게 한다
        _submitButton.interactable = false;
        _nameInput.interactable = false;
        _statusText.text = "SUBMITTING...";

        RankingResult<SubmitReceipt> response = await ranking.SubmitAsync(_result, playerName, token);
        if (token.IsCancellationRequested) return;

        if (!response.IsSuccess)
        {
            Debug.LogWarning($"[Ranking] 등록 실패: {response.Failure} - {response.Message}");
            _statusText.text = Describe(response.Failure);
            _submitButton.interactable = true;
            // 서버가 거절한 요청은 등록되지 않았으므로 이름을 고쳐 다시 보낼 수 있다
            _nameInput.interactable = response.Failure == RankingFailure.Rejected;
            return;
        }

        if (ServiceLocator.TryGet(out SaveSystem save))
        {
            save.SetPlayerName(playerName);
            save.SaveIfDirty();
        }
        _submitRow.SetActive(false);
        _statusText.text = response.Value.Rank.HasValue
            ? $"YOUR RANK  #{response.Value.Rank.Value} / {response.Value.TotalRanked}"
            : "SUBMITTED";

        LoadTopAsync(token).Forget();
    }

    private async UniTaskVoid LoadTopAsync(CancellationToken token)
    {
        if (!ServiceLocator.TryGet(out RankingService ranking)) return;

        // 늦게 도착한 이전 조회가 새 목록을 덮지 않게 한다
        int version = ++_loadVersion;
        _reloadButton.gameObject.SetActive(false);
        _listText.text = "LOADING...";

        RankingResult<RankingList> response = await ranking.GetTopAsync(_topCount, token);
        if (token.IsCancellationRequested || version != _loadVersion) return;

        if (!response.IsSuccess)
        {
            Debug.LogWarning($"[Ranking] 조회 실패: {response.Failure} - {response.Message}");
            _listText.text = Describe(response.Failure);
            _reloadButton.gameObject.SetActive(true);
            return;
        }

        _listText.text = Format(response.Value);
    }

    private static string Format(RankingList list)
    {
        if (list.Entries.Count == 0) return "NO RECORDS YET";

        var text = new StringBuilder();
        foreach (RankingEntry entry in list.Entries)
        {
            // 다른 사람이 올린 이름이 TMP 태그로 해석되지 않게 꺾쇠를 제거한다
            string playerName = entry.PlayerName.Replace("<", "").Replace(">", "");
            text.Append(entry.Rank).Append('.')
                .Append("<pos=12%>").Append(playerName)
                .Append("<pos=74%>").Append(ResultUI.FormatTime(entry.ElapsedSeconds))
                .Append('\n');
        }
        return text.ToString();
    }

    private static string Describe(RankingFailure failure)
    {
        switch (failure)
        {
            case RankingFailure.Timeout: return "SERVER NOT RESPONDING";
            case RankingFailure.ServerError: return "SERVER ERROR";
            case RankingFailure.Rejected: return "RECORD REJECTED";
            case RankingFailure.InvalidResponse: return "INVALID RESPONSE";
            default: return "RANKING OFFLINE";
        }
    }
}
