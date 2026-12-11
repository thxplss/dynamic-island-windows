using System.IO;
using ScreenRecorderLib;

namespace DynamicIsland.Services;

/// <summary>Records the main monitor to MP4 (H.264) with system sound and/or microphone.</summary>
public sealed class ScreenRecording
{
    private Recorder? _recorder;

    public bool IsRecording { get; private set; }
    public bool IsPaused { get; private set; }
    public DateTime StartedAt { get; private set; }
    private DateTime _pausedAt;
    private TimeSpan _pausedTotal;

    /// <summary>How long the video is so far: the time on the clock without the pauses.</summary>
    public TimeSpan Elapsed
    {
        get
        {
            if (!IsRecording) return TimeSpan.Zero;
            var t = (IsPaused ? _pausedAt : DateTime.Now) - StartedAt - _pausedTotal;
            return t < TimeSpan.Zero ? TimeSpan.Zero : t;
        }
    }

    /// <summary>Path of the finished file, or null + error text.</summary>
    public event Action<string?, string?>? Finished;

    public static string VideosFolder
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            var dir = Path.Combine(root, "Dynamic Island");          // folder from before the rename
            if (!Directory.Exists(dir)) dir = Path.Combine(root, "Atoll");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <param name="device">The screen to record (e.g. \\.\DISPLAY4), the island's own; null: the main one.</param>
    /// <param name="region">Only this part of that screen, in its pixels (from its top-left corner); null: all of it.</param>
    public void Start(bool systemAudio, bool microphone, string? device = null, System.Drawing.Rectangle? region = null)
    {
        if (IsRecording) return;

        // Windows' graphics capture, not desktop duplication: on a laptop with two graphics chips (Intel + NVIDIA) duplication
        // fails on the screen the other chip drives ("The specified device interface or feature level is not supported")
        var display = new DisplayRecordingSource(string.IsNullOrEmpty(device) ? DisplayRecordingSource.MainMonitor.DeviceName : device)
        {
            RecorderApi = RecorderApi.WindowsGraphicsCapture,
            IsBorderRequired = false,
        };
        if (region is { } r)
        {
            // H.264 wants even sizes
            int w = Math.Max(16, r.Width & ~1), h = Math.Max(16, r.Height & ~1);
            display.SourceRect = new ScreenRect(r.Left, r.Top, w, h);   // (left, top, width, height)
        }
        var sources = new SourceOptions { RecordingSources = { display } };
        var audio = new AudioOptions { IsAudioEnabled = systemAudio || microphone };
        audio.AudioSources ??= new List<AudioSourceBase>();
        if (systemAudio)
        {
            // what you hear, from the current default output device
            var outs = Recorder.GetSystemAudioLoopbackDevices();
            var dev = outs.FirstOrDefault(d => d.IsDefaultDevice) ?? outs.FirstOrDefault();
            if (dev != null) audio.AudioSources.Add(dev);
        }
        if (microphone)
        {
            var mics = Recorder.GetSystemAudioCaptureDevices();
            var mic = mics.FirstOrDefault(d => d.IsDefaultDevice) ?? mics.FirstOrDefault();
            if (mic != null) audio.AudioSources.Add(mic);
        }
        audio.IsAudioEnabled = audio.AudioSources.Count > 0;

        var options = new RecorderOptions
        {
            SourceOptions = sources,
            AudioOptions = audio,
            VideoEncoderOptions = new VideoEncoderOptions
            {
                // a steady rate: with a changing one a still screen left too few frames and the file came out shorter than the recording
                Framerate = 30,
                IsFixedFramerate = true,
                IsHardwareEncodingEnabled = true,
                Quality = 80,
                Encoder = new H264VideoEncoder
                {
                    BitrateMode = H264BitrateControlMode.Quality,
                    EncoderProfile = H264Profile.High,
                },
            },
            MouseOptions = new MouseOptions { IsMousePointerEnabled = true },
        };

        _recorder = Recorder.CreateRecorder(options);
        _recorder.OnStatusChanged += (_, e) => Log.Write("screen recording: status " + e.Status);
        _recorder.OnRecordingComplete += (_, e) => Done(e.FilePath, null);
        _recorder.OnRecordingFailed += (_, e) => Done(null, e.Error);

        var path = Path.Combine(VideosFolder, L.T("Запись экрана") + DateTime.Now.ToString(" yyyy-MM-dd HH-mm-ss") + ".mp4");
        StartedAt = DateTime.Now;
        _pausedTotal = TimeSpan.Zero;
        IsPaused = false;
        IsRecording = true;
        try { _recorder.Record(path); }
        catch (Exception e) { Log.Write("screen recording: start: " + e.Message); Done(null, e.Message); }
    }

    public void Stop()
    {
        if (!IsRecording) return;
        Log.Write($"screen recording: stop (status={_recorder?.Status})");
        _recorder?.Stop();
    }

    /// <summary>Pauses, or goes on after a pause. False when nothing is being recorded.</summary>
    public bool TogglePause()
    {
        if (!IsRecording || _recorder == null) return false;
        try
        {
            Log.Write($"screen recording: toggle pause (paused={IsPaused}, status={_recorder.Status})");
            if (IsPaused)
            {
                _recorder.Resume();
                _pausedTotal += DateTime.Now - _pausedAt;
                IsPaused = false;
            }
            else
            {
                _recorder.Pause();
                _pausedAt = DateTime.Now;
                IsPaused = true;
            }
            Log.Write($"screen recording: now paused={IsPaused}, status={_recorder.Status}");
            return true;
        }
        catch (Exception e) { Log.Write("screen recording: pause: " + e.Message); return false; }
    }

    private void Done(string? path, string? error)
    {
        Log.Write($"screen recording: done, file={path}, error={error}");
        IsRecording = false;
        IsPaused = false;
        var r = _recorder;
        _recorder = null;
        Finished?.Invoke(path, error);
        // never dispose the recorder from inside its own callback - it deadlocks
        Task.Run(async () =>
        {
            await Task.Delay(500);
            try { r?.Dispose(); } catch { /* already disposed */ }
        });
    }
}
