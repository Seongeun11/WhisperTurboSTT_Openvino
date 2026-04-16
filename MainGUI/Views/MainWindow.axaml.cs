using Avalonia.Controls;
using MainGUI.ViewModels;
namespace MainGUI.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainWindowViewModel();
    }
    protected override void OnClosed(System.EventArgs e)
    {
        base.OnClosed(e);

        // DataContext를 ViewModel로 형변환하여 메서드 호출
        if (DataContext is MainWindowViewModel vm)
        {
            vm.CloseAllDependentWindows();
        }
    }
}