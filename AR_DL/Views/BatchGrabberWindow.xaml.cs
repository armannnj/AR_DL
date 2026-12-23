using System.Windows;
using AR_DL.ViewModels;

namespace AR_DL.Views;

public partial class BatchGrabberWindow : Window
{
    public BatchGrabberWindow(BatchGrabberViewModel viewModel)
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
