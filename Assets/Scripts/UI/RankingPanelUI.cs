using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 결과 화면의 랭킹 패널 (View) — 위젯을 갱신하고 버튼 입력을 RankingPanelPresenter에 넘긴다
/// 네트워크 요청은 기다리지 않고 진행하므로 서버가 없어도 RETRY/TITLE 버튼은 그대로 동작한다
/// </summary>
public class RankingPanelUI : MonoBehaviour, IRankingPanelView
{
    [SerializeField] private TMP_Text _titleText;
    [SerializeField] private TMP_Text _listText;
    [SerializeField] private TMP_Text _statusText;
    [SerializeField] private GameObject _submitRow;
    [SerializeField] private TMP_InputField _nameInput;
    [SerializeField] private Button _submitButton;
    [SerializeField] private Button _reloadButton;
    [SerializeField] private int _topCount = 5;

    private RankingPanelPresenter _presenter;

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
        if (!ServiceLocator.TryGet(out RankingService ranking)) return;

        RunResult result = ServiceLocator.TryGet(out GameSession session) ? session.LastResult : null;
        ServiceLocator.TryGet(out SaveSystem save);

        _presenter = new RankingPanelPresenter(this, new Gateway(ranking, result), _topCount,
            playerName =>
            {
                if (save == null) return;
                save.SetPlayerName(playerName);
                save.SaveIfDirty();
            },
            Debug.LogWarning);

        RankingRunState state = result == null ? RankingRunState.None
            : result.IsCleared ? RankingRunState.Cleared
            : RankingRunState.Failed;
        _presenter.StartAsync(state, save != null ? save.Data.playerName : "Player", destroyCancellationToken)
            .AsUniTask().Forget();
    }

    private void OnSubmitClicked()
    {
        if (_presenter != null) _presenter.SubmitAsync(_nameInput.text, destroyCancellationToken).AsUniTask().Forget();
    }

    private void OnReloadClicked()
    {
        if (_presenter != null) _presenter.ReloadAsync(destroyCancellationToken).AsUniTask().Forget();
    }

    // ── IRankingPanelView ────────────────────────────

    public void ShowTitle(string title) => _titleText.text = title;
    public void ShowListMessage(string message) => _listText.text = message;
    public void ShowStatus(string status) => _statusText.text = status;
    public void ShowName(string playerName) => _nameInput.text = playerName;
    public void SetSubmitRowVisible(bool visible) => _submitRow.SetActive(visible);
    public void SetSubmitEnabled(bool enabled) => _submitButton.interactable = enabled;
    public void SetNameEditable(bool editable) => _nameInput.interactable = editable;
    public void SetReloadVisible(bool visible) => _reloadButton.gameObject.SetActive(visible);

    public void ShowEntries(IReadOnlyList<RankingEntry> entries)
    {
        var text = new StringBuilder();
        foreach (RankingEntry entry in entries)
        {
            // 다른 사람이 올린 이름이 TMP 태그로 해석되지 않게 꺾쇠를 제거한다
            string playerName = entry.PlayerName.Replace("<", "").Replace(">", "");
            text.Append(entry.Rank).Append('.')
                .Append("<pos=12%>").Append(playerName)
                .Append("<pos=74%>").Append(ResultUI.FormatTime(entry.ElapsedSeconds))
                .Append('\n');
        }
        _listText.text = text.ToString();
    }

    /// <summary>이번 판의 결과를 묶어 RankingService를 Presenter에 맞춘다</summary>
    private sealed class Gateway : IRankingGateway
    {
        private readonly RankingService _ranking;
        private readonly RunResult _result;

        public Gateway(RankingService ranking, RunResult result)
        {
            _ranking = ranking;
            _result = result;
        }

        public Task<RankingResult<SubmitReceipt>> SubmitAsync(string playerName, CancellationToken cancellationToken)
            => _ranking.SubmitAsync(_result, playerName, cancellationToken).AsTask();

        public Task<RankingResult<RankingList>> GetTopAsync(int count, CancellationToken cancellationToken)
            => _ranking.GetTopAsync(count, cancellationToken).AsTask();
    }
}
