namespace RankingClientTests;

/// <summary>
/// 랭킹 패널 Presenter 테스트 — 가짜 화면과 가짜 서버 통로로 상태 전환을 검증한다
/// 응답 시점을 테스트가 정해, 늦게 도착한 응답이나 화면을 떠난 뒤의 응답도 재현한다
/// </summary>
public static partial class TestMain
{
    private sealed class FakeView : IRankingPanelView
    {
        public string Title = "", List = "", Status = "", Name = "";
        public bool SubmitRow, SubmitEnabled = true, NameEditable = true, Reload;
        public int Calls;

        public void ShowTitle(string title) { Title = title; Calls++; }
        public void ShowEntries(IReadOnlyList<RankingEntry> entries) { List = string.Join(",", entries.Select(e => e.PlayerName)); Calls++; }
        public void ShowListMessage(string message) { List = message; Calls++; }
        public void ShowStatus(string status) { Status = status; Calls++; }
        public void ShowName(string playerName) { Name = playerName; Calls++; }
        public void SetSubmitRowVisible(bool visible) { SubmitRow = visible; Calls++; }
        public void SetSubmitEnabled(bool enabled) { SubmitEnabled = enabled; Calls++; }
        public void SetNameEditable(bool editable) { NameEditable = editable; Calls++; }
        public void SetReloadVisible(bool visible) { Reload = visible; Calls++; }
    }

    private sealed class FakeGateway : IRankingGateway
    {
        public readonly List<TaskCompletionSource<RankingResult<RankingList>>> Loads = new();
        public readonly List<TaskCompletionSource<RankingResult<SubmitReceipt>>> Submits = new();
        public readonly List<string> SubmittedNames = new();

        public Task<RankingResult<SubmitReceipt>> SubmitAsync(string playerName, CancellationToken cancellationToken)
        {
            SubmittedNames.Add(playerName);
            var source = new TaskCompletionSource<RankingResult<SubmitReceipt>>();
            Submits.Add(source);
            return source.Task;
        }

        public Task<RankingResult<RankingList>> GetTopAsync(int count, CancellationToken cancellationToken)
        {
            var source = new TaskCompletionSource<RankingResult<RankingList>>();
            Loads.Add(source);
            return source.Task;
        }
    }

    private sealed class Panel
    {
        public readonly FakeView View = new();
        public readonly FakeGateway Gateway = new();
        public readonly List<string> Remembered = new();
        public readonly List<string> Warnings = new();
        public readonly RankingPanelPresenter Presenter;

        public Panel() => Presenter = new RankingPanelPresenter(View, Gateway, 5, Remembered.Add, Warnings.Add);

        /// <summary>화면에 들어와 목록 조회까지 성공한 상태</summary>
        public static Panel Opened(RankingRunState state = RankingRunState.Cleared)
        {
            var panel = new Panel();
            _ = panel.Presenter.StartAsync(state, "Hero", CancellationToken.None);
            panel.Gateway.Loads[0].SetResult(ListOf("a"));
            return panel;
        }
    }

    private static RankingResult<RankingList> ListOf(params string[] names)
        => RankingResult<RankingList>.Success(
            new RankingList(names.Select((n, i) => new RankingEntry(i + 1, n, 10f + i, 6)).ToList(), names.Length), 1, 200);

    private static RankingResult<SubmitReceipt> Ranked(int rank, int total)
        => RankingResult<SubmitReceipt>.Success(new SubmitReceipt("r", rank, total, false), 1, 201);

    private static RankingResult<SubmitReceipt> SubmitFail(RankingFailure failure)
        => RankingResult<SubmitReceipt>.Fail(failure, "x", 1);

    private static async Task RunPresenterTests()
    {
        await Run("[presenter] only a cleared run gets the submit row", PresenterStartStates);
        await Run("[presenter] load failure offers reload and reload recovers", PresenterReload);
        await Run("[presenter] successful submit remembers the name, shows the rank and reloads", PresenterSubmitSuccess);
        await Run("[presenter] failed submit locks the name unless the server rejected it", PresenterSubmitFailure);
        await Run("[presenter] reload clears a submit error but keeps the rank", PresenterReloadStatus);
        await Run("[presenter] blank name and double click send nothing extra", PresenterGuards);
        await Run("[presenter] a late older list does not override a newer one", PresenterStaleLoad);
        await Run("[presenter] nothing is drawn after the screen is left", PresenterCanceled);
    }

    private static Task PresenterStartStates()
    {
        var cleared = Panel.Opened();
        Eq("TOP 5", cleared.View.Title, "title");
        True(cleared.View.SubmitRow, "cleared has submit row");
        Eq("Hero", cleared.View.Name, "saved name");
        Eq("a", cleared.View.List, "entries");

        var failed = Panel.Opened(RankingRunState.Failed);
        True(!failed.View.SubmitRow, "failed has no submit row");
        Eq("CLEAR THE DUNGEON TO RANK", failed.View.Status, "failed status");

        var none = new Panel();
        _ = none.Presenter.StartAsync(RankingRunState.None, "Hero", CancellationToken.None);
        Eq("LOADING...", none.View.List, "loading");
        none.Gateway.Loads[0].SetResult(ListOf());
        Eq("NO RECORDS YET", none.View.List, "empty list");
        Eq("", none.View.Status, "no status");
        return Task.CompletedTask;
    }

    private static Task PresenterReload()
    {
        var panel = new Panel();
        _ = panel.Presenter.StartAsync(RankingRunState.Cleared, "Hero", CancellationToken.None);
        panel.Gateway.Loads[0].SetResult(RankingResult<RankingList>.Fail(RankingFailure.Offline, "down", 3));
        Eq("RANKING OFFLINE", panel.View.List, "offline");
        True(panel.View.Reload, "reload offered");
        Eq(1, panel.Warnings.Count, "warning logged");

        _ = panel.Presenter.ReloadAsync(CancellationToken.None);
        True(!panel.View.Reload, "reload hidden while loading");
        panel.Gateway.Loads[1].SetResult(ListOf("b"));
        Eq("b", panel.View.List, "recovered");
        return Task.CompletedTask;
    }

    private static Task PresenterSubmitSuccess()
    {
        var panel = Panel.Opened();
        _ = panel.Presenter.SubmitAsync("  Kim  ", CancellationToken.None);
        Eq("SUBMITTING...", panel.View.Status, "submitting");
        True(!panel.View.SubmitEnabled && !panel.View.NameEditable, "locked while sending");

        panel.Gateway.Submits[0].SetResult(Ranked(2, 7));
        Eq("Kim", panel.Gateway.SubmittedNames[0], "trimmed name sent");
        Eq("Kim", panel.Remembered.Single(), "name remembered");
        True(!panel.View.SubmitRow, "row hidden");
        Eq("YOUR RANK  #2 / 7", panel.View.Status, "rank");
        Eq(2, panel.Gateway.Loads.Count, "list reloaded");
        return Task.CompletedTask;
    }

    private static Task PresenterSubmitFailure()
    {
        var offline = Panel.Opened();
        _ = offline.Presenter.SubmitAsync("Kim", CancellationToken.None);
        offline.Gateway.Submits[0].SetResult(SubmitFail(RankingFailure.Offline));
        Eq("RANKING OFFLINE", offline.View.Status, "offline status");
        True(offline.View.SubmitEnabled, "can retry");
        True(!offline.View.NameEditable, "name stays locked for the same request");
        Eq(0, offline.Remembered.Count, "name not remembered");

        var rejected = Panel.Opened();
        _ = rejected.Presenter.SubmitAsync("Kim", CancellationToken.None);
        rejected.Gateway.Submits[0].SetResult(SubmitFail(RankingFailure.Rejected));
        Eq("RECORD REJECTED", rejected.View.Status, "rejected status");
        True(rejected.View.NameEditable, "name can be fixed");
        return Task.CompletedTask;
    }

    private static Task PresenterReloadStatus()
    {
        var panel = Panel.Opened();
        _ = panel.Presenter.SubmitAsync("Kim", CancellationToken.None);
        panel.Gateway.Submits[0].SetResult(SubmitFail(RankingFailure.Timeout));
        _ = panel.Presenter.ReloadAsync(CancellationToken.None);
        Eq("", panel.View.Status, "stale error cleared");

        _ = panel.Presenter.SubmitAsync("Kim", CancellationToken.None);
        panel.Gateway.Submits[1].SetResult(Ranked(1, 1));
        _ = panel.Presenter.ReloadAsync(CancellationToken.None);
        Eq("YOUR RANK  #1 / 1", panel.View.Status, "rank kept");
        return Task.CompletedTask;
    }

    private static Task PresenterGuards()
    {
        var panel = Panel.Opened();
        _ = panel.Presenter.SubmitAsync("   ", CancellationToken.None);
        Eq("ENTER A NAME", panel.View.Status, "blank name");
        Eq(0, panel.Gateway.Submits.Count, "nothing sent");

        _ = panel.Presenter.SubmitAsync("Kim", CancellationToken.None);
        _ = panel.Presenter.SubmitAsync("Kim", CancellationToken.None);
        Eq(1, panel.Gateway.Submits.Count, "one request in flight");

        var failed = Panel.Opened(RankingRunState.Failed);
        _ = failed.Presenter.SubmitAsync("Kim", CancellationToken.None);
        Eq(0, failed.Gateway.Submits.Count, "failed run cannot submit");
        return Task.CompletedTask;
    }

    private static Task PresenterStaleLoad()
    {
        var panel = new Panel();
        _ = panel.Presenter.StartAsync(RankingRunState.Cleared, "Hero", CancellationToken.None);
        _ = panel.Presenter.ReloadAsync(CancellationToken.None);
        panel.Gateway.Loads[1].SetResult(ListOf("new"));
        panel.Gateway.Loads[0].SetResult(ListOf("old"));
        Eq("new", panel.View.List, "newer list wins");
        return Task.CompletedTask;
    }

    private static Task PresenterCanceled()
    {
        var panel = Panel.Opened();
        using var cancel = new CancellationTokenSource();
        _ = panel.Presenter.SubmitAsync("Kim", cancel.Token);
        _ = panel.Presenter.ReloadAsync(cancel.Token);
        cancel.Cancel();
        int calls = panel.View.Calls;
        panel.Gateway.Submits[0].SetResult(Ranked(1, 1));
        panel.Gateway.Loads[1].SetResult(ListOf("late"));
        Eq(calls, panel.View.Calls, "no view calls");
        Eq(0, panel.Remembered.Count, "name not remembered");
        return Task.CompletedTask;
    }
}
