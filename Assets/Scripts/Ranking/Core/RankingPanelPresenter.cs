using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>결과 화면에 들어온 판의 상태 — 등록할 수 있는 것은 클리어한 판뿐</summary>
public enum RankingRunState
{
    /// <summary>결과 없이 화면만 연 경우</summary>
    None,
    Failed,
    Cleared,
}

/// <summary>랭킹 패널의 화면 — 무엇을 보일지는 Presenter가 정하고, 구현체는 그리기만 한다</summary>
public interface IRankingPanelView
{
    void ShowTitle(string title);
    void ShowEntries(IReadOnlyList<RankingEntry> entries);
    void ShowListMessage(string message);
    void ShowStatus(string status);
    void ShowName(string playerName);
    void SetSubmitRowVisible(bool visible);
    void SetSubmitEnabled(bool enabled);
    void SetNameEditable(bool editable);
    void SetReloadVisible(bool visible);
}

/// <summary>Presenter가 쓰는 서버 통로 — 어떤 판의 기록을 보내는지는 구현체가 안다</summary>
public interface IRankingGateway
{
    Task<RankingResult<SubmitReceipt>> SubmitAsync(string playerName, CancellationToken cancellationToken);
    Task<RankingResult<RankingList>> GetTopAsync(int count, CancellationToken cancellationToken);
}

/// <summary>
/// 랭킹 패널의 흐름 — 조회, 등록, 재시도, 안내 문구를 정한다
/// UnityEngine에 의존하지 않아 서버 없이 콘솔 테스트로 상태 전환을 검증한다 (Server~/RankingClient.Tests)
/// </summary>
public sealed class RankingPanelPresenter
{
    private readonly IRankingPanelView _view;
    private readonly IRankingGateway _gateway;
    private readonly int _topCount;
    private readonly Action<string> _rememberName;
    private readonly Action<string> _logWarning;

    private bool _submitRowVisible;
    private bool _submitting;
    private int _loadVersion;

    public RankingPanelPresenter(IRankingPanelView view, IRankingGateway gateway, int topCount,
        Action<string> rememberName, Action<string> logWarning)
    {
        _view = view;
        _gateway = gateway;
        _topCount = topCount;
        _rememberName = rememberName;
        _logWarning = logWarning;
    }

    public Task StartAsync(RankingRunState state, string playerName, CancellationToken token)
    {
        _view.ShowTitle($"TOP {_topCount}");
        _view.ShowStatus(state == RankingRunState.Failed ? "CLEAR THE DUNGEON TO RANK" : "");
        SetSubmitRow(state == RankingRunState.Cleared);
        _view.ShowName(playerName);
        return LoadTopAsync(token);
    }

    public Task ReloadAsync(CancellationToken token)
    {
        // 등록 전이라면 이전 등록 실패 문구를 지운다 (등록 후의 순위 표시는 유지)
        if (_submitRowVisible) _view.ShowStatus("");
        return LoadTopAsync(token);
    }

    public async Task SubmitAsync(string rawName, CancellationToken token)
    {
        if (!_submitRowVisible || _submitting) return;

        string playerName = (rawName ?? "").Trim();
        if (playerName.Length == 0)
        {
            _view.ShowStatus("ENTER A NAME");
            return;
        }

        // 응답만 유실됐을 수 있으므로 이름을 잠가 재시도가 같은 요청 ID를 쓰게 한다
        _submitting = true;
        _view.SetSubmitEnabled(false);
        _view.SetNameEditable(false);
        _view.ShowStatus("SUBMITTING...");

        RankingResult<SubmitReceipt> response = await _gateway.SubmitAsync(playerName, token);
        _submitting = false;
        if (token.IsCancellationRequested) return;

        if (!response.IsSuccess)
        {
            _logWarning($"[Ranking] 등록 실패: {response.Failure} - {response.Message}");
            _view.ShowStatus(Describe(response.Failure));
            _view.SetSubmitEnabled(true);
            // 서버가 거절한 요청은 등록되지 않았으므로 이름을 고쳐 다시 보낼 수 있다
            _view.SetNameEditable(response.Failure == RankingFailure.Rejected);
            return;
        }

        _rememberName(playerName);
        SetSubmitRow(false);
        _view.ShowStatus(response.Value.Rank.HasValue
            ? $"YOUR RANK  #{response.Value.Rank.Value} / {response.Value.TotalRanked}"
            : "SUBMITTED");

        await LoadTopAsync(token);
    }

    private void SetSubmitRow(bool visible)
    {
        _submitRowVisible = visible;
        _view.SetSubmitRowVisible(visible);
    }

    private async Task LoadTopAsync(CancellationToken token)
    {
        // 늦게 도착한 이전 조회가 새 목록을 덮지 않게 한다
        int version = ++_loadVersion;
        _view.SetReloadVisible(false);
        _view.ShowListMessage("LOADING...");

        RankingResult<RankingList> response = await _gateway.GetTopAsync(_topCount, token);
        if (token.IsCancellationRequested || version != _loadVersion) return;

        if (!response.IsSuccess)
        {
            _logWarning($"[Ranking] 조회 실패: {response.Failure} - {response.Message}");
            _view.ShowListMessage(Describe(response.Failure));
            _view.SetReloadVisible(true);
            return;
        }

        if (response.Value.Entries.Count == 0) _view.ShowListMessage("NO RECORDS YET");
        else _view.ShowEntries(response.Value.Entries);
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
