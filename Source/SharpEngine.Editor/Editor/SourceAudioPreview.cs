using System.Runtime.InteropServices;
using System.Text;
using SharpEngine.Assets;

namespace SharpEngine.Editor;

internal sealed class SourceAudioPreview : IDisposable
{
    private readonly string Path;
    private readonly string Alias = "sharpengine_" + Guid.NewGuid().ToString("N");
    private bool Opened;
    private string? PlaybackPath;
    public bool CanPlay
    {
        get;
    }
    public bool Playing
    {
        get;
        private set;
    }
    public double? Duration
    {
        get;
        private set;
    }
    public int? Channels
    {
        get;
        private set;
    }
    public int? SampleRate
    {
        get;
        private set;
    }
    public int? BitsPerSample
    {
        get;
        private set;
    }
    public double[] Peaks
    {
        get;
        private set;
    } = [];

    public SourceAudioPreview(string Path)
    {
        this.Path = Path;
        var Extension = System.IO.Path.GetExtension(Path).ToLowerInvariant();
        CanPlay = OperatingSystem.IsWindows() && Extension is ".wav" or ".mp3";
        if (Extension == ".wav")
        {
            ReadWave();
        }
        else if (Extension == ".ogg")
        {
            ReadOgg();
        }
    }

    public void Play()
    {
        if (!CanPlay)
        {
            throw new InvalidOperationException("Playback is available for WAV and MP3; OGG is currently inspection only.");
        }
        if (!Opened)
        {
            var Device = System.IO.Path.GetExtension(Path).Equals(".wav", StringComparison.OrdinalIgnoreCase)
                ? "waveaudio" : "mpegvideo";
            try
            {
                // Legacy MCI drivers reject long file names even with the structured
                // open API. The device owns a short-lived copy in the temporary folder.
                PlaybackPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Alias + System.IO.Path.GetExtension(Path));
                try
                {
                    File.Copy(Path, PlaybackPath, false);
                }
                catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException("Audio preview could not prepare its playback copy.", Error);
                }
                Send($"open \"{PlaybackPath}\" type {Device} alias {Alias}");
                Opened = true;
                Send($"set {Alias} time format milliseconds");
                var Milliseconds = Send($"status {Alias} length");
                Duration = double.Parse(Milliseconds, System.Globalization.CultureInfo.InvariantCulture) / 1000;
            }
            catch
            {
                Dispose();
                throw;
            }
        }
        Send($"play {Alias} from 0");
        Playing = true;
    }

    public void Stop()
    {
        if (Opened)
        {
            Send($"stop {Alias}");
        }
        Playing = false;
    }

    public void Update()
    {
        if (Opened && Playing)
        {
            Playing = Send($"status {Alias} mode").Equals("playing", StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Dispose()
    {
        if (Opened)
        {
            _ = MciSendString("close " + Alias, null, 0, IntPtr.Zero);
            Opened = false;
        }
        Playing = false;
        if (PlaybackPath is not null)
        {
            var TempPath = PlaybackPath;
            PlaybackPath = null;
            try
            {
                File.Delete(TempPath);
            }
            catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void ReadWave()
    {
        var Decoded = AudioWavDecoder.DecodeFile(Path);
        Duration = Decoded.DurationSeconds;
        Channels = Decoded.Channels;
        SampleRate = Decoded.SampleRate;
        BitsPerSample = Decoded.BitsPerSample;
        Peaks = Decoded.ComputeWaveformPeaks(128);
    }

    private void ReadOgg()
    {
        var ComputedPeaks = AudioOggDecoder.ProbeWithWaveformPeaks(Path, out var Info, 128);
        Duration = Info.DurationSeconds;
        Channels = Info.Channels;
        SampleRate = Info.SampleRate;
        BitsPerSample = Info.BitsPerSample;
        Peaks = ComputedPeaks;
    }

    private static string Send(string Command)
    {
        var Output = new StringBuilder(256);
        var Error = MciSendString(Command, Output, Output.Capacity, IntPtr.Zero);
        if (Error != 0)
        {
            // Keep machine paths and driver messages out of public snapshots.
            throw new InvalidOperationException($"Windows audio preview failed (MCI {Error}).");
        }
        return Output.ToString();
    }

    [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MciSendString(string Command, StringBuilder? Output, int Length, IntPtr Callback);
}
