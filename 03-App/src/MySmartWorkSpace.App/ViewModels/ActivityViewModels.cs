using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.App.ViewModels;

public enum ActivityKind
{
    Thought,
    Intent,
    Tool,
    Retry,
    Subagent,
}

public enum StepState
{
    Running,
    Succeeded,
    Failed,

    /// <summary>No result known (old chats, or the turn ended before the step finished).</summary>
    Unknown,
}

/// <summary>One line in the activity block: a thought, a tool call, a retry or a sub-agent run.</summary>
public sealed class ActivityStepViewModel : ObservableObject
{
    /// <summary>Minimum time between two UI refreshes of a streaming text.</summary>
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(100);

    private readonly StringBuilder _body = new();
    private long _lastRefresh;
    private bool _refreshed;
    private StepState _state;
    private string? _result;
    private string? _arguments;
    private string _title;
    private TimeSpan? _duration;
    private bool _isExpanded;

    public ActivityStepViewModel(ActivityKind kind, string title, StepState state, DateTimeOffset startedAt)
    {
        Kind = kind;
        _title = title;
        _state = state;
        StartedAt = startedAt;
    }

    public ActivityKind Kind { get; }

    public DateTimeOffset StartedAt { get; }

    /// <summary>Id of the tool call or sub-agent run (null for thoughts and old chats).</summary>
    public string? CallId { get; init; }

    /// <summary>Id of the model's thought this step shows.</summary>
    public string? ThoughtId { get; init; }

    /// <summary>Nesting level; sub-agent steps are indented.</summary>
    public int Depth { get; init; }

    public string ToolName { get; init; } = string.Empty;

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public StepState State
    {
        get => _state;
        set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(IsFailed));
            }
        }
    }

    public bool IsRunning => State == StepState.Running;

    public bool IsFailed => State == StepState.Failed;

    public string? Arguments
    {
        get => _arguments;
        set
        {
            if (SetProperty(ref _arguments, value))
            {
                OnPropertyChanged(nameof(HasDetails));
            }
        }
    }

    public string? Result
    {
        get => _result;
        set
        {
            if (SetProperty(ref _result, value))
            {
                OnPropertyChanged(nameof(HasDetails));
            }
        }
    }

    /// <summary>Streaming text of a thought (or progress of a tool). Refreshes are throttled while text arrives.</summary>
    public string Body => _body.ToString();

    public TimeSpan? Duration
    {
        get => _duration;
        set
        {
            if (SetProperty(ref _duration, value))
            {
                OnPropertyChanged(nameof(DurationText));
            }
        }
    }

    public string DurationText => Duration is { } d ? FormatDuration(d) : string.Empty;

    public bool HasDetails => !string.IsNullOrEmpty(Arguments) || !string.IsNullOrEmpty(Result) || _body.Length > 0;

    /// <summary>Shows the full text; collapsed steps show only a few lines.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public bool IsIndented => Depth > 0;

    public double IndentWidth => Depth * 20;

    public void AppendBody(string text, TimeProvider clock)
    {
        _body.Append(text);
        var now = clock.GetTimestamp();
        if (!_refreshed || clock.GetElapsedTime(_lastRefresh, now) >= RefreshInterval)
        {
            Refresh(now);
        }
    }

    public void SetBody(string text)
    {
        _body.Clear().Append(text);
        Refresh(_lastRefresh);
    }

    /// <summary>Publishes text that is still waiting for the next throttled refresh.</summary>
    public void Flush()
    {
        if (_body.Length > 0)
        {
            Refresh(_lastRefresh);
        }
    }

    private void Refresh(long timestamp)
    {
        _refreshed = true;
        _lastRefresh = timestamp;
        OnPropertyChanged(nameof(Body));
        OnPropertyChanged(nameof(HasDetails));
    }

    internal static string FormatDuration(TimeSpan d)
    {
        var seconds = (int)Math.Round(d.TotalSeconds);
        if (d < TimeSpan.FromSeconds(1))
        {
            return Loc.T($"{(int)d.TotalMilliseconds} ms", $"{(int)d.TotalMilliseconds} ms");
        }

        return seconds < 60
            ? Loc.T($"{seconds} s", $"{seconds} s")
            : Loc.T($"{seconds / 60} Min {seconds % 60} s", $"{seconds / 60} min {seconds % 60} s");
    }

    /// <summary>Step restored from a persisted chat message.</summary>
    internal static ActivityStepViewModel From(ChatMessage message) =>
        new(message.Kind == ActivityKinds.Subagent ? ActivityKind.Subagent : ActivityKind.Tool,
            message.Text,
            message.Success switch { true => StepState.Succeeded, false => StepState.Failed, null => StepState.Unknown },
            message.Timestamp)
        {
            Depth = message.Depth,
            Arguments = message.Arguments,
            Result = message.Result,
            Duration = message.DurationMs is { } ms ? TimeSpan.FromMilliseconds(ms) : null,
        };
}

/// <summary>
/// The steps of one run of agent work between two chat texts. Open and showing everything while Sparky works,
/// folded to a one-line summary afterwards.
/// </summary>
public sealed class ActivityBlockViewModel : ObservableObject
{
    private bool _isLive;
    private bool _isExpanded;
    private bool _touched;
    private bool _showNoThoughtsNote;

    public ActivityBlockViewModel(bool isLive)
    {
        _isLive = isLive;
        _isExpanded = isLive;
        Steps.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
            {
                foreach (ActivityStepViewModel step in e.NewItems)
                {
                    step.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName is nameof(ActivityStepViewModel.State) or nameof(ActivityStepViewModel.Duration))
                        {
                            RaiseSummary();
                        }
                    };
                }
            }

            RaiseSummary();
        };
    }

    public ObservableCollection<ActivityStepViewModel> Steps { get; } = [];

    public bool IsLive
    {
        get => _isLive;
        private set
        {
            if (SetProperty(ref _isLive, value))
            {
                RaiseSummary();
            }
        }
    }

    /// <summary>Set by the user's click; once the user chose, the block no longer folds on its own.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                _touched = true;
            }
        }
    }

    /// <summary>Hint shown once a run without any thoughts is finished (the model does not deliver them).</summary>
    public bool ShowNoThoughtsNote
    {
        get => _showNoThoughtsNote;
        private set => SetProperty(ref _showNoThoughtsNote, value);
    }

    /// <summary>Tool calls and sub-agent runs; thoughts, intents and retries are not counted.</summary>
    public int StepCount => Steps.Count(s => s.Kind is ActivityKind.Tool or ActivityKind.Subagent);

    public int ErrorCount => Steps.Count(s => s.IsFailed && (s.Kind is ActivityKind.Tool or ActivityKind.Subagent));

    public TimeSpan TotalDuration => Steps.Where(s => (s.Kind is ActivityKind.Tool or ActivityKind.Subagent) && s.Depth == 0)
        .Aggregate(TimeSpan.Zero, (sum, s) => sum + (s.Duration ?? TimeSpan.Zero));

    public bool HasThoughts => Steps.Any(s => s.Kind == ActivityKind.Thought);

    public string Summary
    {
        get
        {
            var count = StepCount;
            if (count == 0)
            {
                return IsLive ? Loc.T("Sparky überlegt …", "Sparky is thinking …") : Loc.T("Gedanken", "Thoughts");
            }

            var parts = new List<string>
            {
                IsLive ? Loc.T("Sparky arbeitet", "Sparky is working") : string.Empty,
                count == 1 ? Loc.T("1 Schritt", "1 step") : Loc.T($"{count} Schritte", $"{count} steps"),
            };
            if (TotalDuration >= TimeSpan.FromSeconds(1))
            {
                parts.Add(ActivityStepViewModel.FormatDuration(TotalDuration));
            }

            var errors = ErrorCount;
            if (errors > 0)
            {
                parts.Add(errors == 1 ? Loc.T("1 Fehler", "1 error") : Loc.T($"{errors} Fehler", $"{errors} errors"));
            }

            return string.Join(" · ", parts.Where(p => p.Length > 0));
        }
    }

    public void RefreshLabels() => RaiseSummary();

    /// <summary>Ends the live phase: flushes streaming text, closes unfinished steps and folds the block (unless the user opened it).</summary>
    public void Complete()
    {
        foreach (var step in Steps)
        {
            step.Flush();
            if (step.IsRunning)
            {
                step.State = StepState.Unknown;
            }

            if (step.Kind == ActivityKind.Thought)
            {
                step.IsExpanded = false;
            }
        }

        IsLive = false;
        if (!_touched)
        {
            SetProperty(ref _isExpanded, false, nameof(IsExpanded));
        }
    }

    /// <summary>Marks a finished run in which the model delivered no thoughts at all.</summary>
    public void ShowNoThoughts() => ShowNoThoughtsNote = StepCount > 0 && !HasThoughts;

    internal static ActivityBlockViewModel FromMessages(IEnumerable<ChatMessage> messages)
    {
        var block = new ActivityBlockViewModel(isLive: false);
        foreach (var message in messages)
        {
            block.Steps.Add(ActivityStepViewModel.From(message));
        }

        return block;
    }

    private void RaiseSummary()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(StepCount));
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(HasThoughts));
    }
}
