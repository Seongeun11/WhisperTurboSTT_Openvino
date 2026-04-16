using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using System;
using MainGUI.ViewModels;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Platform.Storage;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;

namespace MainGUI.ViewModels;

/*public partial class MainWindowViewModel : ViewModelBase
{
    public string Greeting { get; } = "Welcome to Avalonia!";
}*/

public class MainWindowViewModel : INotifyPropertyChanged
{
    private string _inputPath = "선택된 파일 없음";
    private string _statusText = "대기 중";
    
     public string InputPath
    {
        get => _inputPath;
        set { _inputPath = value; OnPropertyChanged(); }
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            _statusText = value;
            OnPropertyChanged();
        }
    }
    //서브창 닫기
    private LogWindow? _activeLogWindow;
    public ICommand RunCommand { get; }
    public ICommand OpenLogWindowCommand { get; }
    public ICommand SelectFileCommand { get; }
    // 버튼이 활성화될 조건: 처리 중이 아닐 때만 true
    public bool CanExecute => !IsProcessing;
    
    //버튼 잠구기
    private bool _isProcessing;
    
    public MainWindowViewModel()
    {
        
        //tFileCommand = new RelayCommand(async () => await SelectFile());
        //SelectFileCommand = new AsyncRelayCommand(SelectFile);
        SelectFileCommand = new AsyncRelayCommand(SelectFile, () => !IsProcessing);
        OpenLogWindowCommand = new RelayCommand(OpenLogWindow);
        //RunCommand = new RelayCommand(async () => await RunWhisper());
        RunCommand = new AsyncRelayCommand(RunWhisper, () => !IsProcessing);
        //RunCommand = new RelayCommand(RunWhisper);
    }


public bool IsProcessing
{
    get => _isProcessing;
    set
    {
        _isProcessing = value;
        // 속성 변경 알림 (ReactiveUI 등을 사용 중이라면 RaiseAndSetIfChanged)
        OnPropertyChanged(nameof(IsProcessing));
        // 버튼의 활성화 상태를 결정하는 '실행 가능 여부'도 같이 업데이트
        //OnPropertyChanged(nameof(CanExecute));
        ((AsyncRelayCommand)RunCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)SelectFileCommand).NotifyCanExecuteChanged();
    }
}
// 진행률 (0 ~ 100)
private double _progressValue;
public double ProgressValue
{
    get => _progressValue;
    set 
    { 
        _progressValue = value; 
        OnPropertyChanged(); 
    }
}

    private async Task SelectFile()
{
    var topLevel = TopLevel.GetTopLevel(App.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
        ? desktop.MainWindow
        : null);

    if (topLevel == null) return;

    var files = await topLevel.StorageProvider.OpenFilePickerAsync(
        new FilePickerOpenOptions
        {
            Title = "음성 파일 선택",
            AllowMultiple = false
        });

    if (files.Count > 0)
    {
        InputPath = files[0].Path.LocalPath;
    }
}


public void OpenLogWindow()
{
    // 이미 창이 열려있다면 닫고 새로 열거나, 그냥 포커스만 줄 수도 있습니다.
    if (_activeLogWindow != null)
    {
        _activeLogWindow.Activate();
        return;
    }

    _activeLogWindow = new LogWindow 
    { 
        DataContext = LogService.Instance 
    };

    // 로그 창이 사용자에 의해 직접 닫혔을 때 참조를 비워줍니다.
    _activeLogWindow.Closed += (s, e) => _activeLogWindow = null;
    
    _activeLogWindow.Show();
}

public void CloseAllDependentWindows()
{
    _activeLogWindow?.Close();
}
   private async Task RunWhisper()
{
    if (string.IsNullOrEmpty(InputPath) || InputPath == "선택된 파일 없음")
    {
        StatusText = "파일을 먼저 선택하세요.";
        return;
    }

    try
    {
        IsProcessing = true; // 버튼 잠금 &시작 로딩바 시작
        ProgressValue = 0;   // 초기화
        StatusText = "Whisper AI 엔진 실행 중...";
       
        // 1. WhisperRunner 실행 (별도 스레드에서 실행하여 UI 프리징 방지)
        double elapsedSeconds = await Task.Run(async () =>
        {
            var runner = new WhisperRunner();
         
            
            return await runner.RunAsync(InputPath);
        });

        StatusText = $"완료! (소요 시간: {elapsedSeconds:F2}초)";
        ProgressValue = 100; // 완료 시 끝까지 채움
    }
    catch (Exception ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        
        // MyService에서 던진(throw) 에러 메시지가 여기로 들어옵니다.
        // ex.InnerException이 있으면 더 구체적인 원인을 보여줍니다.
        string displayError = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
        StatusText = $"오류 발생: {message}";
        LogService.Instance.AddLog($"오류 발생: {message}");
        
        // 디버깅을 위해 콘솔에도 출력
        //System.Diagnostics.Debug.WriteLine(ex.ToString());
    }
    finally
    {
        IsProcessing = false; // 작업이 성공하든 실패하든 마지막엔 버튼 잠금 해제
        LogService.Instance.AddLog("✅ 작업 종료. 버튼 잠금이 해제되었습니다.");
    }
}

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
    
}