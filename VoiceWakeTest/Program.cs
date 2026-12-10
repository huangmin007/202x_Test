using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using PortAudioSharp;
using SherpaOnnx;

internal static class Program
{
    private const int SampleRate = 16000;
    private const string DefaultModelDirName = "sherpa-onnx-kws-zipformer-wenetspeech-3.3M-2024-01-01";

    private static int Main(string[] args)
    {
        var opts = ParseArgs(args);

        if (opts.ContainsKey("help") || opts.ContainsKey("h"))
        {
            PrintUsage();
            return 0;
        }

        if (opts.ContainsKey("list-devices"))
        {
            ListDevices();
            return 0;
        }

        var projectDir = GetProjectDir();
        var modelDir = opts.GetValueOrDefault("model") ?? Path.Combine(projectDir, "models", DefaultModelDirName);
        var keywordsFile = opts.GetValueOrDefault("keywords") ?? Path.Combine(modelDir, "keywords.txt");
        var wavFile = opts.GetValueOrDefault("wav") ?? Path.Combine(modelDir, "test_wavs", "3.wav");
        var outDir = opts.GetValueOrDefault("out") ?? Path.Combine(projectDir, "Recordings");
        var mode = opts.GetValueOrDefault("mode") ?? "mic";
        var recordSeconds = int.TryParse(opts.GetValueOrDefault("record-seconds"), out var s) ? s : 5;
        var deviceIndex = int.TryParse(opts.GetValueOrDefault("device"), out var d) ? d : -1;

        var encoder = Path.Combine(modelDir, "encoder-epoch-12-avg-2-chunk-16-left-64.onnx");
        var decoder = Path.Combine(modelDir, "decoder-epoch-12-avg-2-chunk-16-left-64.onnx");
        var joiner = Path.Combine(modelDir, "joiner-epoch-12-avg-2-chunk-16-left-64.onnx");
        var tokens = Path.Combine(modelDir, "tokens.txt");

        foreach (var f in new[] { encoder, decoder, joiner, tokens, keywordsFile })
        {
            if (!File.Exists(f))
            {
                Console.Error.WriteLine($"缺少文件: {f}");
                return 2;
            }
        }

        Directory.CreateDirectory(outDir);

        Console.WriteLine($"模式: {mode}");
        Console.WriteLine($"模型: {modelDir}");
        Console.WriteLine($"唤醒词文件: {keywordsFile}");
        Console.WriteLine($"录音输出目录: {outDir}");
        Console.WriteLine($"唤醒后录制时长: {recordSeconds}s");
        Console.WriteLine();

        var config = new KeywordSpotterConfig();
        config.FeatConfig.SampleRate = SampleRate;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = encoder;
        config.ModelConfig.Transducer.Decoder = decoder;
        config.ModelConfig.Transducer.Joiner = joiner;
        config.ModelConfig.Tokens = tokens;
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.NumThreads = 1;
        config.ModelConfig.Debug = 0;
        config.KeywordsFile = keywordsFile;

        using var kws = new KeywordSpotter(config);
        using var stream = kws.CreateStream();
        using var recorder = new RecordingController(outDir, recordSeconds);

        var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        try
        {
            if (mode.Equals("file", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(wavFile))
                {
                    Console.Error.WriteLine($"找不到 WAV: {wavFile}");
                    return 2;
                }

                RunFileMode(kws, stream, recorder, wavFile, cts.Token);
            }
            else if (mode.Equals("mic", StringComparison.OrdinalIgnoreCase))
            {
                return RunMicMode(kws, stream, recorder, deviceIndex, cts.Token);
            }
            else
            {
                Console.Error.WriteLine($"未知模式: {mode}（可用 mic 或 file）");
                return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"运行失败: {ex}");
            return 3;
        }

        return 0;
    }

    private static void RunFileMode(KeywordSpotter kws, OnlineStream stream, RecordingController recorder, string wavFile, CancellationToken token)
    {
        var samples = WavIo.Read16BitMono(wavFile, out var sampleRate);
        if (sampleRate != SampleRate)
            throw new InvalidDataException($"WAV 采样率为 {sampleRate}，本示例要求 {SampleRate} Hz");

        Console.WriteLine($"播放测试音频: {Path.GetFileName(wavFile)} ({samples.Length / (double)SampleRate:F2}s)");
        Console.WriteLine("检测到唤醒词后，后续音频会写入 Recordings/*.wav");
        Console.WriteLine();

        const int chunk = 512;
        for (var offset = 0; offset < samples.Length && !token.IsCancellationRequested; offset += chunk)
        {
            var count = Math.Min(chunk, samples.Length - offset);
            var frame = new short[count];
            Array.Copy(samples, offset, frame, 0, count);

            FeedFrame(kws, stream, recorder, frame);
            Thread.Sleep(10);
        }

        Thread.Sleep(300);
        DrainDetections(kws, stream, recorder);
        recorder.FinishCurrent();
        Console.WriteLine("文件模式测试结束。");
    }

    private static int RunMicMode(KeywordSpotter kws, OnlineStream stream, RecordingController recorder, int deviceIndex, CancellationToken token)
    {
        PortAudio.Initialize();
        try
        {
            var count = PortAudio.DeviceCount;
            if (deviceIndex < 0) deviceIndex = PortAudio.DefaultInputDevice;
            if (deviceIndex == PortAudio.NoDevice || deviceIndex >= count)
            {
                Console.Error.WriteLine($"没有可用麦克风输入设备（设备数 {count}）。可先用 --mode file 跑通链路。");
                return 4;
            }

            var info = PortAudio.GetDeviceInfo(deviceIndex);
            Console.WriteLine($"麦克风: [{deviceIndex}] {info.name}, 默认采样率 {info.defaultSampleRate}");
            Console.WriteLine("开始监听，说出唤醒词；Ctrl+C 停止。");
            Console.WriteLine();

            var param = new StreamParameters
            {
                device = deviceIndex,
                channelCount = 1,
                sampleFormat = SampleFormat.Float32,
                suggestedLatency = info.defaultLowInputLatency,
                hostApiSpecificStreamInfo = IntPtr.Zero
            };

            PortAudioSharp.Stream.Callback callback = (IntPtr input, IntPtr output, uint frameCount,
                ref StreamCallbackTimeInfo timeInfo, StreamCallbackFlags statusFlags, IntPtr userData) =>
            {
                var floats = new float[frameCount];
                Marshal.Copy(input, floats, 0, (int)frameCount);
                var pcm = new short[frameCount];
                for (var i = 0; i < frameCount; i++)
                {
                    var v = floats[i] * short.MaxValue;
                    pcm[i] = (short)Math.Clamp(v, short.MinValue, short.MaxValue);
                }

                FeedFrame(kws, stream, recorder, pcm);
                return StreamCallbackResult.Continue;
            };

            using var audioStream = new PortAudioSharp.Stream(
                inParams: param,
                outParams: null,
                sampleRate: SampleRate,
                framesPerBuffer: 0,
                streamFlags: StreamFlags.ClipOff,
                callback: callback,
                userData: IntPtr.Zero);

            audioStream.Start();
            while (!token.IsCancellationRequested)
            {
                Thread.Sleep(50);
            }
            audioStream.Stop();
            recorder.FinishCurrent();
            Console.WriteLine("已停止。");
            return 0;
        }
        finally
        {
            PortAudio.Terminate();
        }
    }

    private static void FeedFrame(KeywordSpotter kws, OnlineStream stream, RecordingController recorder, short[] pcm)
    {
        var floats = new float[pcm.Length];
        for (var i = 0; i < pcm.Length; i++) floats[i] = pcm[i] / 32768f;
        stream.AcceptWaveform(SampleRate, floats);
        recorder.Feed(pcm, pcm.Length);
        DrainDetections(kws, stream, recorder);
    }

    private static void DrainDetections(KeywordSpotter kws, OnlineStream stream, RecordingController recorder)
    {
        while (kws.IsReady(stream))
        {
            kws.Decode(stream);
            var result = kws.GetResult(stream);
            if (!string.IsNullOrWhiteSpace(result.Keyword))
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] 唤醒: {result.Keyword}");
                kws.Reset(stream);
                recorder.OnWake();
            }
        }
    }

    private static void ListDevices()
    {
        PortAudio.Initialize();
        try
        {
            Console.WriteLine($"PortAudio {PortAudio.VersionInfo.versionText}，设备数 {PortAudio.DeviceCount}");
            for (var i = 0; i < PortAudio.DeviceCount; i++)
            {
                var info = PortAudio.GetDeviceInfo(i);
                Console.WriteLine($"[{i}] {info.name} 输入声道={info.maxInputChannels} 默认采样率={info.defaultSampleRate}");
            }
            Console.WriteLine($"默认输入设备: {PortAudio.DefaultInputDevice}");
        }
        finally
        {
            PortAudio.Terminate();
        }
    }

    private static string GetProjectDir()
    {
        var attr = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "ProjectDir");
        return attr?.Value ?? Directory.GetCurrentDirectory();
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal)) continue;
            var body = a[2..];
            var eq = body.IndexOf('=');
            if (eq >= 0)
            {
                dict[body[..eq]] = body[(eq + 1)..];
            }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                dict[body] = args[++i];
            }
            else
            {
                dict[body] = "1";
            }
        }
        return dict;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("VoiceWakeTest - sherpa-onnx 中文语音唤醒 + 唤醒后录音");
        Console.WriteLine();
        Console.WriteLine("  --mode mic|file          mic=麦克风实时唤醒；file=用测试 WAV 跑通链路（默认 mic）");
        Console.WriteLine("  --wav <path>             file 模式输入 WAV（16kHz/16bit/单声道）");
        Console.WriteLine("  --keywords <path>        唤醒词文件，每行: 拼音 @中文词");
        Console.WriteLine("  --model <dir>            模型目录");
        Console.WriteLine("  --out <dir>              录音输出目录（默认 Recordings）");
        Console.WriteLine("  --record-seconds <n>     唤醒后录制时长（默认 5 秒）");
        Console.WriteLine("  --device <index>         麦克风索引（默认系统输入设备）");
        Console.WriteLine("  --list-devices           列出音频设备");
        Console.WriteLine();
        Console.WriteLine("示例:");
        Console.WriteLine("  dotnet run -- --mode file");
        Console.WriteLine("  dotnet run -- --mode mic --keywords \"模型目录\\keywords.txt\" --record-seconds 8");
    }
}

internal interface IAudioSink : IDisposable
{
    void Write(short[] pcm, int count);
    string Path { get; }
}

internal sealed class LocalWavSink : IAudioSink
{
    private readonly FileStream _fs;
    private readonly BinaryWriter _writer;
    private int _dataBytes;
    private bool _disposed;

    public LocalWavSink(string path)
    {
        Path = path;
        _fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        _writer = new BinaryWriter(_fs);
        _writer.Write(new byte[44]);
    }

    public string Path { get; }

    public void Write(short[] pcm, int count)
    {
        for (var i = 0; i < count; i++) _writer.Write(pcm[i]);
        _dataBytes += count * 2;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _writer.Flush();
        _fs.Position = 0;
        WriteHeader(_writer, _dataBytes);
        _writer.Flush();
        _writer.Dispose();
        _fs.Dispose();
    }

    private static void WriteHeader(BinaryWriter w, int dataBytes)
    {
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataBytes);
        w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);
        w.Write((ushort)1);
        w.Write((ushort)1);
        w.Write(16000);
        w.Write(16000 * 2);
        w.Write((ushort)2);
        w.Write((ushort)16);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(dataBytes);
    }
}

internal sealed class RecordingController : IDisposable
{
    private readonly object _gate = new();
    private readonly string _outDir;
    private readonly int _recordSeconds;
    private LocalWavSink? _sink;
    private long _remainingFrames;
    private DateTime _lastWake = DateTime.MinValue;

    public RecordingController(string outDir, int recordSeconds)
    {
        _outDir = outDir;
        _recordSeconds = recordSeconds;
    }

    public void OnWake()
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            if (_sink != null || (now - _lastWake).TotalSeconds < _recordSeconds + 1) return;
            _lastWake = now;

            var name = $"wake_{DateTime.Now:yyyyMMdd_HHmmss_fff}.wav";
            var path = System.IO.Path.Combine(_outDir, name);
            _sink = new LocalWavSink(path);
            _remainingFrames = (long)_recordSeconds * 16000;
            Console.WriteLine($"  -> 开始录音: {name}");
        }
    }

    public void Feed(short[] pcm, int count)
    {
        lock (_gate)
        {
            if (_sink == null) return;
            var n = (int)Math.Min(count, _remainingFrames);
            if (n <= 0) return;
            _sink.Write(pcm, n);
            _remainingFrames -= n;
            if (_remainingFrames <= 0) FinishCurrentLocked();
        }
    }

    public void FinishCurrent()
    {
        lock (_gate) FinishCurrentLocked();
    }

    private void FinishCurrentLocked()
    {
        if (_sink == null) return;
        var path = _sink.Path;
        _sink.Dispose();
        _sink = null;
        Console.WriteLine($"  <- 录音完成: {System.IO.Path.GetFileName(path)}");
    }

    public void Dispose()
    {
        FinishCurrent();
    }
}

internal static class WavIo
{
    public static short[] Read16BitMono(string path, out int sampleRate)
    {
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);

        var riff = new string(br.ReadChars(4));
        if (riff != "RIFF") throw new InvalidDataException("不是 RIFF WAV 文件");
        br.ReadInt32();
        var wave = new string(br.ReadChars(4));
        if (wave != "WAVE") throw new InvalidDataException("不是 WAVE 文件");

        short channels = 0, bits = 0;
        sampleRate = 0;
        byte[]? pcmBytes = null;

        while (fs.Position < fs.Length)
        {
            var id = new string(br.ReadChars(4));
            var size = br.ReadInt32();
            if (id == "fmt ")
            {
                var format = br.ReadUInt16();
                channels = br.ReadInt16();
                sampleRate = br.ReadInt32();
                br.ReadInt32();
                br.ReadUInt16();
                bits = br.ReadInt16();
                if (format != 1) throw new InvalidDataException("仅支持 PCM WAV");
                if (size > 16) fs.Position += size - 16;
            }
            else if (id == "data")
            {
                pcmBytes = br.ReadBytes(size);
            }
            else
            {
                fs.Position += size;
            }
            if (size % 2 == 1) fs.Position++;
        }

        if (pcmBytes == null) throw new InvalidDataException("WAV 中没有 data 块");
        if (channels != 1 || bits != 16)
            throw new InvalidDataException($"仅支持 16bit 单声道 WAV，当前 channels={channels}, bits={bits}");

        var result = new short[pcmBytes.Length / 2];
        Buffer.BlockCopy(pcmBytes, 0, result, 0, result.Length * 2);
        return result;
    }
}
