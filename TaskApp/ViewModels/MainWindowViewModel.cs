using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TaskApp.Models;
using TaskApp.Models.Logs;
using TaskApp.Models.Rewards;
using TaskApp.Models.Tags;
using TaskApp.Models.Tasks;
using TaskApp.Services;

namespace TaskApp.ViewModels;

public class MainWindowViewModel : ViewModelBase
{
    [Flags]
    private enum Column { None = 0, Habits = 1, Dailies = 2, Todos = 4, Rewards = 8, All = 15 }
    private int _refreshDepth;
    private Column _pendingRefresh;

    private const string SortNameAsc = "Name (A-Z)";
    private const string SortNameDesc = "Name (Z-A)";
    private const string SortCreatedNew = "Created time (new to old)";
    private const string SortCreatedOld = "Created time (old to new)";
    private const string SortGoldHigh = "Gold value (high to low)";
    private const string SortGoldLow = "Gold value (low to high)";
    private const string SortHabitCountHigh = "Count (high to low)";
    private const string SortHabitCountLow = "Count (low to high)";
    private const string SortDailyCurrentStreakHigh = "Current streak (high to low)";
    private const string SortDailyCurrentStreakLow = "Current streak (low to high)";
    private const string SortDailyBestStreakHigh = "Best streak (high to low)";
    private const string SortDailyBestStreakLow = "Best streak (low to high)";
    private const string SortDailyDueDateEarly = "Due date (earliest to latest)";
    private const string SortDailyDueDateLate = "Due date (latest to earliest)";
    private const string SortTodoDueDateEarly = "Due date (earliest to latest)";
    private const string SortTodoDueDateLate = "Due date (latest to earliest)";

    private readonly ITaskAppDataStore _storageService;
    private readonly ILocalUserCatalog _userService;
    private readonly SemaphoreSlim _saveGate = new(1);
    [Flags]
    private enum SaveSection { Metadata = 1, Tasks = 2, Rewards = 4, All = 7 }
    private int _dirtySections;
    private int _queuedSections;

    private void MarkItemChanged(DomainEntity item) =>
        Interlocked.Or(ref _dirtySections, (int)(item is Reward ? SaveSection.Rewards : SaveSection.Tasks));
    private readonly Dictionary<Guid, (DateOnly Start, long Version, TimeSpan Duration)> _dailyTotals = new();

    private UserProfile _user = new();
    private string _newHabitTitle = string.Empty;
    private string _newDailyTitle = string.Empty;
    private string _newTodoTitle = string.Empty;
    private string _newRewardTitle = string.Empty;
    private string _searchQuery = string.Empty;
    private string _habitsFilter = "all";
    private string _dailiesFilter = "all";
    private string _todosFilter = "active";
    private string _rewardsFilter = "all";
    private string _habitsSortMode = SortNameAsc;
    private string _dailiesSortMode = SortNameAsc;
    private string _todosSortMode = SortNameAsc;
    private string _rewardsSortMode = SortNameAsc;
    private bool _isVerbose;
    private DateTimeOffset _deadlineReferenceTime = DateTimeOffset.Now;

    public string Title => "TaskApp";

    public string CurrentUserName => _userService.CurrentUser?.Name ?? "Unknown";

    public void RefreshCurrentUserName()
    {
        OnPropertyChanged(nameof(CurrentUserName));
    }
    
    public bool IsVerbose
    {
        get => _isVerbose;
        set => SetProperty(ref _isVerbose, value);
    }

    public DateTimeOffset DeadlineReferenceTime
    {
        get => _deadlineReferenceTime;
        private set => SetProperty(ref _deadlineReferenceTime, value);
    }

    public void RefreshDeadlineColors() => DeadlineReferenceTime = DateTimeOffset.Now;

    public ObservableCollection<HabitTask> Habits { get; } = new();
    public ObservableCollection<DailyTask> Dailies { get; } = new();
    public ObservableCollection<TodoTask> Todos { get; } = new();
    public ObservableCollection<Reward> Rewards { get; } = new();

    public IReadOnlyList<string> HabitsSortOptions { get; } = new[]
    {
        SortNameAsc,
        SortNameDesc,
        SortCreatedNew,
        SortCreatedOld,
        SortGoldHigh,
        SortGoldLow,
        SortHabitCountHigh,
        SortHabitCountLow
    };

    public IReadOnlyList<string> DailiesSortOptions { get; } = new[]
    {
        SortNameAsc,
        SortNameDesc,
        SortCreatedNew,
        SortCreatedOld,
        SortGoldHigh,
        SortGoldLow,
        SortDailyCurrentStreakHigh,
        SortDailyCurrentStreakLow,
        SortDailyBestStreakHigh,
        SortDailyBestStreakLow,
        SortDailyDueDateEarly,
        SortDailyDueDateLate
    };

    public IReadOnlyList<string> TodosSortOptions { get; } = new[]
    {
        SortNameAsc,
        SortNameDesc,
        SortCreatedNew,
        SortCreatedOld,
        SortGoldHigh,
        SortGoldLow,
        SortTodoDueDateEarly,
        SortTodoDueDateLate
    };

    public IReadOnlyList<string> RewardsSortOptions { get; } = new[]
    {
        SortNameAsc,
        SortNameDesc,
        SortCreatedNew,
        SortCreatedOld,
        SortGoldHigh,
        SortGoldLow
    };
    
    public ObservableCollection<SelectableTag> AvailableTags { get; } = new();
 
    public CurrentActivityViewModel CurrentActivity { get; } = new();
 
    public ITaskAppDataStore StorageService => _storageService;
    public ILocalUserCatalog UserService => _userService;

    // Internal full lists
    private readonly List<HabitTask> _allHabits = new();
    private readonly List<DailyTask> _allDailies = new();
    private readonly List<TodoTask> _allTodos = new();
    private readonly List<Reward> _allRewards = new();

    public string NewHabitTitle
    {
        get => _newHabitTitle;
        set => SetProperty(ref _newHabitTitle, value);
    }

    public string NewDailyTitle
    {
        get => _newDailyTitle;
        set => SetProperty(ref _newDailyTitle, value);
    }

    public string NewTodoTitle
    {
        get => _newTodoTitle;
        set => SetProperty(ref _newTodoTitle, value);
    }

    public string NewRewardTitle
    {
        get => _newRewardTitle;
        set => SetProperty(ref _newRewardTitle, value);
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                RefreshFilter();
            }
        }
    }

    public string HabitsFilter
    {
        get => _habitsFilter;
        set
        {
            if (SetProperty(ref _habitsFilter, value))
            {
                RefreshColumns(Column.Habits);
            }
        }
    }

    public string HabitsSortMode
    {
        get => _habitsSortMode;
        set
        {
            if (SetProperty(ref _habitsSortMode, value))
            {
                RefreshColumns(Column.Habits);
            }
        }
    }

    public string DailiesSortMode
    {
        get => _dailiesSortMode;
        set
        {
            if (SetProperty(ref _dailiesSortMode, value))
            {
                RefreshColumns(Column.Dailies);
            }
        }
    }

    public string TodosSortMode
    {
        get => _todosSortMode;
        set
        {
            if (SetProperty(ref _todosSortMode, value))
            {
                RefreshColumns(Column.Todos);
            }
        }
    }

    public string RewardsSortMode
    {
        get => _rewardsSortMode;
        set
        {
            if (SetProperty(ref _rewardsSortMode, value))
            {
                RefreshColumns(Column.Rewards);
            }
        }
    }

    public string DailiesFilter
    {
        get => _dailiesFilter;
        set
        {
            if (SetProperty(ref _dailiesFilter, value))
            {
                RefreshColumns(Column.Dailies);
            }
        }
    }

    public string TodosFilter
    {
        get => _todosFilter;
        set
        {
            if (SetProperty(ref _todosFilter, value))
            {
                RefreshColumns(Column.Todos);
            }
        }
    }

    public string RewardsFilter
    {
        get => _rewardsFilter;
        set
        {
            if (SetProperty(ref _rewardsFilter, value))
            {
                RefreshColumns(Column.Rewards);
            }
        }
    }

    public UserProfile User
    {
        get => _user;
        set
        {
            if (SetProperty(ref _user, value))
            {
                OnPropertyChanged(nameof(IsVacationMode));
                OnPropertyChanged(nameof(VacationModeTooltip));
            }
        }
    }

    public bool IsVacationMode
    {
        get => User.IsVacationMode;
        set
        {
            if (User.IsVacationMode != value)
            {
                User.IsVacationMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VacationModeTooltip));
            }
        }
    }

    public string VacationModeTooltip => IsVacationMode
        ? "Click to disable vacation mode and resume normal streak tracking."
        : "Click to enable vacation mode. All streaks will be protected while on vacation.";

    public async Task SetVacationModeAsync(bool enabled)
    {
        if (IsVacationMode == enabled)
            return;

        IsVacationMode = enabled;
        if (!enabled)
            ProtectAllStreaks();

        await SaveEditsAsync();
    }

    public MainWindowViewModel(ITaskAppDataStore storageService, ILocalUserCatalog userService)
    {
        _storageService = storageService;
        _userService = userService;
 
        CurrentActivity.ActivityDurationRecorded += async (duration, title, taskId, rewardId) =>
        {
            await LogActivityDurationAsync(duration, title, taskId, rewardId);
        };

        CurrentActivity.GetAutocompleteRemainingTime = GetAutocompleteRemainingTimeAsync;
        CurrentActivity.AutocompleteTriggered += OnAutocompleteTriggered;
    }

    public void AddHabit()
    {
        if (string.IsNullOrWhiteSpace(NewHabitTitle)) return;
        var habit = new HabitTask();
        habit.UpdateTitle(NewHabitTitle);

        habit.PropertyChanged += OnItemPropertyChanged;
        _allHabits.Add(habit);
        MarkItemChanged(habit);
        RefreshColumns(Column.Habits);

        NewHabitTitle = string.Empty;
    }

    public void AddDaily()
    {
        if (string.IsNullOrWhiteSpace(NewDailyTitle)) return;
        var daily = new DailyTask();
        daily.UpdateTitle(NewDailyTitle);

        daily.PropertyChanged += OnItemPropertyChanged;
        _allDailies.Add(daily);
        MarkItemChanged(daily);
        RefreshColumns(Column.Dailies);

        NewDailyTitle = string.Empty;
    }

    public void AddTodo()
    {
        if (string.IsNullOrWhiteSpace(NewTodoTitle)) return;
        var todo = new TodoTask();
        todo.UpdateTitle(NewTodoTitle);

        todo.PropertyChanged += OnItemPropertyChanged;
        _allTodos.Add(todo);
        MarkItemChanged(todo);
        RefreshColumns(Column.Todos);

        NewTodoTitle = string.Empty;
    }

    public void AddReward()
    {
        if (string.IsNullOrWhiteSpace(NewRewardTitle)) return;
        var reward = new Reward(NewRewardTitle);
        reward.PropertyChanged += OnItemPropertyChanged;
        _allRewards.Add(reward);
        MarkItemChanged(reward);
        RefreshColumns(Column.Rewards);
        NewRewardTitle = string.Empty;
    }

    public void DeleteHabit(HabitTask habit)
    {
        habit.PropertyChanged -= OnItemPropertyChanged;
        _allHabits.Remove(habit);
        MarkItemChanged(habit);
        Habits.Remove(habit);
    }
    
    public void DeleteDaily(DailyTask daily)
    {
        daily.PropertyChanged -= OnItemPropertyChanged;
        _allDailies.Remove(daily);
        MarkItemChanged(daily);
        _dailyTotals.Remove(daily.Id);
        Dailies.Remove(daily);
    }

    public void DeleteTodo(TodoTask todo)
    {
        todo.PropertyChanged -= OnItemPropertyChanged;
        _allTodos.Remove(todo);
        MarkItemChanged(todo);
        Todos.Remove(todo);
    }

    public void DeleteReward(Reward reward)
    {
        reward.PropertyChanged -= OnItemPropertyChanged;
        _allRewards.Remove(reward);
        MarkItemChanged(reward);
        Rewards.Remove(reward);
    }

    public async Task LoadDataAsync()
    {
        using var batch = DeferColumnRefresh();
        _dailyTotals.Clear();
        User = await _storageService.LoadUserProfileAsync();

        // Restore sort preferences from user profile
        HabitsSortMode = User.HabitsSortMode;
        DailiesSortMode = User.DailiesSortMode;
        TodosSortMode = User.TodosSortMode;
        RewardsSortMode = User.RewardsSortMode;

        var tags = await _storageService.LoadTagsAsync();
        
        // Unsubscribe from old tags before clearing
        foreach (var selectableTag in AvailableTags)
        {
            selectableTag.SelectionChanged -= RefreshFilter;
        }
        AvailableTags.CollectionChanged -= AvailableTags_CollectionChanged;
        
        AvailableTags.Clear();
        foreach (var tag in tags)
        {
            var selectableTag = new SelectableTag(tag);
            selectableTag.SelectionChanged += RefreshFilter;
            AvailableTags.Add(selectableTag);
        }
        
        AvailableTags.CollectionChanged += AvailableTags_CollectionChanged;

        var tasks = await _storageService.LoadTasksAsync();

        UnsubscribeAllItems();
        _allHabits.Clear();
        _allDailies.Clear();
        _allTodos.Clear();

        foreach (var task in tasks)
        {
            task.PropertyChanged += OnItemPropertyChanged;
            switch (task)
            {
                case HabitTask h:
                    _allHabits.Add(h);
                    break;
                case DailyTask d:
                    _allDailies.Add(d);
                    break;
                case TodoTask t:
                    _allTodos.Add(t);
                    break;
            }
        }

        var rewards = await _storageService.LoadRewardsAsync();
        foreach (var r in _allRewards)
            r.PropertyChanged -= OnItemPropertyChanged;
        _allRewards.Clear();
        foreach (var r in rewards)
            r.PropertyChanged += OnItemPropertyChanged;
        _allRewards.AddRange(rewards);
        
        await RefreshDailyLoggedDurationsAsync();
        RefreshFilter();
    }

    public void RefreshFilter() => RefreshColumns(Column.All);

    internal IDisposable DeferColumnRefresh()
    {
        _refreshDepth++;
        return new RefreshScope(this);
    }

    private sealed class RefreshScope(MainWindowViewModel owner) : IDisposable
    {
        public void Dispose()
        {
            if (--owner._refreshDepth != 0) return;
            var pending = owner._pendingRefresh;
            owner._pendingRefresh = Column.None;
            if (pending != Column.None) owner.RefreshColumns(pending);
        }
    }

    internal void ApplyItemEdit(DomainEntity entity, Action edit)
    {
        using var batch = DeferColumnRefresh();
        edit();
        MarkItemChanged(entity);
        // Tag and checklist edits may mutate lists without raising a property notification.
        RefreshColumns(ColumnFor(entity));
    }

    private static Column ColumnFor(object? item) => item switch
    {
        HabitTask => Column.Habits, DailyTask => Column.Dailies,
        TodoTask => Column.Todos, Reward => Column.Rewards, _ => Column.None
    };

    private void RefreshColumns(Column columns)
    {
        if (_refreshDepth != 0)
        {
            _pendingRefresh |= columns;
            return;
        }
        var selectedTagIds = AvailableTags.Where(t => t.IsSelected).Select(t => t.Tag.Id).ToHashSet();
        var searchQuery = SearchQuery ?? string.Empty;
        var hasSearchQuery = !string.IsNullOrWhiteSpace(searchQuery);

        if ((columns & Column.Habits) != 0)
            FilterCollection(_allHabits, Habits, selectedTagIds, searchQuery, hasSearchQuery, HabitsFilter, null, items => SortHabits(items, HabitsSortMode));
        if ((columns & Column.Dailies) != 0)
            FilterDailies(_allDailies, Dailies, selectedTagIds, searchQuery, hasSearchQuery, DailiesFilter, DailiesSortMode);
        if ((columns & Column.Todos) != 0)
            FilterTodos(_allTodos, Todos, selectedTagIds, searchQuery, hasSearchQuery, TodosFilter, TodosSortMode);
        if ((columns & Column.Rewards) != 0)
            FilterRewards(_allRewards, Rewards, selectedTagIds, searchQuery, hasSearchQuery, RewardsFilter, RewardsSortMode);
    }

    private void FilterCollection<T>(
        List<T> source,
        ObservableCollection<T> target,
        HashSet<Guid> selectedTagIds,
        string searchQuery,
        bool hasSearchQuery,
        string columnFilter,
        Func<T, bool>? extraFilter,
        Action<List<T>> sortAction) where T : DomainEntity
    {
        var showHidden = columnFilter == "hidden";
        var filtered = new List<T>(source.Count);
        foreach (var item in source)
        {
            if (item.IsHidden != showHidden)
                continue;

            var isTagMatched = selectedTagIds.Count == 0 || item.Tags.Any(t => selectedTagIds.Contains(t.Id));

            var isTitleMatched = !hasSearchQuery || item.Title.Contains(searchQuery, StringComparison.OrdinalIgnoreCase);

            var isFilterMatched = extraFilter?.Invoke(item) ?? true;

            if (isTagMatched && isTitleMatched && isFilterMatched)
            {
                filtered.Add(item);
            }
        }

        sortAction(filtered);

        UpdateCollection(target, filtered);
    }

    private void FilterDailies(List<DailyTask> source, ObservableCollection<DailyTask> target, HashSet<Guid> selectedTagIds, string searchQuery, bool hasSearchQuery, string filter, string sortMode)
    {
        FilterCollection(
            source,
            target,
            selectedTagIds,
            searchQuery,
            hasSearchQuery,
            filter,
            item => filter switch
            {
                "due" => !item.IsCompleteForCurrentPeriod,
                "not due" => item.IsCompleteForCurrentPeriod,
                "all" => true,
                "hidden" => true,
                _ => true
            },
            items => SortDailies(items, sortMode));
    }

    private void FilterTodos(List<TodoTask> source, ObservableCollection<TodoTask> target, HashSet<Guid> selectedTagIds, string searchQuery, bool hasSearchQuery, string filter, string sortMode)
    {
        FilterCollection(
            source,
            target,
            selectedTagIds,
            searchQuery,
            hasSearchQuery,
            filter,
            item =>
            {
                var isCompleted = item.LastCompletedDate.HasValue;
                var hasScheduledDate = item.DueDate.HasValue;

                return filter switch
                {
                    "active" => !isCompleted,
                    "scheduled" => !isCompleted && hasScheduledDate,
                    "completed" => isCompleted,
                    "hidden" => true,
                    _ => true
                };
            },
            items => SortTodos(items, sortMode));
    }

    private void FilterRewards(List<Reward> source, ObservableCollection<Reward> target, HashSet<Guid> selectedTagIds, string searchQuery, bool hasSearchQuery, string filter, string sortMode)
    {
        FilterCollection(
            source,
            target,
            selectedTagIds,
            searchQuery,
            hasSearchQuery,
            filter,
            item => filter switch
            {
                "one-time" => !item.IsRepeatable,
                "repeatable" => item.IsRepeatable,
                "all" => true,
                "hidden" => true,
                _ => true
            },
            items => SortRewards(items, sortMode));
    }

    private static void SortHabits(List<HabitTask> habits, string sortMode)
    {
        habits.Sort((a, b) => sortMode switch
        {
            SortNameAsc => CompareTitles(a, b),
            SortNameDesc => CompareTitles(b, a),
            SortCreatedNew => CompareWithTitle(b.CreatedAt.CompareTo(a.CreatedAt), a, b),
            SortCreatedOld => CompareWithTitle(a.CreatedAt.CompareTo(b.CreatedAt), a, b),
            SortGoldHigh => CompareWithTitle(b.GoldReward.CompareTo(a.GoldReward), a, b),
            SortGoldLow => CompareWithTitle(a.GoldReward.CompareTo(b.GoldReward), a, b),
            SortHabitCountHigh => CompareWithTitle(b.Count.CompareTo(a.Count), a, b),
            SortHabitCountLow => CompareWithTitle(a.Count.CompareTo(b.Count), a, b),
            _ => CompareTitles(a, b)
        });
    }

    private static void SortDailies(List<DailyTask> dailies, string sortMode)
    {
        dailies.Sort((a, b) => sortMode switch
        {
            SortNameAsc => CompareTitles(a, b),
            SortNameDesc => CompareTitles(b, a),
            SortCreatedNew => CompareWithTitle(b.CreatedAt.CompareTo(a.CreatedAt), a, b),
            SortCreatedOld => CompareWithTitle(a.CreatedAt.CompareTo(b.CreatedAt), a, b),
            SortGoldHigh => CompareWithTitle(b.GoldReward.CompareTo(a.GoldReward), a, b),
            SortGoldLow => CompareWithTitle(a.GoldReward.CompareTo(b.GoldReward), a, b),
            SortDailyCurrentStreakHigh => CompareWithTitle(b.CurrentStreak.CompareTo(a.CurrentStreak), a, b),
            SortDailyCurrentStreakLow => CompareWithTitle(a.CurrentStreak.CompareTo(b.CurrentStreak), a, b),
            SortDailyBestStreakHigh => CompareWithTitle(b.BestStreak.CompareTo(a.BestStreak), a, b),
            SortDailyBestStreakLow => CompareWithTitle(a.BestStreak.CompareTo(b.BestStreak), a, b),
            SortDailyDueDateEarly => CompareWithTitle(a.CurrentPeriodEndDate.CompareTo(b.CurrentPeriodEndDate), a, b),
            SortDailyDueDateLate => CompareWithTitle(b.CurrentPeriodEndDate.CompareTo(a.CurrentPeriodEndDate), a, b),
            _ => CompareTitles(a, b)
        });
    }

    private static void SortTodos(List<TodoTask> todos, string sortMode)
    {
        todos.Sort((a, b) => sortMode switch
        {
            SortNameAsc => CompareTitles(a, b),
            SortNameDesc => CompareTitles(b, a),
            SortCreatedNew => CompareWithTitle(b.CreatedAt.CompareTo(a.CreatedAt), a, b),
            SortCreatedOld => CompareWithTitle(a.CreatedAt.CompareTo(b.CreatedAt), a, b),
            SortGoldHigh => CompareWithTitle(b.GoldReward.CompareTo(a.GoldReward), a, b),
            SortGoldLow => CompareWithTitle(a.GoldReward.CompareTo(b.GoldReward), a, b),
            SortTodoDueDateEarly => CompareTodoDueDates(a, b, true),
            SortTodoDueDateLate => CompareTodoDueDates(a, b, false),
            _ => CompareTitles(a, b)
        });
    }

    private static void SortRewards(List<Reward> rewards, string sortMode)
    {
        rewards.Sort((a, b) => sortMode switch
        {
            SortNameAsc => CompareTitles(a, b),
            SortNameDesc => CompareTitles(b, a),
            SortCreatedNew => CompareWithTitle(b.CreatedAt.CompareTo(a.CreatedAt), a, b),
            SortCreatedOld => CompareWithTitle(a.CreatedAt.CompareTo(b.CreatedAt), a, b),
            SortGoldHigh => CompareWithTitle(b.GoldCost.CompareTo(a.GoldCost), a, b),
            SortGoldLow => CompareWithTitle(a.GoldCost.CompareTo(b.GoldCost), a, b),
            _ => CompareTitles(a, b)
        });
    }

    private static int CompareTitles(DomainEntity left, DomainEntity right)
    {
        return StringComparer.OrdinalIgnoreCase.Compare(left.Title, right.Title);
    }

    private static int CompareWithTitle(int primary, DomainEntity left, DomainEntity right)
    {
        return primary != 0 ? primary : CompareTitles(left, right);
    }

    private static int CompareTodoDueDates(TodoTask left, TodoTask right, bool ascending)
    {
        var leftHasDate = left.DueDate.HasValue;
        var rightHasDate = right.DueDate.HasValue;

        if (leftHasDate && rightHasDate)
        {
            var comparison = left.DueDate!.Value.CompareTo(right.DueDate!.Value);
            var ordered = ascending ? comparison : -comparison;
            return CompareWithTitle(ordered, left, right);
        }

        if (leftHasDate != rightHasDate)
        {
            return leftHasDate ? -1 : 1;
        }

        return CompareTitles(left, right);
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is DailyTask && e.PropertyName is
            nameof(DailyTask.LoggedDurationForCurrentPeriod) or nameof(DailyTask.HasLoggedDurationForCurrentPeriod))
            return;

        if (sender is DomainEntity item) MarkItemChanged(item);
        RefreshColumns(ColumnFor(sender));
    }

    private void UnsubscribeAllItems()
    {
        foreach (var h in _allHabits)
            h.PropertyChanged -= OnItemPropertyChanged;
        foreach (var d in _allDailies)
            d.PropertyChanged -= OnItemPropertyChanged;
        foreach (var t in _allTodos)
            t.PropertyChanged -= OnItemPropertyChanged;
        foreach (var r in _allRewards)
            r.PropertyChanged -= OnItemPropertyChanged;
    }

    private static void UpdateCollection<T>(ObservableCollection<T> target, List<T> filtered)
    {
        for (var i = 0; i < filtered.Count; i++)
        {
            var item = filtered[i];
            if (i == target.Count)
            {
                target.Add(item);
                continue;
            }
            if (ReferenceEquals(target[i], item))
            {
                continue;
            }

            var existingIndex = target.IndexOf(item);
            if (existingIndex >= 0)
            {
                target.Move(existingIndex, i);
            }
            else
            {
                target.Insert(i, item);
            }
        }

        while (target.Count > filtered.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    public async Task ClaimRewardAsync(Reward reward)
    {
        bool claimed;
        using (DeferColumnRefresh()) claimed = reward.TryClaim(User.Gold);
        if (claimed)
        {
            RemoveGold(reward.GoldCost);

            await SaveEditsAsync();

            await LogRewardClaimedAsync(reward, reward.GoldCost);
        }
    }

    // Check every section at lifecycle boundaries, including mutable nested data that has no event.
    public Task SaveDataAsync() => QueueSaveAsync(SaveSection.All);

    internal Task SaveEditsAsync() => QueueSaveAsync(SaveSection.Metadata);

    internal Task SaveItemEditsAsync(DomainEntity item)
    {
        // An edit form can change a checklist item in-place without replacing the parent task.
        MarkItemChanged(item);
        return SaveEditsAsync();
    }

    private async Task QueueSaveAsync(SaveSection requested)
    {
        Interlocked.Or(ref _queuedSections, (int)requested | Interlocked.Exchange(ref _dirtySections, 0));
        await _saveGate.WaitAsync();
        var sections = (SaveSection)Interlocked.Exchange(ref _queuedSections, 0);
        try
        {
            if (sections == 0) return;
            User.HabitsSortMode = HabitsSortMode;
            User.DailiesSortMode = DailiesSortMode;
            User.TodosSortMode = TodosSortMode;
            User.RewardsSortMode = RewardsSortMode;
            User.LastActiveDate = DateOnly.FromDateTime(DateTime.Now);

            await _storageService.SaveUserProfileAsync(User);
            await _storageService.SaveTagsAsync(AvailableTags.Select(t => t.Tag).ToList());

            if ((sections & SaveSection.Tasks) != 0)
                await _storageService.SaveTasksAsync(_allHabits.Cast<TaskBase>().Concat(_allDailies).Concat(_allTodos));
            if ((sections & SaveSection.Rewards) != 0)
                await _storageService.SaveRewardsAsync(_allRewards);
        }
        catch
        {
            Interlocked.Or(ref _queuedSections, (int)sections);
            throw;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public void AddGold(double amount)
    {
        User.Gold += amount;
    }

    public void RemoveGold(double amount)
    {
        if (User.Gold >= amount)
        {
            User.Gold -= amount;
        }
    }

    public void SetCurrentActivity(string title, Guid? taskId = null, Guid? rewardId = null)
    {
        CurrentActivity.SetTitleAndReset(title ?? string.Empty, taskId, rewardId);
    }

    public void StartCurrentActivity()
    {
        CurrentActivity.Start();
    }

    public void PauseCurrentActivity()
    {
        CurrentActivity.Pause();
    }

    public void ResetCurrentActivity()
    {
        CurrentActivity.Reset();
    }

    public void RemoveCurrentActivity()
    {
        CurrentActivity.Remove();
    }

    public async Task LogCurrentActivityIfRunningAsync()
    {
        if (CurrentActivity.IsRunning)
        {
            var sessionElapsed = CurrentActivity.Elapsed - CurrentActivity.GetSessionStartElapsed();
            if (!string.IsNullOrWhiteSpace(CurrentActivity.Title) && sessionElapsed > TimeSpan.Zero)
            {
                await LogActivityDurationAsync(sessionElapsed, CurrentActivity.Title, CurrentActivity.TaskId, CurrentActivity.RewardId);
            }
            CurrentActivity.StopWithoutLogging();
        }
    }

    /// <summary>
    /// Synchronous emergency save for use during system shutdown or process exit.
    /// Logs the running activity duration and saves all data without async I/O.
    /// </summary>
    public void EmergencySaveSync()
    {
        try
        {
            if (CurrentActivity.IsRunning)
            {
                var sessionElapsed = CurrentActivity.Elapsed - CurrentActivity.GetSessionStartElapsed();
                if (!string.IsNullOrWhiteSpace(CurrentActivity.Title) && sessionElapsed > TimeSpan.Zero)
                {
                    var entry = new LogEntry
                    {
                        Id = Guid.NewGuid(),
                        Timestamp = DateTimeOffset.UtcNow,
                        Type = LogType.ActivityDuration,
                        TaskId = CurrentActivity.TaskId,
                        RewardId = CurrentActivity.RewardId,
                        GoldDelta = 0,
                        UserGold = User.Gold,
                        Duration = sessionElapsed,
                        TitleSnapshot = CurrentActivity.Title
                    };
                    _storageService.AddLogEntrySync(entry);
                }
                CurrentActivity.StopWithoutLogging();
            }

            User.HabitsSortMode = HabitsSortMode;
            User.DailiesSortMode = DailiesSortMode;
            User.TodosSortMode = TodosSortMode;
            User.RewardsSortMode = RewardsSortMode;
            User.LastActiveDate = DateOnly.FromDateTime(DateTime.Now);

            _storageService.SaveAllSync(
                _allHabits.Cast<TaskBase>().Concat(_allDailies).Concat(_allTodos).ToList(),
                _allRewards,
                User,
                AvailableTags.Select(t => t.Tag).ToList());
        }
        catch
        {
            // Best-effort during shutdown — don't crash the exit sequence
        }
    }
 
    public Task<List<LogEntry>> LoadRecentLogsAsync(int count = 50)
    {
        return _storageService.LoadRecentLogEntriesAsync(count);
    }
 
    public Task LogHabitIncrementAsync(HabitTask habit, double goldDelta)
    {
        return LogAsync(LogType.HabitIncremented, task: habit, goldDelta: goldDelta, countDelta: habit.IncrementAmount);
    }
 
    public Task LogDailyCompletedAsync(DailyTask daily, double goldDelta)
    {
        return LogAsync(LogType.DailyCompleted, task: daily, goldDelta: goldDelta);
    }

    public Task LogDailyCompletedAsync(DailyTask daily, double goldDelta, DateTimeOffset timestamp)
    {
        return LogAsync(LogType.DailyCompleted, task: daily, goldDelta: goldDelta, timestamp: timestamp);
    }

    public Task LogDailyStreakProtectedAsync(DailyTask daily, double goldCost, DateTimeOffset timestamp, DateOnly? previousLastCompletionPeriod = null)
    {
        return LogAsync(LogType.DailyStreakProtected, task: daily, goldDelta: -Math.Abs(goldCost), timestamp: timestamp, previousLastCompletionPeriod: previousLastCompletionPeriod);
    }
 
    public Task LogTodoCompletedAsync(TodoTask todo, double goldDelta)
    {
        return LogAsync(LogType.TodoCompleted, task: todo, goldDelta: goldDelta);
    }
 
    public Task LogRewardClaimedAsync(Reward reward, double goldDelta)
    {
        return LogAsync(LogType.RewardClaimed, reward: reward, goldDelta: -Math.Abs(goldDelta));
    }
 
    public async Task LogActivityDurationAsync(TimeSpan duration, string title, Guid? taskId = null, Guid? rewardId = null)
    {
        var daily = _allDailies.Find(d => d.Id == taskId);
        await LogAsync(LogType.ActivityDuration, duration: duration, title: title, taskId: taskId, rewardId: rewardId);
        if (daily != null)
            await RefreshDailyLoggedDurationAsync(daily);
    }

    public async Task TryAutocompleteFromLoggedDurationAsync(Guid taskId)
    {
        var daily = _allDailies.FirstOrDefault(d => d.Id == taskId);
        if (daily == null || daily.AutocompleteTimeThreshold is not TimeSpan threshold || daily.IsCompleteForCurrentPeriod)
            return;

        var loggedDuration = await GetLoggedDurationAsync(daily, daily.GetCurrentPeriodStart());

        if (loggedDuration >= threshold)
        {
            OnAutocompleteTriggered(taskId);
        }
    }

    public async Task<bool> UndoLogEntryAsync(LogEntry entry)
    {
        using var batch = DeferColumnRefresh();
        switch (entry.Type)
        {
            case LogType.HabitIncremented:
            {
                if (entry.TaskId is not Guid taskId) return false;
                var habit = _allHabits.FirstOrDefault(h => h.Id == taskId);
                if (habit == null) return false;

                var delta = entry.CountDelta ?? habit.IncrementAmount;
                habit.Count = Math.Max(0, habit.Count - delta);

                var prev = await _storageService.FindPreviousLogEntryAsync(LogType.HabitIncremented, taskId, null, entry.Id);
                habit.LastCompletedDate = prev?.Timestamp;
                break;
            }
            case LogType.DailyCompleted:
            {
                if (entry.TaskId is not Guid taskId) return false;
                var daily = _allDailies.FirstOrDefault(d => d.Id == taskId);
                if (daily == null) return false;

                // Find the most recent DailyCompleted entry for this task (excluding the one being undone)
                var remainingLatest = await _storageService.FindPreviousLogEntryAsync(LogType.DailyCompleted, taskId, null, entry.Id);

                // Only reverse completion state if we're undoing the latest entry
                // (no remaining entry, or remaining entry is older than the one being undone)
                if (remainingLatest == null || remainingLatest.Timestamp <= entry.Timestamp)
                {
                    if (remainingLatest != null)
                    {
                        var prevLocal = remainingLatest.Timestamp.ToLocalTime();
                        var prevPeriod = daily.GetPeriodStartFor(prevLocal);
                        var currentPeriod = daily.GetCurrentPeriodStart();

                        // If the remaining entry maps to the current period (e.g., after a
                        // cadence change from daily→weekly), push to previous period so the
                        // task appears uncompleted — the user explicitly undid the completion.
                        daily.LastCompletionPeriod = prevPeriod == currentPeriod
                            ? daily.GetPreviousPeriodStart()
                            : prevPeriod;
                    }
                    else
                    {
                        daily.LastCompletionPeriod = null;
                    }
                    daily.DecrementStreak();
                    daily.NotifyPeriodChanged();
                }

                daily.LastCompletedDate = remainingLatest?.Timestamp;
                break;
            }
            case LogType.TodoCompleted:
            {
                if (entry.TaskId is not Guid taskId) return false;
                var todo = _allTodos.FirstOrDefault(t => t.Id == taskId);
                if (todo == null) return false;

                ApplyItemEdit(todo, () => todo.LastCompletedDate = null);
                break;
            }
            case LogType.RewardClaimed:
            {
                if (entry.RewardId is not Guid rewardId) return false;
                var reward = _allRewards.FirstOrDefault(r => r.Id == rewardId);
                if (reward == null) return false;

                if (reward.ClaimCount > 0)
                    reward.ClaimCount--;
                if (!reward.IsRepeatable && reward.ClaimCount == 0)
                    reward.IsClaimed = false;

                var prev = await _storageService.FindPreviousLogEntryAsync(LogType.RewardClaimed, null, rewardId, entry.Id);
                reward.ClaimedAt = prev?.Timestamp;
                break;
            }
            case LogType.ActivityDuration:
                // No state to reverse — just delete the log entry
                break;
            case LogType.DailyStreakProtected:
            {
                if (entry.TaskId is not Guid taskId) return false;
                var daily = _allDailies.FirstOrDefault(d => d.Id == taskId);
                if (daily == null) return false;

                // Roll back LastCompletionPeriod to the value before protection was applied
                if (entry.PreviousLastCompletionPeriod is DateOnly prevPeriod)
                {
                    daily.LastCompletionPeriod = prevPeriod;
                }
                else
                {
                    daily.LastCompletionPeriod = null;
                }
                daily.NotifyPeriodChanged();
                break;
            }
            default:
                return false;
        }

        // Reverse the gold change: subtract gold that was earned, add back gold that was spent
        User.Gold = Math.Max(0, User.Gold - entry.GoldDelta);

        await _storageService.DeleteLogEntryAsync(entry.Id);
        if (entry.Type == LogType.ActivityDuration && _allDailies.Find(d => d.Id == entry.TaskId) is { } loggedDaily)
            await RefreshDailyLoggedDurationAsync(loggedDaily);
        await SaveEditsAsync();
        return true;
    }

    private Task LogAsync(LogType type, TaskBase? task = null, Reward? reward = null, double goldDelta = 0, double? countDelta = null, TimeSpan? duration = null, string? title = null, Guid? taskId = null, Guid? rewardId = null, DateTimeOffset? timestamp = null, DateOnly? previousLastCompletionPeriod = null)
    {
        var entry = new LogEntry
        {
            Id = Guid.NewGuid(),
            Timestamp = timestamp ?? DateTimeOffset.UtcNow,
            Type = type,
            TaskId = taskId ?? task?.Id,
            RewardId = rewardId ?? reward?.Id,
            GoldDelta = goldDelta,
            UserGold = User.Gold, // Capture user's gold after GoldDelta has been applied
            CountDelta = countDelta,
            Duration = duration,
            TitleSnapshot = title ?? task?.Title ?? reward?.Title ?? string.Empty,
            PreviousLastCompletionPeriod = previousLastCompletionPeriod
        };
 
        return _storageService.AddLogEntryAsync(entry);
    }
 
    public async Task RemoveTagFromAllItemsAsync(Guid tagId)
    {
        foreach (var task in _allHabits.Concat<DomainEntity>(_allDailies).Concat(_allTodos))
        {
            if (task.Tags.RemoveAll(t => t.Id == tagId) > 0) MarkItemChanged(task);
        }

        foreach (var reward in _allRewards)
        {
            if (reward.Tags.RemoveAll(t => t.Id == tagId) > 0) MarkItemChanged(reward);
        }

        RefreshFilter();
        await SaveEditsAsync();
    }

    private void AvailableTags_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null)
        {
            foreach (SelectableTag tag in e.NewItems)
            {
                tag.SelectionChanged += RefreshFilter;
            }
        }

        if (e.OldItems != null)
        {
            foreach (SelectableTag tag in e.OldItems)
            {
                tag.SelectionChanged -= RefreshFilter;
            }
        }

        RefreshFilter();
    }

    public void RefreshTasksForNewDay()
    {
        using var batch = DeferColumnRefresh();
        foreach (var daily in _allDailies)
        {
            daily.RefreshForCurrentPeriod();
            daily.NotifyPeriodChanged();
        }

        foreach (var habit in _allHabits)
        {
            habit.RefreshForCurrentPeriod();
        }

        RefreshColumns(Column.Dailies | Column.Habits);
    }

    /// <summary>
    /// Silently protects all daily streaks by advancing their LastCompletionPeriod
    /// to the previous period. Used during vacation mode transitions.
    /// </summary>
    public void ProtectAllStreaks()
    {
        using var batch = DeferColumnRefresh();
        foreach (var daily in _allDailies)
        {
            if (daily.CurrentStreak > 0)
            {
                var previousPeriod = daily.GetPreviousPeriodStart();
                daily.ProtectStreak(previousPeriod);
            }
        }
    }

    public List<DailyTask> GetUncompletedDailiesSinceLastActive(DateOnly lastActiveDate)
    {
        var now = DateTimeOffset.UtcNow.ToLocalTime();
        var lastActiveTime = new DateTimeOffset(lastActiveDate.ToDateTime(new TimeOnly(12, 0)), now.Offset);

        return _allDailies
            .Where(d => !d.IsHidden)
            .Where(d => 
            {
                var currentPeriodStart = d.GetCurrentPeriodStart();
                var lastActivePeriodStart = d.GetPeriodStartFor(lastActiveTime);

                // Only check tasks that are in a NEW period (period changed since last active)
                if (currentPeriodStart == lastActivePeriodStart)
                {
                    return false; // Same period, don't show
                }

                // Show if the daily has a gap — not completed for the previous period or later.
                // This catches both never-completed dailies AND dailies that were completed
                // on the last active day but have a multi-day gap.
                var previousPeriod = d.GetPreviousPeriodStart();
                return d.LastCompletionPeriod is not DateOnly lp || lp < previousPeriod;
            })
            .ToList();
    }

    public async Task RefreshDailyLoggedDurationsAsync()
    {
        var periods = _allDailies.ToDictionary(d => d, d => d.GetCurrentPeriodStart());
        var version = _storageService.ActivityHistoryVersion;
        var totals = await _storageService.GetActivityDurationsSinceAsync(
            periods.ToDictionary(pair => pair.Key.Id, pair => GetLocalPeriodStartOffset(pair.Value)));
        if (version != _storageService.ActivityHistoryVersion) return;
        foreach (var (daily, start) in periods)
        {
            if (start != daily.GetCurrentPeriodStart()) continue;
            _dailyTotals[daily.Id] = (start, version, totals[daily.Id]);
            daily.LoggedDurationForCurrentPeriod = totals[daily.Id];
        }
    }

    public Task RefreshDailyLoggedDurationAsync(Guid taskId)
        => _allDailies.Find(d => d.Id == taskId) is { } daily
            ? RefreshDailyLoggedDurationAsync(daily) : Task.CompletedTask;

    public async Task RefreshDailyLoggedDurationAsync(DailyTask daily)
    {
        if (!_allDailies.Contains(daily))
            return;

        var periodStart = daily.GetCurrentPeriodStart();
        var duration = await GetLoggedDurationAsync(daily, periodStart);
        if (_allDailies.Contains(daily) && daily.GetCurrentPeriodStart() == periodStart)
            daily.LoggedDurationForCurrentPeriod = duration;
    }

    private async Task<TimeSpan> GetLoggedDurationAsync(DailyTask daily, DateOnly periodStart)
    {
        var version = _storageService.ActivityHistoryVersion;
        if (_dailyTotals.TryGetValue(daily.Id, out var cached) && cached.Start == periodStart && cached.Version == version)
            return cached.Duration;
        var duration = await _storageService.GetActivityDurationForTaskSinceAsync(daily.Id, GetLocalPeriodStartOffset(periodStart));
        _dailyTotals[daily.Id] = (periodStart, version, duration);
        return duration;
    }

    private async Task<TimeSpan?> GetAutocompleteRemainingTimeAsync(Guid taskId, DateTimeOffset sessionStartedAt, TimeSpan currentSessionElapsed)
    {
        var daily = _allDailies.FirstOrDefault(d => d.Id == taskId);
        if (daily == null || daily.AutocompleteTimeThreshold is not TimeSpan threshold || daily.IsCompleteForCurrentPeriod)
            return null;

        var periodStart = daily.GetCurrentPeriodStart();
        var periodStartOffset = GetLocalPeriodStartOffset(periodStart);
        var loggedDuration = await GetLoggedDurationAsync(daily, periodStart);
        var currentPeriodSessionElapsed = GetSessionElapsedSince(sessionStartedAt, currentSessionElapsed, periodStartOffset);
        var totalTimeSpent = loggedDuration + currentPeriodSessionElapsed;
        return threshold - totalTimeSpent;
    }

    private static DateTimeOffset GetLocalPeriodStartOffset(DateOnly periodStart)
    {
        var localDateTime = periodStart.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(localDateTime, TimeZoneInfo.Local.GetUtcOffset(localDateTime));
    }

    private static TimeSpan GetSessionElapsedSince(DateTimeOffset sessionStartedAt, TimeSpan currentSessionElapsed, DateTimeOffset since)
    {
        if (currentSessionElapsed <= TimeSpan.Zero)
            return TimeSpan.Zero;

        var sessionEndedAt = sessionStartedAt + currentSessionElapsed;
        if (sessionEndedAt <= since)
            return TimeSpan.Zero;

        var effectiveStart = sessionStartedAt > since ? sessionStartedAt : since;
        return sessionEndedAt - effectiveStart;
    }

    private async void OnAutocompleteTriggered(Guid taskId)
    {
        var daily = _allDailies.FirstOrDefault(d => d.Id == taskId);
        if (daily == null || daily.IsCompleteForCurrentPeriod)
            return;

        ApplyItemEdit(daily, () => daily.Complete());
        var rewardAmount = daily.GetGoldRewardWithBonus();
        AddGold(rewardAmount);
        _ = SaveEditsAsync();
        await LogDailyCompletedAsync(daily, rewardAmount);

        NotificationService.Show(
            "Task Auto-Completed",
            $"\"{daily.Title}\" completed! +{rewardAmount:0.#}g");
    }
}



