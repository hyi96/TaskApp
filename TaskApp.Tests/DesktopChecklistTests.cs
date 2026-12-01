using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using TaskApp.Converters;
using TaskApp.Models.Logs;
using TaskApp.Models.Rewards;
using TaskApp.Models.Tasks;
using TaskApp.Services;
using TaskApp.ViewModels;
using TaskApp.Views;

namespace TaskApp.Tests;

public sealed class DesktopChecklistTests : IDisposable
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), $"TaskAppTests_{Guid.NewGuid():N}");

    [Fact]
    public async Task ClaimedOneTimeRewardCanBeTakenAgainAfterUndo()
    {
        var (vm, store, _) = CreateDesktop();
        vm.NewRewardTitle = "Coffee";
        vm.AddReward();
        var reward = Assert.Single(vm.Rewards);
        var updates = new List<bool>();
        reward.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Reward.IsClaimedOneTime))
                updates.Add(reward.IsClaimedOneTime);
        };

        await vm.ClaimRewardAsync(reward);
        Assert.True(reward.IsClaimedOneTime);
        await vm.ClaimRewardAsync(reward);
        var entry = Assert.Single(await store.LoadAllLogEntriesAsync());

        Assert.True(await vm.UndoLogEntryAsync(entry));
        Assert.False(reward.IsClaimedOneTime);
        Assert.Equal(new[] { true, false }, updates);

        reward.SetRepeatable(true);
        await vm.ClaimRewardAsync(reward);
        await vm.ClaimRewardAsync(reward);
        Assert.False(reward.IsClaimedOneTime);
        Assert.Equal(2, reward.ClaimCount);
    }

    [Fact]
    public async Task NewDayOmitsHiddenDailiesThatMissedAPeriod()
    {
        var (vm, store, _) = CreateDesktop();
        var visible = new DailyTask { CreatedAt = DateTimeOffset.Now.AddDays(-3) };
        var hidden = new DailyTask { CreatedAt = visible.CreatedAt };
        hidden.SetHidden(true);
        await store.SaveTasksAsync(new[] { visible, hidden });
        await vm.LoadDataAsync();

        var missed = vm.GetUncompletedDailiesSinceLastActive(DateOnly.FromDateTime(DateTime.Now.AddDays(-2)));

        Assert.Equal(visible.Id, Assert.Single(missed).Id);
    }

    [Fact]
    public void DeadlineColorChangesAsTimePassesAndClearsOnCompletion()
    {
        var due = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

        Assert.Null(TodoDeadlineForegroundMultiConverter.GetDeadlineBrushKey(due, false, due.AddDays(-3).AddSeconds(-1)));
        Assert.Equal("TodoDueSoonBrush", TodoDeadlineForegroundMultiConverter.GetDeadlineBrushKey(due, false, due.AddDays(-3)));
        Assert.Equal("TodoOverdueBrush", TodoDeadlineForegroundMultiConverter.GetDeadlineBrushKey(due, false, due.AddSeconds(1)));
        Assert.Null(TodoDeadlineForegroundMultiConverter.GetDeadlineBrushKey(due, true, due.AddSeconds(1)));
        Assert.Null(TodoDeadlineForegroundMultiConverter.GetDeadlineBrushKey(null, false, due));
    }

    [AvaloniaFact]
    public void DeadlineEditRestoresTheNormalBrushForTheActiveTheme()
    {
        var converter = new TodoDeadlineForegroundMultiConverter();
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

        ISolidColorBrush ReadBrush(DateTimeOffset? due, ThemeVariant theme)
            => Assert.IsAssignableFrom<ISolidColorBrush>(converter.Convert(
                new object?[] { due, false, now, theme }, typeof(IBrush), null, CultureInfo.InvariantCulture));

        Assert.Equal(Colors.DarkGoldenrod, ReadBrush(now.AddDays(1), ThemeVariant.Dark).Color);
        Assert.Equal(Colors.WhiteSmoke, ReadBrush(now.AddDays(7), ThemeVariant.Dark).Color);
        Assert.Equal(Colors.WhiteSmoke, ReadBrush(null, ThemeVariant.Dark).Color);
        Assert.Equal(Colors.Black, ReadBrush(now.AddDays(7), ThemeVariant.Light).Color);
    }

    [Fact]
    public async Task VacationModeSurvivesOverlappingSavesAndUpdatesOnProfileReload()
    {
        var (vm, store, users) = CreateDesktop();
        var original = users.CurrentUser!.Id;
        var other = await users.CreateUserAsync("Other");
        var updates = new List<bool>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.IsVacationMode))
                updates.Add(vm.IsVacationMode);
        };

        await Task.WhenAll(vm.SaveDataAsync(), vm.SetVacationModeAsync(true));
        Assert.True((await store.LoadUserProfileAsync()).IsVacationMode);

        await users.SwitchUserAsync(other.Id);
        store.RefreshDataDirectory();
        await vm.LoadDataAsync();
        Assert.False(vm.IsVacationMode);

        await users.SwitchUserAsync(original);
        store.RefreshDataDirectory();
        await vm.LoadDataAsync();
        Assert.True(vm.IsVacationMode);
        Assert.Contains("disable", vm.VacationModeTooltip);
        Assert.Equal(new[] { true, false, true }, updates);

        await vm.SetVacationModeAsync(false);
        Assert.False((await new StorageService(users).LoadUserProfileAsync()).IsVacationMode);
    }

    [Fact]
    public async Task DailyLoggedDurationCountsOnlyTheCurrentPeriodAndUpdatesAfterLoggingAndUndo()
    {
        var (vm, store, _) = CreateDesktop();
        var daily = new DailyTask { CreatedAt = DateTimeOffset.Now.AddDays(-2) };
        daily.SetRepeatEvery(3);
        await store.SaveTasksAsync(new[] { daily });

        var localMidnight = daily.GetCurrentPeriodStart().ToDateTime(TimeOnly.MinValue);
        var start = new DateTimeOffset(localMidnight, TimeZoneInfo.Local.GetUtcOffset(localMidnight));
        await store.AddLogEntryAsync(new LogEntry
        {
            Id = Guid.NewGuid(), TaskId = daily.Id, Type = LogType.ActivityDuration,
            Timestamp = start.AddMinutes(-5), Duration = TimeSpan.FromMinutes(10)
        });
        await store.AddLogEntryAsync(new LogEntry
        {
            Id = Guid.NewGuid(), TaskId = daily.Id, Type = LogType.ActivityDuration,
            Timestamp = start.AddMinutes(5), Duration = TimeSpan.FromMinutes(10)
        });

        await vm.LoadDataAsync();
        var loaded = Assert.Single(vm.Dailies);
        Assert.Equal(TimeSpan.FromMinutes(5), loaded.LoggedDurationForCurrentPeriod);

        await vm.LogActivityDurationAsync(TimeSpan.FromMinutes(30), "Focus", loaded.Id);
        Assert.Equal(TimeSpan.FromMinutes(35), loaded.LoggedDurationForCurrentPeriod);
        var entry = Assert.Single(await store.LoadAllLogEntriesAsync(), log => log.TitleSnapshot == "Focus");

        Assert.True(await vm.UndoLogEntryAsync(entry));
        Assert.Equal(TimeSpan.FromMinutes(5), loaded.LoggedDurationForCurrentPeriod);

        loaded.SetRepeatEvery(1);
        await vm.RefreshDailyLoggedDurationAsync(loaded);
        Assert.False(loaded.HasLoggedDurationForCurrentPeriod);
    }

    private (MainWindowViewModel ViewModel, StorageService Store, UserService Users) CreateDesktop()
    {
        var users = new UserService(_dataDirectory);
        users.LoadSync();
        var store = new StorageService(users);
        return (new MainWindowViewModel(store, users), store, users);
    }

    [Fact]
    public async Task TimerUsesOneBatchThenNoReadsUntilHistoryChanges()
    {
        var (_, store, users) = CreateDesktop();
        var daily = new DailyTask();
        daily.SetAutocompleteTimeThreshold(TimeSpan.FromMinutes(20));
        await store.SaveTasksAsync(new[] { daily, new DailyTask() });
        var counted = DispatchProxy.Create<ITaskAppDataStore, CountingStore>();
        var calls = (CountingStore)(object)counted;
        calls.Store = store;
        var vm = new MainWindowViewModel(counted, users);
        await vm.LoadDataAsync();
        var midnight = new DateTimeOffset(daily.GetCurrentPeriodStart().ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
        var remaining = vm.CurrentActivity.GetAutocompleteRemainingTime!;
        for (int minutes = 1; minutes <= 3; minutes++)
            Assert.Equal(TimeSpan.FromMinutes(20 - minutes), await remaining(daily.Id, midnight.AddMinutes(-4), TimeSpan.FromMinutes(4 + minutes)));
        Assert.Equal(1, calls.BatchReads);
        Assert.Equal(0, calls.SingleReads);

        await store.AddLogEntryAsync(new LogEntry { Id = Guid.NewGuid(), TaskId = daily.Id, Type = LogType.ActivityDuration,
            Timestamp = midnight.AddMinutes(3).ToOffset(TimeSpan.FromHours(7)), Duration = TimeSpan.FromMinutes(5) });
        Assert.Equal(TimeSpan.FromMinutes(16), await remaining(daily.Id, midnight, TimeSpan.FromMinutes(1)));
        Assert.Equal(TimeSpan.FromMinutes(15), await remaining(daily.Id, midnight, TimeSpan.FromMinutes(2)));
        Assert.Equal(1, calls.SingleReads);
    }

    public class CountingStore : DispatchProxy
    {
        public ITaskAppDataStore Store { get; set; } = null!;
        public int BatchReads { get; private set; }
        public int SingleReads { get; private set; }
        public int RewardSaves { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(Store.GetActivityDurationsSinceAsync)) BatchReads++;
            if (method.Name == nameof(Store.GetActivityDurationForTaskSinceAsync)) SingleReads++;
            if (method.Name == nameof(Store.SaveRewardsAsync)) RewardSaves++;
            return method.Invoke(Store, args);
        }
    }

    [Fact]
    public async Task GraphRespectsLocalBucketBoundariesAndCarriesForwardLatestBalance()
    {
        var (_, store, _) = CreateDesktop();
        var boundary = new DateTimeOffset(DateTime.Today.AddDays(-2));
        foreach (var (instant, gold) in new[] {
            (boundary.AddDays(-30), 100), (boundary.AddTicks(-1), 3),
            (boundary.ToOffset(TimeSpan.FromHours(12)), 7),
            (boundary.AddMinutes(1).ToOffset(TimeSpan.FromHours(-8)), 11) })
        {
            await store.AddLogEntryAsync(new LogEntry { Id = Guid.NewGuid(), Timestamp = instant, UserGold = gold, GoldDelta = gold });
        }
        using var graph = new GraphViewModel(store);
        var plots = new List<PlotData>();
        graph.PlotDataUpdated += plots.Add;
        await graph.LoadAsync();
        Assert.Equal(new double[] { 3, 18, 0, 0 }, Assert.Single(plots).Values.TakeLast(4));
        graph.SelectedTargetValue = graph.TargetValues.Single(v => v.Value == TargetValueKey.UserGold);
        Assert.True(double.IsNaN(plots[^1].Values[0]));
        Assert.Equal(new double[] { 3, 11, 11, 11 }, plots[^1].Values.TakeLast(4));
    }

    [AvaloniaFact]
    public void LargeBoardOnlyRealizesVisibleRowsAndScrollsToLastTodo()
    {
        var (vm, _, _) = CreateDesktop();
        for (int i = 0; i < 300; i++)
        {
            var todo = new TodoTask();
            todo.UpdateTitle($"Task {i}");
            vm.Todos.Add(todo);
        }
        var window = new MainWindow { DataContext = vm };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var list = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.ItemsSource == vm.Todos);
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 80);
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Contains(list.GetRealizedContainers(), c => c.DataContext == vm.Todos[^1]);
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 80);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void MultiPropertyEditPublishesOnlyTheFinalColumnState()
    {
        var (vm, _, _) = CreateDesktop();
        vm.NewTodoTitle = "Focus";
        vm.AddTodo();
        var todo = Assert.Single(vm.Todos);
        int changes = 0;
        vm.Todos.CollectionChanged += (_, _) => changes++;
        vm.ApplyItemEdit(todo, () =>
        {
            todo.SetHidden(true);
            todo.UpdateTitle("New title");
            todo.SetHidden(false);
        });
        Assert.Equal(0, changes);
        Assert.Same(todo, Assert.Single(vm.Todos));
        vm.ApplyItemEdit(todo, () => todo.SetHidden(true));
        Assert.Empty(vm.Todos);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task TodoEditSkipsRewardsAndFullFlushKeepsUnchangedFilesAndPreviousBackup()
    {
        var (_, store, users) = CreateDesktop();
        var counted = DispatchProxy.Create<ITaskAppDataStore, CountingStore>();
        var calls = (CountingStore)(object)counted;
        calls.Store = store;
        var vm = new MainWindowViewModel(counted, users);
        await vm.LoadDataAsync();
        vm.NewTodoTitle = "First";
        vm.AddTodo();
        await vm.SaveDataAsync();
        var unchanged = new[] { "user.json", "tags.json", "rewards.json" }
            .Select(name => Path.Combine(store.DataDirectory, name))
            .ToDictionary(path => path, File.GetLastWriteTimeUtc);
        var todo = Assert.Single(vm.Todos);
        todo.UpdateTitle("Second");
        await vm.SaveItemEditsAsync(todo);
        Assert.Equal(1, calls.RewardSaves); // Only the initial full save.
        await vm.SaveDataAsync();
        foreach (var (path, timestamp) in unchanged)
            Assert.Equal(timestamp, File.GetLastWriteTimeUtc(path));
        var taskPath = Path.Combine(store.DataDirectory, "tasks.json");
        Assert.Contains("Second", await File.ReadAllTextAsync(taskPath));
        Assert.Contains("First", await File.ReadAllTextAsync(taskPath + ".bak"));

        // The close/profile-switch flush also covers nested edits with no parent notification.
        todo.Checklist.Add(new ChecklistItem("Nested"));
        await vm.SaveDataAsync();
        var restored = Assert.IsType<TodoTask>(Assert.Single(await store.LoadTasksAsync()));
        Assert.Equal("Nested", Assert.Single(restored.Checklist).Text);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dataDirectory, recursive: true); } catch { }
    }
}
