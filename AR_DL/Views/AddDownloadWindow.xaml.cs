using System.Windows;
using AR_DL.ViewModels;

namespace AR_DL.Views;

public partial class AddDownloadWindow : Window
{
    public AddDownloadWindow(AddDownloadViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose += result =>
        {
            DialogResult = result;
            Close();
        };
    }
}
