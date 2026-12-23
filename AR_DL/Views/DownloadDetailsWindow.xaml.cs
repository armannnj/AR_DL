using System.Diagnostics;
using System.IO;
using System.Windows;
using AR_DL.Engine;
using AR_DL.Models;
using AR_DL.ViewModels;

namespace AR_DL.Views;

public partial class DownloadDetailsWindow : Window
{
    private readonly DownloadManagerService _manager;
    private readonly DownloadItemViewModel _itemVm;

    public DownloadDetailsWindow(DownloadManagerService manager, DownloadItemViewModel itemVm)
    {
        InitializeComponent();
        _manager = manager;
        _itemVm = itemVm;
        DataContext = itemVm;

        foreach (var entry in _manager.GetTelemetryLog(_itemVm.Id))
            TelemetryListBox.Items.Add(entry);

        _manager.TelemetryLogged += OnTelemetryLogged;
        Closed += (_, _) => _manager.TelemetryLogged -= OnTelemetryLogged;
    }

    private void OnTelemetryLogged(DownloadItem item, string entry)
    {
        if (item.Id != _itemVm.Id) return;
        Dispatcher.BeginInvoke(() =>
        {
            TelemetryListBox.Items.Add(entry);
            if (TelemetryListBox.Items.Count > 150)
                TelemetryListBox.Items.RemoveAt(0);
            TelemetryListBox.ScrollIntoView(entry);
        });
    }

    private void OnResumeClick(object sender, RoutedEventArgs e) => _manager.StartDownload(_itemVm.Id);
    private void OnPauseClick(object sender, RoutedEventArgs e) => _manager.PauseDownload(_itemVm.Id);

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_itemVm.FinalFilePath))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_itemVm.FinalFilePath}\"") { UseShellExecute = true });
        else if (Directory.Exists(_itemVm.SaveDirectory))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_itemVm.SaveDirectory}\"") { UseShellExecute = true });
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
