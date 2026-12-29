using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AR_DL.Localization;

namespace AR_DL.Views;

public partial class LanguageSelectorWindow : Window
{
    public string SelectedLanguageCode { get; private set; }

    public LanguageSelectorWindow(string initialCode)
    {
        InitializeComponent();

        var initial = LocalizationService.ResolveLanguage(initialCode);
        SelectedLanguageCode = initial.Code;
        LocalizationService.ApplyLanguage(initial.Code);

        LanguageListBox.ItemsSource = LocalizationService.SupportedLanguages;
        LanguageListBox.SelectedItem = initial;
    }

    private void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageListBox.SelectedItem is LanguageOption option)
        {
            SelectedLanguageCode = option.Code;
            LocalizationService.ApplyLanguage(option.Code);
        }
    }

    private void OnLanguageDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LanguageListBox.SelectedItem is LanguageOption option)
        {
            SelectedLanguageCode = option.Code;
            DialogResult = true;
            Close();
        }
    }

    private void OnContinueClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
