using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.App.ViewModels;

/// <summary>
/// Turns the agent's event stream of one turn into activity blocks in the chat.
/// Returns the finished tool steps so the caller can persist them; thoughts, intents and retries are live-only.
/// </summary>
internal sealed class ActivityTracker(TimeProvider clock, Action<MessageViewModel> addMessage)
{
    private readonly List<ActivityStepViewModel> _running = [];
    private readonly Dictionary<string, ActivityStepViewModel> _thoughts = [];
    private ActivityBlockViewModel? _block;
    private ActivityBlockViewModel? _lastBlock;
    private ActivityStepViewModel? _lastThought;
    private string? _lastIntent;

    public bool HasOpenBlock => _block is not null;

    /// <summary>Latest intent text of the agent (what it is about to do), if any.</summary>
    public string? CurrentIntent { get; private set; }

    public bool HadThoughts { get; private set; }

    /// <summary>Applies an activity event; other events are ignored. Returns the steps that became final.</summary>
    public IReadOnlyList<ChatMessage> Handle(AgentEvent evt)
    {
        switch (evt)
        {
            case AgentReasoningDelta delta when !string.IsNullOrEmpty(delta.Text):
                Thought(delta.Id).AppendBody(delta.Text, clock);
                break;
            case AgentReasoning thought when !string.IsNullOrWhiteSpace(thought.Text):
                Thought(thought.Id).SetBody(thought.Text);
                break;
            case AgentIntent intent when intent.Text != _lastIntent:
                _lastIntent = CurrentIntent = intent.Text;
                EndThought();
                Add(new ActivityStepViewModel(ActivityKind.Intent, intent.Text, StepState.Succeeded, clock.GetUtcNow()));
                break;
            case AgentRetry retry:
                EndThought();
                Add(new ActivityStepViewModel(ActivityKind.Retry, Loc.T("Wiederholung", "Retry") + (string.IsNullOrWhiteSpace(retry.Reason) ? string.Empty : ": " + retry.Reason), StepState.Unknown, clock.GetUtcNow()));
                break;
            case AgentToolStarted start:
                EndThought();
                var tool = new ActivityStepViewModel(ActivityKind.Tool, MainViewModel.DescribeTool(start), StepState.Running, clock.GetUtcNow())
                {
                    CallId = start.CallId,
                    Depth = start.Depth,
                    ToolName = start.ToolName,
                    Arguments = IsEmptyArguments(start.Arguments) ? null : ActivityLimits.Shorten(start.Arguments, ActivityLimits.LiveMax),
                };
                _running.Add(tool);
                Add(tool);
                break;
            case AgentToolProgress progress when !string.IsNullOrWhiteSpace(progress.Text):
                Find(progress.CallId, null, ActivityKind.Tool)?.AppendBody(progress.Text + "\n", clock);
                break;
            case AgentToolCompleted done:
                return Complete(Find(done.CallId, done.ToolName, ActivityKind.Tool) ?? AddFinished(done), done.Success, done.Result);
            case AgentSubagentStarted subStart:
                EndThought();
                var run = new ActivityStepViewModel(ActivityKind.Subagent, subStart.Name, StepState.Running, clock.GetUtcNow())
                {
                    CallId = subStart.CallId,
                    ToolName = subStart.Name,
                };
                _running.Add(run);
                Add(run);
                break;
            case AgentSubagentCompleted subDone:
                var agent = Find(subDone.CallId, subDone.Name, ActivityKind.Subagent);
                if (agent is null)
                {
                    agent = new ActivityStepViewModel(ActivityKind.Subagent, subDone.Name, StepState.Running, clock.GetUtcNow()) { CallId = subDone.CallId, ToolName = subDone.Name };
                    Add(agent);
                }

                return Complete(agent, subDone.Success, subDone.Error);
        }

        return [];
    }

    /// <summary>Ends the open block (folds it) and returns steps that never finished, stored without a result.</summary>
    public IReadOnlyList<ChatMessage> Close()
    {
        if (_block is null)
        {
            return [];
        }

        EndThought();
        var unfinished = _running.Select(ToMessage).ToList();
        _running.Clear();
        _thoughts.Clear();
        _block.Complete();
        _block = null;
        return unfinished;
    }

    /// <summary>Call once the turn is over: notes on the last block that the model gave no thoughts.</summary>
    public void Finish()
    {
        if (!HadThoughts)
        {
            _lastBlock?.ShowNoThoughts();
        }
    }

    private ActivityStepViewModel Thought(string id)
    {
        if (_thoughts.TryGetValue(id, out var existing))
        {
            return existing;
        }

        EndThought();
        HadThoughts = true;
        var step = new ActivityStepViewModel(ActivityKind.Thought, Loc.T("Gedanken", "Thinking"), StepState.Running, clock.GetUtcNow())
        {
            ThoughtId = id,
            IsExpanded = true,
        };
        _thoughts[id] = step;
        _lastThought = step;
        Add(step);
        return step;
    }

    /// <summary>A finished thought only keeps a few lines unless the user opens it.</summary>
    private void EndThought()
    {
        if (_lastThought is { } thought)
        {
            thought.Flush();
            thought.State = StepState.Succeeded;
            thought.IsExpanded = false;
            _lastThought = null;
        }
    }

    private void Add(ActivityStepViewModel step)
    {
        if (_block is null)
        {
            _block = new ActivityBlockViewModel(isLive: true);
            _lastBlock = _block;
            addMessage(MessageViewModel.ForActivity(_block, clock.GetUtcNow()));
        }

        _block.Steps.Add(step);
    }

    private ActivityStepViewModel? Find(string? callId, string? name, ActivityKind kind) =>
        !string.IsNullOrEmpty(callId)
            ? _running.FirstOrDefault(s => s.CallId == callId)
            : name is null ? null : _running.FirstOrDefault(s => s.Kind == kind && s.ToolName == name);

    private ActivityStepViewModel AddFinished(AgentToolCompleted done)
    {
        var step = new ActivityStepViewModel(ActivityKind.Tool, done.ToolName, StepState.Running, clock.GetUtcNow()) { CallId = done.CallId, ToolName = done.ToolName };
        _running.Add(step);
        Add(step);
        return step;
    }

    private IReadOnlyList<ChatMessage> Complete(ActivityStepViewModel step, bool success, string? result)
    {
        _running.Remove(step);
        step.Flush();
        step.State = success ? StepState.Succeeded : StepState.Failed;
        step.Result = ActivityLimits.Shorten(result, ActivityLimits.LiveMax);
        step.Duration = clock.GetUtcNow() - step.StartedAt;
        return [ToMessage(step)];
    }

    private static ChatMessage ToMessage(ActivityStepViewModel step) => new(ChatRole.Tool, step.Title, step.StartedAt)
    {
        Kind = step.Kind == ActivityKind.Subagent ? ActivityKinds.Subagent : null,
        Arguments = ActivityLimits.Shorten(step.Arguments, ActivityLimits.StoredMax),
        Result = ActivityLimits.Shorten(step.Result, ActivityLimits.StoredMax),
        Success = step.State switch { StepState.Succeeded => true, StepState.Failed => false, _ => null },
        DurationMs = step.Duration is { } d ? (long)d.TotalMilliseconds : null,
        Depth = step.Depth,
    };

    private static bool IsEmptyArguments(string? arguments) => string.IsNullOrWhiteSpace(arguments) || arguments == "{}";
}
