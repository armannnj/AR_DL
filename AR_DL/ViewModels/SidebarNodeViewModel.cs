using AR_DL.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AR_DL.ViewModels;

public sealed partial class SidebarNodeViewModel : ObservableObject
{
    public string Title { get; init; } = string.Empty;
    public string IconGlyph { get; init; } = "\uE896";
    public string AccentHex { get; init; } = "#38BDF8";
    public SidebarFilterType FilterType { get; init; }
    public FileCategory? CategoryFilter { get; init; }
    public string? QueueFilter { get; init; }
    public bool IsChild { get; init; }

    [ObservableProperty] private int _count;
    [ObservableProperty] private bool _isSelected;
}
