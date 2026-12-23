using System.Collections.ObjectModel;
using AR_DL.Engine;
using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AR_DL.ViewModels;

public sealed partial class QueueEditorItem : ObservableObject
{
    public string Name { get; }

    [ObservableProperty] private int _maxConcurrentDownloads;
    [ObservableProperty] private bool _isScheduleEnabled;
    [ObservableProperty] private string _startTime = "02:00";
    [ObservableProperty] private string _stopTime = "07:00";
    [ObservableProperty] private bool _stopAllOnScheduleEnd;
    [ObservableProperty] private bool _isRunning;

    public QueueEditorItem(DownloadQueue q)
    {
        Name = q.Name;
        MaxConcurrentDownloads = q.MaxConcurrentDownloads;
        IsScheduleEnabled = q.IsScheduleEnabled;
        StartTime = q.StartTime;
        StopTime = q.StopTime;
        StopAllOnScheduleEnd = q.StopAllOnScheduleEnd;
        IsRunning = q.IsRunning;
    }

    public DownloadQueue ToModel() => new()
    {
        Name = Name,
        MaxConcurrentDownloads = Math.Clamp(MaxConcurrentDownloads, 1, 10),
        IsScheduleEnabled = IsScheduleEnabled,
        StartTime = StartTime.Trim(),
        StopTime = StopTime.Trim(),
        StopAllOnScheduleEnd = StopAllOnScheduleEnd,
        IsRunning = IsRunning
    };
}

public sealed partial class SchedulerViewModel : ObservableObject
{
    private readonly DownloadManagerService _manager;

    public ObservableCollection<QueueEditorItem> Queues { get; } = [];
    [ObservableProperty] private QueueEditorItem? _selectedQueue;

    public event Action<bool>? RequestClose;

    public SchedulerViewModel(DownloadManagerService manager)
    {
        _manager = manager;
        foreach (var q in manager.GetQueues())
            Queues.Add(new QueueEditorItem(q));

        SelectedQueue = Queues.FirstOrDefault();
    }

    [RelayCommand]
    private void StartSelectedQueue()
    {
        if (SelectedQueue is null) return;
        SelectedQueue.IsRunning = true;
        _manager.StartQueue(SelectedQueue.Name);
    }

    [RelayCommand]
    private void StopSelectedQueue()
    {
        if (SelectedQueue is null) return;
        SelectedQueue.IsRunning = false;
        _manager.StopQueue(SelectedQueue.Name);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        foreach (var q in Queues)
            await _manager.SaveQueueAsync(q.ToModel());
        RequestClose?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);
}
