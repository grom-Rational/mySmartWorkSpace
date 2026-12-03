using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.App.ViewModels;

/// <summary>A collapsible block of the sidebar (header with chevron and count).</summary>
public class SidebarSection : ObservableObject
{
    private readonly Action<bool>? _persist;
    private bool _isCollapsed;
    private int _count;

    public SidebarSection(bool isCollapsed = false, Action<bool>? persist = null)
    {
        _isCollapsed = isCollapsed;
        _persist = persist;
        ToggleCollapseCommand = new RelayCommand(() => IsCollapsed = !IsCollapsed);
    }

    public RelayCommand ToggleCollapseCommand { get; }

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (SetProperty(ref _isCollapsed, value))
            {
                OnPropertyChanged(nameof(IsExpanded));
                _persist?.Invoke(value);
            }
        }
    }

    public bool IsExpanded => !IsCollapsed;

    /// <summary>Number of entries; stays visible in the header while the section is collapsed.</summary>
    public int Count
    {
        get => _count;
        protected set => SetProperty(ref _count, value);
    }

    /// <summary>For sections whose entries are managed elsewhere (plugins).</summary>
    public void SetCount(int count) => Count = count;

    public virtual void RefreshLabels()
    {
    }
}

/// <summary>
/// A collapsible list that shows only the first <c>limit</c> entries plus "N weitere" / "Weniger".
/// The selected entry always stays visible: it takes the place of the last shown entry.
/// </summary>
public sealed class SidebarSection<T> : SidebarSection where T : class
{
    private readonly ObservableCollection<T> _items;
    private readonly int _limit;
    private readonly Func<T?> _selected;
    private bool _showAll;

    public SidebarSection(ObservableCollection<T> items, int limit, Func<T?>? selected = null, bool isCollapsed = false, Action<bool>? persist = null)
        : base(isCollapsed, persist)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        _items = items;
        _limit = limit;
        _selected = selected ?? (() => null);
        ToggleShowAllCommand = new RelayCommand(() => ShowAll = !ShowAll);
        items.CollectionChanged += OnItemsChanged;
        Refresh();
    }

    /// <summary>What the list shows.</summary>
    public ObservableCollection<T> VisibleItems { get; } = [];

    public RelayCommand ToggleShowAllCommand { get; }

    /// <summary>True after "N weitere" was clicked; not remembered across restarts.</summary>
    public bool ShowAll
    {
        get => _showAll;
        set
        {
            if (SetProperty(ref _showAll, value))
            {
                Refresh();
            }
        }
    }

    public int HiddenCount => Math.Max(0, _items.Count - VisibleItems.Count);

    /// <summary>The "N weitere" / "Weniger" link is needed.</summary>
    public bool CanToggleMore => _items.Count > _limit;

    public string MoreText => ShowAll
        ? Loc.T("Weniger", "Less")
        : Loc.T($"{HiddenCount} weitere", $"{HiddenCount} more");

    /// <summary>Recomputes the visible entries, e.g. after the selection changed.</summary>
    public void Refresh()
    {
        List<T> wanted = ShowAll || _items.Count <= _limit ? new List<T>(_items) : _items.Take(_limit).ToList();
        if (!ShowAll && _selected() is { } selected && _items.Contains(selected) && !wanted.Contains(selected))
        {
            wanted[^1] = selected;
        }

        Sync(VisibleItems, wanted);
        Count = _items.Count;
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(CanToggleMore));
        OnPropertyChanged(nameof(MoreText));
    }

    public override void RefreshLabels() => OnPropertyChanged(nameof(MoreText));

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    /// <summary>Brings <paramref name="target"/> to <paramref name="wanted"/> with single moves, so a ListBox keeps its selection.</summary>
    private static void Sync(ObservableCollection<T> target, List<T> wanted)
    {
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < target.Count && EqualityComparer<T>.Default.Equals(target[i], wanted[i]))
            {
                continue;
            }

            var existing = -1;
            for (var j = i + 1; j < target.Count; j++)
            {
                if (EqualityComparer<T>.Default.Equals(target[j], wanted[i]))
                {
                    existing = j;
                    break;
                }
            }

            if (existing >= 0)
            {
                target.Move(existing, i);
            }
            else
            {
                target.Insert(i, wanted[i]);
            }
        }

        while (target.Count > wanted.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }
}
