namespace MainGUI.ViewModels; // ViewModel과 같은 네임스페이스 사용

using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Management;
using System.Text.RegularExpressions;
using System.Text;
using System.Diagnostics;
using FFMpegCore;
using Whisper.net;
using WebRtcVadSharp;
using NAudio.Wave;


//빌드 명령어
/*
//  dotnet publish -c Release -r win-x64 --self-contained true

    dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
*/
public class MyService
{
    // 1. 실행 폴더(data)의 상위 폴더 경로 추출
    
    // 1. 프로그램 실행 위치 (기본 루트)
    
    public static readonly string baseDir = PathHelper.GetAppRoot();
   
    // 2. GGML 베이스 모델 경로 (whisper\whisper-small 폴더 안)
    public string modelPath = Path.Combine(baseDir, "Models","whisper","whisper-large-v3-turbo", "ggml-large-v3-turbo.bin");

    // 3. OpenVINO 인코더 경로 (GPU\intel-openvino 폴더 안)
    public string openVinoXmlPath = Path.Combine(baseDir, "Models","whisper","large-v3-turbo-encoder-openvino", "large-v3-turbo-encoder-openvino.xml");

    
    public string wavFile = "temp_audio.wav";


    //whisper 필드추가
    private static WhisperFactory? _factory; //whisper 모델 등록
    
    //private static WhisperProcessor _processor;
    private static NumberStabilizer stabilizer = new NumberStabilizer();
    private static readonly object _lock = new object();
    
        
        

    public Stopwatch totalStopwatch = Stopwatch.StartNew();
    //n-gram 기반 단어교정
    private readonly ReligionStabilizer _religionStabilizer;
    private readonly NumberStabilizer _numberStabilizer;
    private readonly SubtitlePostProcessor _postProcessor;
    private readonly VadSegmenter _vad;

    public MyService (VadSegmenter vad)
    {
        _religionStabilizer  =  new ReligionStabilizer(baseDir,"천심원장");
        _numberStabilizer = new NumberStabilizer();
        _postProcessor = new SubtitlePostProcessor(
        _religionStabilizer,
        _numberStabilizer
        );
        _vad = vad;
    }
    public void Vad_Start()
    {
        _vad.Detect(wavFile);
    }

//겹침 안정화

public static void RemoveCrossSegmentDup(List<Caption> caps)
{
    for (int i = 1; i < caps.Count; i++)
    {
        var prev = caps[i - 1].Text.Trim();
        var curr = caps[i].Text.Trim();

        if (string.IsNullOrWhiteSpace(prev) || string.IsNullOrWhiteSpace(curr))
            continue;

        // 최소 6자 이상 겹칠 때만 제거
        int maxCheck = Math.Min(20, Math.Min(prev.Length, curr.Length));

        for (int len = maxCheck; len >= 6; len--)
        {
            if (prev.EndsWith(curr.Substring(0, len)))
            {
                caps[i].Text = curr.Substring(len).TrimStart();
                break;
            }
        }
    }
}


//MergeVadForWhisper 고친거 
static List<Segment> PackForWhisper(List<Segment> input)
{
    const double MIN_LEN = 18.0;   // Whisper 최소 문맥 길이
    const double MAX_LEN = 55.0;   // 너무 길면 오히려 품질↓
    const double MAX_GAP = 0.9;    // 숨쉬기 허용

    var result = new List<Segment>();
    Segment cur = input[0];

    for (int i = 1; i < input.Count; i++)
    {
        var next = input[i];

        double gap = (next.start - cur.end).TotalSeconds;
        double newLen = (next.end - cur.start).TotalSeconds;
        double curLen = (cur.end - cur.start).TotalSeconds;

        bool mustMergeShort = curLen < MIN_LEN;
        bool canMerge = gap <= MAX_GAP && newLen <= MAX_LEN;

        if (mustMergeShort || canMerge)
        {
            // 합치기
            cur.end = next.end;
        }
        else
        {
            // 확정
            result.Add(cur);
            cur = next;
        }
    }

    result.Add(cur);
    
    return result;
}

//srt 저장
private static string FormatTime(double seconds)
{
    var t = TimeSpan.FromSeconds(seconds);

    return string.Format("{0:D2}:{1:D2}:{2:D2},{3:D3}",
        t.Hours,
        t.Minutes,
        t.Seconds,
        t.Milliseconds);
}
public static async Task SaveSrtAsync(string targetFilePath,string extension, string content)
{
  
    // 2. OUTPUT 폴더 설정 및 생성
    string outputDir = Path.Combine(targetFilePath);
    if (!Directory.Exists(outputDir))
        Directory.CreateDirectory(outputDir);

    // 파일명 / 확장자 분리
    string fileName = Path.GetFileNameWithoutExtension(targetFilePath);
    //string extension = Path.GetExtension(targetFilePath);
    //string fileextension = extension;
    // 4. 초기 저장 경로 설정
    string currentFileName = fileName + extension;
    string outputPath = Path.Combine(outputDir, currentFileName);

    int count = 1;

    // 이미 존재하면 숫자 증가
    while (File.Exists(outputPath))
    {
        currentFileName = $"{fileName}({count}){extension}";
        outputPath = Path.Combine(outputDir, currentFileName);
        count++;
    }

    await File.WriteAllTextAsync(
        outputPath,
        content,
        new UTF8Encoding(false)
    );
    // 저장된 폴더를 자동으로 열어주고 싶다면 아래 주석을 해제하세요.
    //Process.Start("explorer.exe", targetFilePath);

    
    if (!string.IsNullOrEmpty(outputDir))
{
    Process.Start(new ProcessStartInfo
    {
        FileName = outputDir,
        UseShellExecute = true,
        Verb = "open"
    });
}
    LogService.Instance.AddLog($"SRT 저장 완료: {outputPath}");
    
}
public static string BuildSrt(IEnumerable<SubtitleSegment> segments)
{
    var sb = new StringBuilder();
    int index = 1;

    foreach (var seg in segments)
    {
        sb.AppendLine(index.ToString());
        sb.AppendLine($"{FormatTime(seg.Start)} --> {FormatTime(seg.End)}");
        sb.AppendLine(seg.Text.Trim());
        sb.AppendLine();

        index++;
    }

    return sb.ToString();
}

private List<Caption> RemoveTimeOverlaps(List<Caption> captions)
{
    if (captions.Count < 2)
        return captions;

    // 시작 시간 기준 정렬
    captions = captions
        .OrderBy(c => c.Start)
        .ToList();

    var result = new List<Caption>();
    result.Add(captions[0]);

    for (int i = 1; i < captions.Count; i++)
    {
        var prev = result.Last();
        var current = captions[i];

        //시간 겹침 검사
        if (current.Start < prev.End)
        {
            var prevDuration = prev.End - prev.Start;
            var currentDuration = current.End - current.Start;

            // 더 짧은 쪽 제거 (환각 제거 전략)
            if (currentDuration > prevDuration)
            {
                result[result.Count - 1] = current;
            }
            // else → current 제거 (아무것도 안함)
        }
        else
        {
            result.Add(current);
        }
    }

    return result;
}

public async Task WriteSrtWithVad(string wavPath,string originalFilePath)
    {
        var allCaptions = new List<Caption>();
        
        
        
        //var religionstabilizer = new ReligionStabilizer(baseDir,"이기성원장");

        var rawSegments = _vad.Detect(wavPath);

        var segments = rawSegments
            .Select(s => new Segment(s.start, s.end))
            .ToList();

        segments = PackForWhisper(segments);

            EnsureWhisperLoaded();
        
        var processor  = _factory.CreateBuilder()
        
            .WithLanguage("ko")
            .WithOpenVinoEncoder(openVinoXmlPath, "GPU", "cache") // "GPU" 또는 "AUTO"
            .WithTemperature(0.0f)
            .WithNoSpeechThreshold(0.3f)
            .WithLogProbThreshold(-0.5f)
            //.WithPrompt("This audio is a Korean-language speech by a religious leader. Religious terminology appears. Please avoid creating meaningless or repetitive sentences.")
            .Build();
                     
        foreach (var seg in segments)
        {
            
            using var audioStream = ReadSegmentStream(wavPath, seg.start, seg.end);
            //using var audioStream = ReadSegmentStream(reader, seg.start, seg.end);
            
            if (audioStream.Length < 6400) // 0.1초 이하 무시
                continue;
   
            audioStream.Position = 0;          
            
            await foreach (var result in processor.ProcessAsync(audioStream))
            {
                
                var text = result.Text.Trim();

                allCaptions.Add(new Caption
                {
   
                    Start = result.Start + seg.start,
                    End   = result.End   + seg.start,
                    Text  = result.Text.Trim()
                });
                //prompt = text.Length > 60 ? text[^60..] : text;// 마지막 문장만 생성
            }
            await Task.Delay(1); //GPU flush
        }
        
        LogService.Instance.AddLog("후처리 시작");
        
        allCaptions = allCaptions
    .Where(c => c.End > c.Start &&
                (c.End - c.Start).TotalMilliseconds > 300&&
        c.Text.Length > 5) // 너무 짧은 텍스트 제거, 이전보다 start가 빠르면 제거
    .ToList();
    
    allCaptions = RemoveTimeOverlaps(allCaptions);
        
   
    allCaptions = _postProcessor.Process(allCaptions);
        
        //srt 생성
        var srtSegments = allCaptions.Select(c => new SubtitleSegment
        {
            Start = c.Start.TotalSeconds,
            End   = c.End.TotalSeconds,
            Text  = c.Text
        }).ToList();

        
        // 시간 정보 없이 텍스트만 합치기
        var sb = new StringBuilder();
        foreach (var caption in allCaptions)
        {
            sb.AppendLine(caption.Text.Trim()); // AppendLine은 자동으로 끝에 줄바꿈을 붙입니다.
        }
        string plainText = sb.ToString();
        
        
        //string plainText = string.Join(Environment.NewLine, allCaptions.Select(c => c.Text.Trim()));
        string srtText = BuildSrt(srtSegments);
        string fileNameOnly = Path.GetFileNameWithoutExtension(originalFilePath);
 
        await SaveSrtAsync(fileNameOnly,".srt", srtText);

        
        await SaveSrtAsync(fileNameOnly,".txt", plainText);


        // 3. 모든 저장이 끝난 후 탐색기 한 번만 열기
        //string? projectRoot = Path.GetDirectoryName(baseDir.TrimEnd(Path.DirectorySeparatorChar));
        //string outputDir = Path.Combine(projectRoot ?? baseDir, "OUTPUT");
        //Process.Start("explorer.exe", outputDir);
     
    }

//세그먼트 읽기 ReadSegmentStream 개선버전
static MemoryStream ReadSegmentStream(string wavPath, TimeSpan start, TimeSpan end)
{
    using var reader = new WaveFileReader(wavPath);

    var format = reader.WaveFormat;
    long bytesPerSec = format.AverageBytesPerSecond;
    int align = format.BlockAlign;

    long startPos = (long)(start.TotalSeconds * bytesPerSec);
    long endPos   = (long)(end.TotalSeconds * bytesPerSec);

    startPos -= startPos % align;
    endPos   -= endPos   % align;

    double overlapSec = 1.2;
    long overlapBytes = (long)(overlapSec * bytesPerSec);
    overlapBytes -= overlapBytes % align;

    startPos = Math.Max(0, startPos - overlapBytes);
    endPos   = Math.Min(reader.Length, endPos + overlapBytes);

    long length = endPos - startPos;
    if (length <= 0)
        return new MemoryStream();

    reader.Position = startPos;

    var ms = new MemoryStream();
    using var writer = new WaveFileWriter(new IgnoreDisposeStream(ms), format);

    byte[] buffer = new byte[8192];
    long remaining = length;

    while (remaining > 0)
    {
        int read = reader.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
        if (read == 0) break;

        read -= read % align;
        if (read <= 0) break;

        writer.Write(buffer, 0, read);
        remaining -= read;
    }

    writer.Flush();
    ms.Position = 0;

    return ms;
}

//whisper 모델 초기화 메서드
    private void EnsureWhisperLoaded()
{
    if (_factory != null)
        return;

    lock (_lock)
    {
        if (_factory != null)
            return;

        LogService.Instance.AddLog("Whisper 모델 최초 로드 중...");

        _factory = WhisperFactory.FromPath(modelPath);

        LogService.Instance.AddLog("Whisper 모델 로드 완료");
        LogService.Instance.AddLog("--------------------");
    }
}


    public async Task CheckGpuAndRecommend(string originalFilePath)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                string errorMsg ="Windows가 아닙니다. MacOS는 지원하지 않습니다.";
            
                LogService.Instance.AddLog("Windows가 아닙니다. MacOS는 지원하지 않습니다.");
                throw new FileNotFoundException(errorMsg);
                //return;
            }

        try
        {
            using var searcher = new ManagementObjectSearcher("Select * from Win32_VideoController");
            var gpus = searcher.Get();

            LogService.Instance.AddLog("--- 감지된 그래픽 카드 목록 ---");
            bool executed = false;
            foreach (var gpu in gpus)
            {
                string name = gpu["Name"]?.ToString() ?? "Unknown";
                string vendor = name.ToLower();

                if (vendor.Contains("nvidia")) 
                {
                    //string errorMsg =$"[NVIDIA] {name} -> (CUDA/DirectML)/n 인텔 그래픽카드만 지원합니다.";
                    LogService.Instance.AddLog($"[NVIDIA] {name} -> (추천: CUDA/DirectML)/n 인텔 그래픽카드만 지원합니다.");
                    //throw new FileNotFoundException(errorMsg);
                }
                if (!executed && vendor.Contains("intel"))
                {
                    LogService.Instance.AddLog($"인텔 그래픽 감지됨");
                    executed = true;
                    await WriteSrtWithVad(wavFile,originalFilePath);
                }
                                
                else if (vendor.Contains("amd") || vendor.Contains("radeon")) 
                    {
                        //string errorMsg =$"[AMD] {name} -> (DirectML/OpenVINO)/n 인텔 그래픽카드만 지원합니다.";
                    
                        LogService.Instance.AddLog($"[AMD] {name} -> (DirectML/OpenVINO)/n 인텔 그래픽카드만 지원합니다.");
                        //throw new FileNotFoundException(errorMsg);
                    }
                else
                {
                    //string errorMsg =$"[기타] {name}";
                    LogService.Instance.AddLog($"[호환되지 않는 GPU: ] {name}");
                    //throw new FileNotFoundException(errorMsg);
                    
                }
                    
            }
            LogService.Instance.AddLog("------------------------------");
        }
        catch (Exception ex)
        {
            string errorMsg = "GPU 감지 중 오류 발생: " + ex.Message;

            LogService.Instance.AddLog("GPU 감지 중 오류 발생: " + ex.Message);
            throw new FileNotFoundException(errorMsg,ex);
        }
        
    }        

    public async Task Wav_resampling(string targetFilePath)
    {
        // 1. 실행 파일 기준 폴더 경로 계산
        string ffmpegFolder = Path.Combine(baseDir, "ffmpeg");
        // 2. 운영체제별 파일명 확인 (검증용)
        string ffmpegFileName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "ffmpeg.exe" : "ffmpeg";
        string ffmpegFullPath = Path.Combine(ffmpegFolder, ffmpegFileName);
            // 3. 파일 존재 여부 체크 후 설정
        if (File.Exists(ffmpegFullPath))
        {   
            // 최신 방식: GlobalFFOptions 사용
            GlobalFFOptions.Configure(new FFOptions { BinaryFolder = ffmpegFolder });
            LogService.Instance.AddLog($"✅ FFmpeg 설정 완료: {ffmpegFolder}");
        }
            else
        {
            LogService.Instance.AddLog($"❌ 경고: {ffmpegFullPath} 파일을 찾을 수 없습니다.");
        }
            Stopwatch ffmpegStopwatch = Stopwatch.StartNew();

            await FFMpegArguments
            .FromFileInput(targetFilePath)
            .OutputToFile(wavFile, overwrite: true, options => options
            .WithCustomArgument("-preset ultrafast") // FFmpeg 인코딩 속도 우선
            .WithCustomArgument("-threads 0")      // 모든 CPU 코어 사용
            .WithCustomArgument("-vn")                 // 비디오 제거
            .WithCustomArgument("-ac 1")               // Mono
            .WithCustomArgument("-ar 16000")           // 16kHz
            .WithCustomArgument("-acodec pcm_s16le")   // 16bit PCM
            .WithCustomArgument("-af highpass=f=80,lowpass=f=7600,dynaudnorm") 
        )   
            .ProcessAsynchronously();
            ffmpegStopwatch.Stop();
            LogService.Instance.AddLog($"오디오 추출 완료: {ffmpegStopwatch.Elapsed.TotalSeconds:F2}초");

    }

    public async Task Check_model(string originalFilePath)
    {
        
        // 4. 경로 유효성 검사 및 Whisper 구동
        LogService.Instance.AddLog("모델 파일 확인 중...");
        LogService.Instance.AddLog($"BaseDir: {baseDir}");
        LogService.Instance.AddLog($"ModelPath: {modelPath}");
        LogService.Instance.AddLog($"OpenVinoXml: {openVinoXmlPath}");

        // 파일 존재 여부 확인
        bool modelExists = File.Exists(modelPath);
        bool xmlExists = File.Exists(openVinoXmlPath);
        // XML과 쌍을 이루는 BIN 파일 경로 (XML 확장자만 BIN으로 변경)
        string openVinoBinPath = Path.ChangeExtension(openVinoXmlPath, ".bin");
        bool binExists = File.Exists(openVinoBinPath);

        if ( !xmlExists ||!modelExists||!binExists)
        {
            string errorMsg = $"필요한 모델 파일이 누락되었습니다. 경로를 확인하세요. \n:{openVinoBinPath}";
            LogService.Instance.AddLog($"필요한 모델 파일이 누락되었습니다. 경로를 확인하세요. \n:{openVinoBinPath}");
            throw new FileNotFoundException(errorMsg);
        }

        try 
        {
        
            await CheckGpuAndRecommend(originalFilePath);
            
            //genai 사용
            //IReadOnlyList<WhisperDecodedResult> text_data =await write_text_genai(openVinoXmlPath, outputPath);
            //await text_write(outputPath,text_data);
        }
        catch (Exception ex)
        {
            string detailError = $"런타임 오류: {ex.Message}\n상세 정보: {ex.StackTrace}\n팁: OpenVINO 관련 DLL 확인 및 드라이버 업데이트가 필요할 수 있습니다.";
            LogService.Instance.AddLog($"런타임 오류: {ex.Message}\n상세 정보: {ex.StackTrace}\n팁: OpenVINO 관련 DLL 확인 및 드라이버 업데이트가 필요할 수 있습니다.");
            // 상위 단계로 에러 전달
            throw new Exception(detailError, ex);
        }

    }   

    }
public class SubtitlePostProcessor
    {
        private readonly ReligionStabilizer _religionStabilizer;
        private readonly NumberStabilizer _numberStabilizer;
        public SubtitlePostProcessor(
            ReligionStabilizer religionStabilizer,
            NumberStabilizer numberStabilizer)
        {
            _religionStabilizer = religionStabilizer;
            _numberStabilizer = numberStabilizer;
            
        }
    public List<Caption> Process(List<Caption> allCaptions)
    {
        if (allCaptions == null || allCaptions.Count == 0)
        return allCaptions;
       
    //var result = new List<Caption>();
                //교정한번 더
    for (int i = 0; i < allCaptions.Count; i++)
        
        {
        var original = allCaptions[i].Text;
        var t = allCaptions[i].Text;
        
        
            //1️ trie, n-gram 기반 종교 단어 교정
        t = _religionStabilizer.Process(t);

            //2️ 숫자 변환
        t = _numberStabilizer.SafeConvert(t);

            //3️ 반복 제거
        t = RemoveDuplicateSentences(t);
        t = RemoveRepeatedPhrase(t);

        //4️ 세그먼트 간 겹침 제거 (한 번만!)
        if (i > 0)
            t = RemoveSafeOverlap(allCaptions[i - 1].Text, t);
        if (t.Length < 6)
            t = original; // 너무 짧으면 원본 복구
        allCaptions[i].Text = t;
    }    
      
    
    return allCaptions;
    }
    public static string RemoveRepeatedPhrase(string text)
    {
        return Regex.Replace(text,
            @"(.{5,}?)\s+\1",
            "$1");
    }
    //숫자안정화
    public static string RemoveDuplicateSentences(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return text;

            var sentences = Regex.Split(text, @"(?<=[.!?요])\s+");

            var cleaned = new List<string>();
            string last = "";

            foreach (var s in sentences)
            {
                var trimmed = s.Trim();
                if (trimmed == last)
                    continue;

                cleaned.Add(trimmed);
                last = trimmed;
            }

            return string.Join(" ", cleaned);
        }
    static string RemoveSafeOverlap(string prev, string next)
    {
    if (string.IsNullOrWhiteSpace(prev) || string.IsNullOrWhiteSpace(next))
        return next;

    // 확장 케이스 보호
    if (next.StartsWith(prev))
        return next;

    int maxCheck = Math.Min(20, Math.Min(prev.Length, next.Length));

    for (int len = maxCheck; len >= 5; len--)
    {
        if (prev.EndsWith(next[..len]))
            return next[len..].TrimStart();
    }

    return next;
    }
}


public class WhisperRunner
    {
        private readonly MyService _myService;
        public WhisperRunner()
        {
            var vad = new VadSegmenter();
            _myService = new MyService(vad);
            
        }
        public async Task<double> RunAsync(string targetFilePath)
        {
            // 로컬 스톱워치 생성 및 시작
            var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {   
            
            await _myService.Wav_resampling(targetFilePath);
            await _myService.Check_model(targetFilePath);
            
            sw.Stop();
            return sw.Elapsed.TotalSeconds; // 필요시 Stopwatch 결과 반환
        }
        catch(Exception ex)
        {
           
            throw new Exception($"[Whisper 엔진 에러] {ex.Message}", ex);
        }
        }
    }

public class VadSegmenter
{
    //const int SampleRate = 16000;
    const int FrameMs = 20;
    const int FrameSize = 640; // 16kHz 20ms 16bit mono

    const int MinSpeechFrames = 12;    // 0.24초
    const int MinSilenceFrames = 35;   // 0.7초 
    const int PaddingFramesStart = 20; // 0.4초
    const int PaddingFramesEnd = 14;   // 0.28초
    const int HardCutFrames = 400;     // 8초 
    //const int MaxFrames = 1200; 

    public List<(TimeSpan start, TimeSpan end)> Detect(string wavPath)
    {
        var segments = new List<(TimeSpan, TimeSpan)>();
        using var fs = File.OpenRead(wavPath);
        fs.Position = 44; // WAV header skip

        using var vad = new WebRtcVad() 
        { OperatingMode = OperatingMode.VeryAggressive };
         
        byte[] frame = new byte[FrameSize];

        int speechCount = 0;
        int silenceCount = 0;
        bool inSpeech = false;

        long segmentStart = 0;
        long totalFrames = 0;

        while (fs.Read(frame, 0, frame.Length) == frame.Length)
        {
            bool speech = vad.HasSpeech(frame);

            if (speech)
            {
                speechCount++;
                silenceCount = 0;

                if (!inSpeech && speechCount >= MinSpeechFrames)
                {
                    inSpeech = true;
                    segmentStart = Math.Max(0, totalFrames - PaddingFramesStart);
                }
            }
            else
            {
                silenceCount++;

                if (inSpeech && silenceCount >= MinSilenceFrames)
                {
                    long endFrame = totalFrames + PaddingFramesEnd;
                    segments.Add((FrameToTime(segmentStart), FrameToTime(endFrame)));
                    inSpeech = false;
                    speechCount = 0;
                }
            }

            if (inSpeech && totalFrames - segmentStart > HardCutFrames)
            {
                long mid = segmentStart + HardCutFrames;

                segments.Add((FrameToTime(segmentStart), FrameToTime(mid)));

                // 이어서 계속 말하는 것으로 처리
                segmentStart = mid;
                speechCount = MinSpeechFrames;
            }

            totalFrames++;
        }
        // 파일 끝났는데 아직 말하는 중이면 강제 종료
        if (inSpeech)
        {
            segments.Add((FrameToTime(segmentStart), FrameToTime(totalFrames)));
        }
        
        return segments;
    }

    static TimeSpan FrameToTime(long frame)
        => TimeSpan.FromMilliseconds(frame * FrameMs);
        
}
public class PathHelper
{
    public static string GetAppRoot()
    {
        // 단일 파일 빌드에서도 실제 실행 파일 위치를 보장함
        return Path.GetDirectoryName(Environment.ProcessPath) 
               ?? AppContext.BaseDirectory;
    }
}
public class SubtitleSegment
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = "";
}
public class Caption
{
    public TimeSpan Start;
    public TimeSpan End;
    public string Text = "";
}
public class NumberStabilizer
{  
        private static readonly Dictionary<char, long> num = new()
    {
        ['영']=0,['공']=0,['일']=1,['이']=2,['삼']=3,['사']=4,
        ['오']=5,['육']=6,['칠']=7,['팔']=8,['구']=9
    };

    private static readonly Dictionary<char, long> unit = new()
    {
        ['십']=10,['백']=100,['천']=1000
    };

    private static readonly Dictionary<char, long> big = new()
    {
        ['만']=10000,['억']=100000000
    };
        private string FixSplitUnit(string text)
    {
        text = Regex.Replace(text, @"(\d+)\s+(십|백|천|만|억)", "$1$2");
        text = Regex.Replace(text, @"(십|백|천|만|억)\s+(\d+)", "$1$2");
        return text;
    }
     private string ConvertKoreanNumbers(string text)
    {
        return Regex.Replace(text,
            @"(?<![가-힣])[영공일이삼사오육칠팔구십백천만억]{2,}(?![가-힣])",
            m => ParseKoreanNumber(m.Value).ToString());
    }
    public static bool IsNumericContext(string text)
    {
    if (string.IsNullOrWhiteSpace(text))
        return false;

    // 숫자 또는 한글 숫자 포함 여부
    if (!Regex.IsMatch(text, @"[0-9영공일이삼사오육칠팔구십백천만억]"))
        return false;

    // 순수 한글 문장 보호 (가장 중요)
    if (Regex.IsMatch(text, @"^[가-힣\s]+$"))
        return false;

    // 숫자 최소 2개 이상일 때만 허용
    int digitCount = text.Count(char.IsDigit);
    int korNumCount = Regex.Matches(text, "[영공일이삼사오육칠팔구]").Count;

    return digitCount + korNumCount >= 2;
    }
    public string SafeProcess(string prev, string current)
    {
    if (string.IsNullOrWhiteSpace(prev) || string.IsNullOrWhiteSpace(current))
        return current;

    // 문장 유사도 먼저 검사
    double sim = Similarity(prev, current);

    // 유사하지 않으면 절대 건드리지 않음
    if (sim < 0.80)
        return current;
    //추가: 이전 문장이 더 짧으면 절대 덮어쓰지 않음
    if (current.Length - prev.Length > 5)
        return current;

    // 숫자가 둘 다 없으면 건드리지 않음
    if (!Regex.IsMatch(prev + current, @"\d"))
        return current;

    return NumProcess(prev, current);
    }
    public string SafeConvert(string text)
    {
    if (!ShouldProcess(text))
        return text;

    text = FixSplitUnit(text);
    text = ConvertKoreanNumbers(text);

    return text;
    }

    private long ParseKoreanNumber(string s)
    {
        long total = 0;
        long group = 0;
        long number = 0;

        foreach (char c in s)
        {
            if (num.TryGetValue(c, out long n))
            {
                number = n;
            }
            else if (unit.TryGetValue(c, out long u))
            {
                if (number == 0) number = 1;
                group += number * u;
                number = 0;
            }
            else if (big.TryGetValue(c, out long b))
            {
                group += number;
                if (group == 0) group = 1;
                total += group * b;
                group = 0;
                number = 0;
            }
        }

        return total + group + number;
    }
   
public static bool ShouldProcess(string text)
{
    if (string.IsNullOrWhiteSpace(text))
        return false;

    // 숫자 포함 안하면 금지
    if (!Regex.IsMatch(text, @"(?<![가-힣])[영공일이삼사오육칠팔구십백천만억]{3,}(?![가-힣])"))
        return false;

    // 순수 한글 일반 문장 보호
    if (Regex.IsMatch(text, @"^[가-힣\s]+$"))
        return false;

    // 한글 숫자 3개 이상일 때만 허용
    int korNumCount = Regex.Matches(text, "[영공일이삼사오육칠팔구]").Count;
    if (korNumCount >= 3)
        return true;

    // 숫자 2개 이상
    int digitCount = text.Count(char.IsDigit);
    return digitCount >= 2;
}

private string ExtractNumber(string text)
    {
        var m = Regex.Match(text, @"\d+");
        return m.Success ? m.Value : null;
    }


    private string StabilizeWithPrevious(string prev, string current)
    {
        if (string.IsNullOrEmpty(prev)) return current;

        var p = ExtractNumber(prev);
        var c = ExtractNumber(current);

        if (p == null || c == null) return current;

        double similarity = Similarity(prev, current);
        //숫자 유사도
        if (similarity > 0.82 && Math.Abs(prev.Length - current.Length) < 8)
        {
            current = current.Replace(c, p);
        }

        return current;
    }
    public string NumProcess(string prev, string current)
    {
        current = FixSplitUnit(current);
        current = ConvertKoreanNumbers(current);
        current = StabilizeWithPrevious(prev, current);
        return current;
    }
    public static double Similarity(string s, string t)
{
    if (string.IsNullOrEmpty(s) || string.IsNullOrEmpty(t)) return 0;
    int n = s.Length;
    int m = t.Length;
    int[,] d = new int[n + 1, m + 1];

    for (int i = 0; i <= n; d[i, 0] = i++) ;
    for (int j = 0; j <= m; d[0, j] = j++) ;

    for (int i = 1; i <= n; i++)
    {
        for (int j = 1; j <= m; j++)
        {
            int cost = (t[j - 1] == s[i - 1]) ? 0 : 1;
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
        }
    }
    return 1.0 - ((double)d[n, m] / Math.Max(n, m));
}

}
//종결어미 텍스트
public static class KoreanSentenceEndings
{
    private static Regex _regex;
    private static DateTime _lastLoad;
    private static string _path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ko_endings", "ko_endings.txt");

    public static void Load()
    {
        if (!File.Exists(_path))
            throw new FileNotFoundException("endings.txt 없음", _path);

        var endings = File.ReadAllLines(_path)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Distinct()
            .OrderByDescending(l => l.Length); // 긴 어미 우선

        // 정규식 안전 처리
        var pattern = string.Join("|", endings.Select(Regex.Escape));

        _regex = new Regex($@"({pattern})$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        _lastLoad = File.GetLastWriteTimeUtc(_path);
    }

    public static bool IsEnd(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        ReloadIfChanged();

        text = text.Trim();

        // 문장부호
        if (Regex.IsMatch(text, @"[\.!\?]$"))
            return true;

        return _regex.IsMatch(text);
    }

    private static void ReloadIfChanged()
    {
        var t = File.GetLastWriteTimeUtc(_path);
        if (t != _lastLoad)
            Load();
    }
}


//vad.Detect의 반환값을 튜플에서 세그먼트로 변환하기
public class Segment
{
    public TimeSpan start { get; set; }
    public TimeSpan end   { get; set; }

    public Segment() {}

    public Segment(TimeSpan s, TimeSpan e)
    {
        start = s;
        end = e;
    }

    public double Duration => (end - start).TotalSeconds;
}

//WaveFileWriter 가 스트림을 닫지 못하게 해야 함.
class IgnoreDisposeStream : Stream
{
    private readonly Stream _baseStream;

    public IgnoreDisposeStream(Stream baseStream)
    {
        _baseStream = baseStream;
    }

    protected override void Dispose(bool disposing)
    {
        // 아무것도 안함 → MemoryStream 보호
    }

    public override bool CanRead => _baseStream.CanRead;
    public override bool CanSeek => _baseStream.CanSeek;
    public override bool CanWrite => _baseStream.CanWrite;
    public override long Length => _baseStream.Length;
    public override long Position { get => _baseStream.Position; set => _baseStream.Position = value; }
    public override void Flush() => _baseStream.Flush();
    public override int Read(byte[] buffer, int offset, int count) => _baseStream.Read(buffer, offset, count);
    public override long Seek(long offset, SeekOrigin origin) => _baseStream.Seek(offset, origin);
    public override void SetLength(long value) => _baseStream.SetLength(value);
    public override void Write(byte[] buffer, int offset, int count) => _baseStream.Write(buffer, offset, count);
}


// ---종교용어 사전----
public class ReligionStabilizer
{
private Dictionary<string, string> _religionNgrams;
private TrieNode _root = new TrieNode();
private HashSet<string> _vocab;
private Dictionary<string, string> _commonMistakes;
private Dictionary<int, List<string>> _vocabByLength;
//private Dictionary<string, string> _similarityCache = new();// 캐싱해서 속도 빠르게
private Dictionary<string, List<string>> _vocabByChoseong; //단어장 초성
/*
public ReligionStabilizer(string basePath, string preacherName)
{

    //기본 단어 사전
    string filename= Path.Combine(basePath,"religion_vocab", "religion_vocab.txt");
    
    if(File.Exists(filename))
    LogService.Instance.AddLog($"단어사전을 찾았습니다.");
    else
    {
        LogService.Instance.AddLog("단어 사전이 존재하지 않습니다. 기본 사전만 사용합니다.");
        // 여기서 throw 하지 않음 (선택사항)
    }
    _vocab = LoadVocab(Path.Combine(basePath,"religion_vocab", "religion_vocab.txt"));
    _commonMistakes = new Dictionary<string, string>();
    //n-gram 사전
     _religionNgrams = LoadReligionDictionary(
        Path.Combine(basePath,"religion_vocab","religion_ngrams.txt"));
    
    //Trie 구성
    BuildTrie(_religionNgrams);
    

    //목사님 전용 사전
    var preacherVocab = LoadVocab(
    Path.Combine(basePath,"religion_vocab",  $"preacher_{preacherName}.txt"));

    _vocab.UnionWith(preacherVocab);
  
        _vocabByLength = _vocab
        .GroupBy(w => w.Length)
        .ToDictionary(g => g.Key, g => g.ToList());
        //초성 인덱스
        _vocabByChoseong = _vocab
        .GroupBy(w => GetChoseong(w))
        .ToDictionary(g => g.Key, g => g.ToList());
        //LogService.Instance.AddLog($"Trie entries: {_religionNgrams.Count}");
}
*/
public ReligionStabilizer(string basePath, string preacherName)
{
    // 1. 경로 공통 처리
    string vocabDir = Path.Combine(basePath, "religion_vocab");
    string mainVocabPath = Path.Combine(vocabDir, "religion_vocab.txt");
    string ngramPath = Path.Combine(vocabDir, "religion_ngrams.txt");
    string preacherPath = Path.Combine(vocabDir, $"preacher_{preacherName}.txt");

    // 2. 필드 초기화 (Null 경고 방지)
    _vocab = new HashSet<string>();
    _commonMistakes = new Dictionary<string, string>();
    _religionNgrams = new Dictionary<string, string>();
    _root = new TrieNode(); // 필드 선언 시 초기화하지 않았다면 여기서 수행

    // 3. 메인 단어 사전 로드 (파일 체크 후 로드)
    if (File.Exists(mainVocabPath))
    {
        _vocab = LoadVocab(mainVocabPath);
        LogService.Instance.AddLog("단어 사전을 로드했습니다.");
    }
    else
    {
        LogService.Instance.AddLog("기본 단어 사전 파일이 없습니다. 빈 사전으로 시작합니다.");
    }

    // 4. n-gram 사전 로드 및 Trie 구성
    if (File.Exists(ngramPath))
    {
        _religionNgrams = LoadReligionDictionary(ngramPath);
        BuildTrie(_religionNgrams);
    }

    // 5. 전용 사전 로드 (UnionWith 사용 시 null 체크 필수)
    if (!string.IsNullOrEmpty(preacherName) && File.Exists(preacherPath))
    {
        var preacherVocab = LoadVocab(preacherPath);
        _vocab.UnionWith(preacherVocab);
        LogService.Instance.AddLog($"{preacherName} 전용 사전을 통합했습니다.");
    }

    // 6. 인덱스 최적화 (데이터가 있을 때만 실행)
    _vocabByLength = _vocab
        .GroupBy(w => w.Length)
        .ToDictionary(g => g.Key, g => g.ToList());

    _vocabByChoseong = _vocab
        .GroupBy(w => GetChoseong(w))
        .ToDictionary(g => g.Key, g => g.ToList());
}
    public string Process(string text)
{
    //_similarityCache.Clear(); //캐시 초기화
    //요청 단위 캐시
    var similarityCache = new Dictionary<string, string>();

    if (string.IsNullOrWhiteSpace(text))
        return text;
    // 1. 전체 문자열 Trie 교정 (붙은 문장 대응)
    text = ApplyTrieCorrection(text);
    var tokens = text.Split(' ');
    for (int i = 0; i < tokens.Length; i++)
    {
        var t = tokens[i];
        //LogService.Instance.AddLog($"[프로세스원본] {t}");
        if (ProtectToken(t))
        {
            //LogService.Instance.AddLog("  → ProtectToken에 걸림");
        continue;
        }
        if (_religionNgrams.TryGetValue(t, out var corrected))
        {
            //LogService.Instance.AddLog($"  → Ngram 교정: {corrected}");
            tokens[i] = corrected;
            continue;
        }

        var sim = StabilizeWithSimilarity(t,similarityCache);
        if (sim != t)
        //LogService.Instance.AddLog($"  → Similarity 교정: {sim}");

    tokens[i] = sim;
    }

    return string.Join(" ", tokens);
}
   private bool ProtectToken(string token)
{
    if (token.Length <= 3)
        return true;

    if (token.Any(char.IsDigit))
        return true;

    if (_vocab.Contains(token))
        return true;

    return false;
}
//유니코드 기반 정확도 계산
private string GetChoseong(string word)
{
    StringBuilder sb = new StringBuilder();

    foreach (char ch in word)
    {
        if (ch >= 0xAC00 && ch <= 0xD7A3)
        {
            int unicode = ch - 0xAC00;
            int choseongIndex = unicode / (21 * 28);
            char choseong = (char)(0x1100 + choseongIndex);
            sb.Append(choseong);
        }
        else
        {
            sb.Append(ch);
        }
    }

    return sb.ToString();
}

//LevenshteinDistance 개선버전
private int LevenshteinDistanceThreshold(string s, string t, int maxDistance)
{
    int n = s.Length;
    int m = t.Length;

    if (Math.Abs(n - m) > maxDistance)
        return maxDistance + 1;

    int[] prev = new int[m + 1];
    int[] curr = new int[m + 1];

    for (int j = 0; j <= m; j++)
        prev[j] = j;

    for (int i = 1; i <= n; i++)
    {
        curr[0] = i;
        int minInRow = curr[0];

        for (int j = 1; j <= m; j++)
        {
            int cost = (s[i - 1] == t[j - 1]) ? 0 : 1;

            curr[j] = Math.Min(
                Math.Min(prev[j] + 1, curr[j - 1] + 1),
                prev[j - 1] + cost);

            if (curr[j] < minInRow)
                minInRow = curr[j];
        }

        if (minInRow > maxDistance)
            return maxDistance + 1;

        (prev, curr) = (curr, prev);
    }

    return prev[m];
}

private string StabilizeWithSimilarity(
    string token,
    Dictionary<string,string> cache)
{
    if (token.Length <= 3 || token.Any(char.IsDigit))
        return token;

    if (cache.TryGetValue(token, out var cached))
        return cached;
    // 조사/어미로 끝나는 경우 교정 금지
    string[] endings = { "이", "가", "을", "를", "은", "는", "에", "의", "로", "도", "와", "과" };

    if (endings.Any(e => token.EndsWith(e)))
        return token;
    int maxDistance = token.Length >= 6 ? 1 : 0;
    
    string bestMatch = token;

    //1️ 초성 필터 생성
    string key = GetChoseong(token);

    if (!_vocabByChoseong.TryGetValue(key, out var candidates))
    {
        cache[token] = token;
        return token;
    }

    //2️ 길이 필터 + 거리계싼
    foreach (var candidate in candidates)
    {
        if (Math.Abs(candidate.Length - token.Length) > 1)
            continue;

        int dist = LevenshteinDistanceThreshold(token, candidate, maxDistance);

        if (dist <= maxDistance)
        {
            bestMatch = candidate;
            break;
        }
    }

    cache[token] = bestMatch;
    return bestMatch;
}

    //텍스트 파일 읽어서 용어 추측
    private HashSet<string> LoadVocab(string path)
{
    if (!File.Exists(path))
        return new HashSet<string>();

    return File.ReadAllLines(path)
        .Select(l => l.Trim())
        .Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith("#"))
        .ToHashSet();
}




    //종교 N-gram 사전 로드
    private Dictionary<string, string> LoadReligionDictionary(string path)
    {
        var dict = new Dictionary<string, string>();

        if (!File.Exists(path))
            return dict;

        foreach (var line in File.ReadAllLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (line.StartsWith("#"))
                continue;

            if (!line.Contains('='))
                continue;

            var parts = line.Split('=', 2);

            string wrong = parts[0].Trim();
            string correct = parts[1].Trim();

            if (!dict.ContainsKey(wrong))
                dict.Add(wrong, correct);
        }

        return dict;
    }

    //N-gram 기반 문장 비교
    public string ApplyNgramCorrection(string text)
    {
        var tokens = text.Split(' ').ToList();
        List<string> result = new();

        int i = 0;

        while (i < tokens.Count)
        {
            bool matched = false;

            for (int n = 4; n >= 1; n--) // 4-gram 추천
            {
                if (i + n > tokens.Count)
                    continue;

                string phrase = string.Join(" ", tokens.Skip(i).Take(n));

                if (_religionNgrams.TryGetValue(phrase, out var corrected))
                {
                    result.Add(corrected);
                    i += n;
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                result.Add(tokens[i]);
                i++;
            }
        }

        return string.Join(" ", result);
    }

//공백없는 문자열 N-gram 교정
public string ApplyCharacterNgramCorrection(string text)
{
    if (_religionNgrams == null || _religionNgrams.Count == 0)
        return text;

    var result = new StringBuilder();
    int i = 0;

    while (i < text.Length)
    {
        bool matched = false;

        //최대 12글자까지 탐색 (조절 가능)
        int maxWindow = Math.Min(12, text.Length - i);

        for (int len = maxWindow; len >= 2; len--)
        {
            string sub = text.Substring(i, len);

            if (_religionNgrams.TryGetValue(sub, out var corrected))
            {
                result.Append(corrected);
                i += len;
                matched = true;
                break;
            }
        }

        if (!matched)
        {
            result.Append(text[i]);
            i++;
        }
    }

    return result.ToString();
}
/*
ReligionStabilizer
    ├─ TrieNode (내부 클래스)
    ├─ _root 필드
    ├─ BuildTrie()
    └─ ApplyTrieCorrection()


Substring n-gram :	O(n²)	느려짐
Trie 기반         :	 O(n)	 빠름

*/

//내부 노드 클래스
class TrieNode
{
    
    public Dictionary<char, TrieNode> Children = new();
    public string Replacement = null;  // 교정 결과
}
 
private void BuildTrie(Dictionary<string, string> dict)
{
    foreach (var pair in dict)
    {
        string key = pair.Key;
        string value = pair.Value;

        var node = _root;

        foreach (char c in key)
        {
            if (!node.Children.ContainsKey(c))
                node.Children[c] = new TrieNode();

            node = node.Children[c];
        }

        node.Replacement = value;
    }
}
//Trie 문장교정함수

public string ApplyTrieCorrection(string text)
{
    var result = new StringBuilder();
    int i = 0;

    while (i < text.Length)
    {
        var node = _root;
        int j = i;
        string bestMatch = null;
        int bestLength = 0;

        while (j < text.Length && node.Children.TryGetValue(text[j], out var nextNode))
        {
            node = nextNode;

            if (node.Replacement != null)
            {
                bestMatch = node.Replacement;
                bestLength = j - i + 1;
            }

            j++;
        }

        if (bestMatch != null)
        {
            result.Append(bestMatch);
            i += bestLength;
        }
        else
        {
            result.Append(text[i]);
            i++;
        }
    }

    return result.ToString();
}

}
