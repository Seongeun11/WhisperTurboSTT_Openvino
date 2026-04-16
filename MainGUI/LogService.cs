using System;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using System.Threading.Tasks;
using System.Linq;
using CommunityToolkit.Mvvm.Input;


namespace MainGUI;

// 1. 로그 한 줄의 데이터를 담는 가벼운 클래스 (Model)

public class LogEntry
{
    public string Timestamp { get; set; } = DateTime.Now.ToString("HH:mm:ss");
    public string? Message { get; set; }
    public string? Level { get; set; } // "INFO", "ERROR" 등
    
}   

// 2. 로그를 관리하고 배달하는 집사 클래스 (Service)
public class LogService
{
    // 싱글톤 패턴: 어디서든 LogService.Instance로 접근 가능
    public static LogService Instance { get; } = new();
  
    // GUI의 ListBox 등이 바라볼 데이터 소스
    public ObservableCollection<LogEntry> Logs { get; } = new();
    //public ICommand CopyAllLogsCommand { get; }
    public IAsyncRelayCommand CopyAllLogsCommand { get; }
    private LogService()
    {
        CopyAllLogsCommand = new AsyncRelayCommand(CopyAllLogs);
    }
    // 전용 로그 추가 메서드
    public void AddLog(string message, string level = "INFO")
    {
        // 작업 스레드(Whisper 실행 중)에서 호출되어도 UI가 깨지지 않도록 Dispatcher 사용
        Dispatcher.UIThread.Post(() => 
        {
            // 최신 로그를 맨 위에 삽입 (0번 인덱스)
            Logs.Insert(0, new LogEntry 
            { 
                Message = message, 
                Level = level 
            });
            
            // 너무 많이 쌓이면 메모리 관리를 위해 오래된 로그 삭제 (선택 사항)
            if (Logs.Count > 500) Logs.RemoveAt(Logs.Count - 1);
        });
    }
    
    private async Task CopyAllLogs()
{
    if (Logs.Count == 0)
        return;

    var fullText = string.Join(Environment.NewLine,
        Logs.Select(l =>
            $"{l.Timestamp} | {l.Level} | {l.Message}"));

    var mainWindow = (App.Current?.ApplicationLifetime 
        as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
        ?.MainWindow;

    if (mainWindow == null)
        return;

    await mainWindow.Clipboard!.SetTextAsync(fullText);
    AddLog("📋 전체 로그가 클립보드에 복사되었습니다.");
}
}