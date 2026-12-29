using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vosk;

namespace ClipForge.Core;

/// <summary>
/// 100% offline, ultra-low-CPU voice trigger engine (Vosk + native Windows winmm waveIn shared capture).
/// Supports Polish (vosk-model-small-pl-0.22) and English (vosk-model-small-en-us-0.15) with on-demand model download.
/// </summary>
public sealed class VoiceTriggerService : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    static VoiceTriggerService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"ClipForge/{UpdateService.CurrentVersion}");
        try { Vosk.Vosk.SetLogLevel(-1); } catch (Exception ignored) { Log.Ignored(ignored); }
    }

    public sealed record ModelSpec(string Lang, string DirName, string Label, string Url, int SizeMb);

    public static readonly Dictionary<string, ModelSpec> Models = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pl"] = new("pl", "vosk-model-small-pl-0.22", "Polski (50 MB)", "https://alphacephei.com/vosk/models/vosk-model-small-pl-0.22.zip", 50),
        ["en"] = new("en", "vosk-model-small-en-us-0.15", "English (39 MB)", "https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip", 39)
    };

    public static string ModelsRootDir => Path.Combine(AppPaths.CacheDir, "voice_models");

    public static ModelSpec GetSpec(string? lang) =>
        !string.IsNullOrWhiteSpace(lang) && Models.TryGetValue(lang.Trim(), out var s) ? s : Models["pl"];

    public static string GetModelPath(string? lang) => Path.Combine(ModelsRootDir, GetSpec(lang).DirName);

    public static bool IsModelInstalled(string? lang)
    {
        string dir = GetModelPath(lang);
        return Directory.Exists(dir) &&
               (Directory.Exists(Path.Combine(dir, "am")) || Directory.Exists(Path.Combine(dir, "conf")));
    }

    private readonly Action<string, string, bool> _onTriggered;
    private readonly Action<object> _onStatusChanged;
    private readonly Action<string, bool> _onHeard;

    private readonly object _lock = new();
    private readonly SemaphoreSlim _downloadLock = new(1, 1);

    private Thread? _captureThread;
    private volatile bool _stopFlag;
    private volatile bool _listening;
    private volatile bool _testMode;
    private volatile bool _downloading;
    private double _downloadPct;
    private string _downloadStage = "";
    private string _activeLang = "pl";
    private string _lastHeard = "";
    private string _lastError = "";
    private string _lastTriggeredPhrase = "";
    private double _lastTriggerTs;
    private DateTime _lastTriggerUtc = DateTime.MinValue;

    // Live editable settings read by capture thread
    private volatile string _phrasesRaw = "klipuj, zapisz klip, zapisz to, nagraj to, clip that";
    private volatile string _sensitivity = "normal";
    private volatile int _cooldownSec = 8;

    public VoiceTriggerService(
        Action<string, string, bool> onTriggered,
        Action<object> onStatusChanged,
        Action<string, bool> onHeard)
    {
        _onTriggered = onTriggered;
        _onStatusChanged = onStatusChanged;
        _onHeard = onHeard;
    }

    public bool IsListening => _listening;
    public bool IsTestMode => _testMode;

    public object Status(RecorderConfig? rec = null)
    {
        rec ??= ConfigStore.Load().Recorder;
        string lang = GetSpec(rec.VoiceLanguage).Lang;
        bool installed = IsModelInstalled(lang);
        return new
        {
            enabled = rec.VoiceClipEnabled,
            listening = _listening,
            test_mode = _testMode,
            language = lang,
            model_installed = installed,
            models_installed = new
            {
                pl = IsModelInstalled("pl"),
                en = IsModelInstalled("en")
            },
            downloading = _downloading,
            download_percent = Math.Round(_downloadPct, 1),
            download_stage = _downloadStage,
            phrases = rec.VoicePhrases,
            cooldown_seconds = rec.VoiceCooldownSeconds,
            sensitivity = rec.VoiceSensitivity,
            last_heard = _lastHeard,
            last_triggered_phrase = _lastTriggeredPhrase,
            last_trigger_ts = _lastTriggerTs,
            error = _lastError
        };
    }

    public async Task<bool> EnsureModelAsync(string? lang, Action<double, string>? onProgress = null)
    {
        var spec = GetSpec(lang);
        if (IsModelInstalled(spec.Lang)) return true;

        await _downloadLock.WaitAsync();
        try
        {
            if (IsModelInstalled(spec.Lang)) return true;
            _downloading = true;
            _downloadPct = 0;
            _downloadStage = $"Pobieranie modelu {spec.Label}...";
            _lastError = "";
            NotifyStatus();
            onProgress?.Invoke(0, _downloadStage);

            Directory.CreateDirectory(ModelsRootDir);
            string tmpZip = Path.Combine(ModelsRootDir, $"{spec.DirName}.zip.tmp");
            if (File.Exists(tmpZip)) { try { File.Delete(tmpZip); } catch (Exception ignored) { Log.Ignored(ignored); } }

            using (var resp = await Http.GetAsync(spec.Url, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? (spec.SizeMb * 1024L * 1024L);
                await using var netStream = await resp.Content.ReadAsStreamAsync();
                await using var fs = new FileStream(tmpZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                byte[] buf = new byte[65536];
                long readTotal = 0;
                int lastReportedPct = -1;
                int n;
                while ((n = await netStream.ReadAsync(buf)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n));
                    readTotal += n;
                    double pct = Math.Min(85.0, (readTotal * 85.0) / Math.Max(total, 1));
                    int rounded = (int)pct;
                    if (rounded != lastReportedPct)
                    {
                        lastReportedPct = rounded;
                        _downloadPct = pct;
                        _downloadStage = $"Pobieranie modelu {spec.Label} ({readTotal / (1024.0 * 1024.0):0.1} / {total / (1024.0 * 1024.0):0.1} MB)";
                        onProgress?.Invoke(pct, _downloadStage);
                    }
                }
            }

            _downloadPct = 88;
            _downloadStage = "Rozpakowywanie modelu offline...";
            onProgress?.Invoke(88, _downloadStage);

            string targetDir = Path.Combine(ModelsRootDir, spec.DirName);
            if (Directory.Exists(targetDir)) { try { Directory.Delete(targetDir, true); } catch (Exception ignored) { Log.Ignored(ignored); } }
            ZipFile.ExtractToDirectory(tmpZip, ModelsRootDir, overwriteFiles: true);
            try { File.Delete(tmpZip); } catch (Exception ignored) { Log.Ignored(ignored); }

            _downloadPct = 100;
            _downloadStage = "Model głosowy gotowy!";
            onProgress?.Invoke(100, _downloadStage);
            return IsModelInstalled(spec.Lang);
        }
        catch (Exception ex)
        {
            _lastError = "Błąd pobierania modelu głosowego: " + ex.Message;
            throw;
        }
        finally
        {
            _downloading = false;
            NotifyStatus();
            _downloadLock.Release();
        }
    }

    /// <summary>Automatically starts or stops listening based on Replay state, config, and test mode.</summary>
    public void SyncState(RecorderConfig rec, bool isReplayActive)
    {
        _phrasesRaw = rec.VoicePhrases ?? "";
        _sensitivity = rec.VoiceSensitivity ?? "normal";
        _cooldownSec = Math.Clamp(rec.VoiceCooldownSeconds, 2, 60);
        string desiredLang = GetSpec(rec.VoiceLanguage).Lang;

        bool shouldListen = _testMode || (rec.VoiceClipEnabled && isReplayActive);

        lock (_lock)
        {
            if (!shouldListen)
            {
                if (_listening) StopLocked();
                NotifyStatus(rec);
                return;
            }

            if (!IsModelInstalled(desiredLang))
            {
                if (_listening) StopLocked();
                NotifyStatus(rec);
                return;
            }

            if (_listening && string.Equals(_activeLang, desiredLang, StringComparison.OrdinalIgnoreCase))
            {
                NotifyStatus(rec);
                return;
            }

            if (_listening) StopLocked();
            StartLocked(desiredLang);
            NotifyStatus(rec);
        }
    }

    public void SetTestMode(bool enabled, RecorderConfig rec, bool isReplayActive)
    {
        _testMode = enabled;
        _lastError = "";
        if (enabled) _lastHeard = "";
        SyncState(rec, isReplayActive);
    }

    private void StartLocked(string lang)
    {
        _stopFlag = false;
        _activeLang = lang;
        _lastError = "";
        _listening = true;

        _captureThread = new Thread(() => CaptureLoop(lang))
        {
            IsBackground = true,
            Name = "ClipForge-VoiceTrigger",
            Priority = ThreadPriority.BelowNormal
        };
        _captureThread.Start();
    }

    private void StopLocked()
    {
        _stopFlag = true;
        var t = _captureThread;
        _captureThread = null;
        if (t != null && t.IsAlive && t != Thread.CurrentThread)
        {
            try { t.Join(1500); } catch (Exception ignored) { Log.Ignored(ignored); }
        }
        _listening = false;
    }

    private void NotifyStatus(RecorderConfig? rec = null)
    {
        try { _onStatusChanged(Status(rec)); } catch (Exception ignored) { Log.Ignored(ignored); }
    }

    // ==================== NATIVE WINMM SHARED MIC CAPTURE + VOSK LOOP ====================
    private const uint WAVE_MAPPER = 0xFFFFFFFF;
    private const uint CALLBACK_EVENT = 0x00050000;
    private const uint WHDR_DONE = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveInOpen(out IntPtr hWaveIn, uint uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
    [DllImport("winmm.dll")]
    private static extern int waveInPrepareHeader(IntPtr hWaveIn, IntPtr lpWaveInHdr, int uSize);
    [DllImport("winmm.dll")]
    private static extern int waveInUnprepareHeader(IntPtr hWaveIn, IntPtr lpWaveInHdr, int uSize);
    [DllImport("winmm.dll")]
    private static extern int waveInAddBuffer(IntPtr hWaveIn, IntPtr lpWaveInHdr, int uSize);
    [DllImport("winmm.dll")]
    private static extern int waveInStart(IntPtr hWaveIn);
    [DllImport("winmm.dll")]
    private static extern int waveInReset(IntPtr hWaveIn);
    [DllImport("winmm.dll")]
    private static extern int waveInClose(IntPtr hWaveIn);

    private void CaptureLoop(string lang)
    {
        string modelPath = GetModelPath(lang);
        Model? model = null;
        VoskRecognizer? recognizer = null;
        IntPtr hWaveIn = IntPtr.Zero;
        using var audioEvent = new AutoResetEvent(false);

        const int bufCount = 4;
        const int bufBytes = 3200; // 100 ms @ 16kHz 16-bit mono
        var buffers = new byte[bufCount][];
        var bufHandles = new GCHandle[bufCount];
        var hdrPtrs = new IntPtr[bufCount];
        int hdrSize = Marshal.SizeOf<WAVEHDR>();

        try
        {
            model = new Model(modelPath);
            recognizer = new VoskRecognizer(model, 16000.0f);
            recognizer.SetMaxAlternatives(0);
            recognizer.SetWords(false);

            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1, // PCM
                nChannels = 1,
                nSamplesPerSec = 16000,
                wBitsPerSample = 16,
                nBlockAlign = 2,
                nAvgBytesPerSec = 32000,
                cbSize = 0
            };

            int rc = waveInOpen(out hWaveIn, WAVE_MAPPER, ref fmt, audioEvent.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
            if (rc != 0 || hWaveIn == IntPtr.Zero)
            {
                _lastError = $"Nie można otworzyć mikrofonu (winmm kod {rc}). Sprawdź uprawnienia mikrofonu w Windows.";
                _listening = false;
                NotifyStatus();
                return;
            }

            for (int i = 0; i < bufCount; i++)
            {
                buffers[i] = new byte[bufBytes];
                bufHandles[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);
                var hdr = new WAVEHDR
                {
                    lpData = bufHandles[i].AddrOfPinnedObject(),
                    dwBufferLength = bufBytes,
                    dwFlags = 0
                };
                Marshal.StructureToPtr(hdr, hdrPtrs[i], false);
                waveInPrepareHeader(hWaveIn, hdrPtrs[i], hdrSize);
                waveInAddBuffer(hWaveIn, hdrPtrs[i], hdrSize);
            }

            waveInStart(hWaveIn);

            DateTime lastSpeechUtc = DateTime.MinValue;
            DateTime lastPartialCheckUtc = DateTime.MinValue;
            bool inSpeechWindow = false;
            string prevHeardBroadcast = "";

            while (!_stopFlag)
            {
                audioEvent.WaitOne(200);
                if (_stopFlag) break;

                for (int i = 0; i < bufCount; i++)
                {
                    if (_stopFlag) break;
                    var hdr = Marshal.PtrToStructure<WAVEHDR>(hdrPtrs[i]);
                    if ((hdr.dwFlags & WHDR_DONE) == 0) continue;

                    int recorded = (int)Math.Min(hdr.dwBytesRecorded, (uint)bufBytes);
                    if (recorded > 0)
                    {
                        double rms = ComputeRms16(buffers[i], recorded);
                        // Gentle energy gate: 0.0% CPU during silence while catching even quiet voice
                        if (rms >= 180)
                        {
                            lastSpeechUtc = DateTime.UtcNow;
                            inSpeechWindow = true;
                        }

                        if (inSpeechWindow)
                        {
                            bool isFinal = recognizer.AcceptWaveform(buffers[i], recorded);
                            if (isFinal)
                            {
                                string txt = ExtractJsonField(recognizer.Result(), "text");
                                if (!string.IsNullOrWhiteSpace(txt))
                                {
                                    HandleRecognizedText(txt, true, recognizer, ref prevHeardBroadcast);
                                }
                            }
                            else if ((DateTime.UtcNow - lastPartialCheckUtc).TotalMilliseconds >= 220)
                            {
                                lastPartialCheckUtc = DateTime.UtcNow;
                                string partial = ExtractJsonField(recognizer.PartialResult(), "partial");
                                if (!string.IsNullOrWhiteSpace(partial))
                                {
                                    HandleRecognizedText(partial, false, recognizer, ref prevHeardBroadcast);
                                }
                            }

                            if ((DateTime.UtcNow - lastSpeechUtc).TotalSeconds > 1.8)
                            {
                                string tail = ExtractJsonField(recognizer.FinalResult(), "text");
                                if (!string.IsNullOrWhiteSpace(tail))
                                    HandleRecognizedText(tail, true, recognizer, ref prevHeardBroadcast);
                                inSpeechWindow = false;
                            }
                        }
                    }

                    // Re-queue buffer cleanly
                    hdr.dwFlags &= ~WHDR_DONE;
                    hdr.dwBytesRecorded = 0;
                    Marshal.StructureToPtr(hdr, hdrPtrs[i], false);
                    waveInAddBuffer(hWaveIn, hdrPtrs[i], hdrSize);
                }
            }
        }
        catch (Exception ex)
        {
            _lastError = "Błąd nasłuchiwania głosowego: " + ex.Message;
        }
        finally
        {
            if (hWaveIn != IntPtr.Zero)
            {
                try { waveInReset(hWaveIn); } catch (Exception ignored) { Log.Ignored(ignored); }
                for (int i = 0; i < bufCount; i++)
                {
                    if (hdrPtrs[i] != IntPtr.Zero)
                    {
                        try { waveInUnprepareHeader(hWaveIn, hdrPtrs[i], hdrSize); } catch (Exception ignored) { Log.Ignored(ignored); }
                        Marshal.FreeHGlobal(hdrPtrs[i]);
                    }
                    if (bufHandles[i].IsAllocated) bufHandles[i].Free();
                }
                try { waveInClose(hWaveIn); } catch (Exception ignored) { Log.Ignored(ignored); }
            }
            try { recognizer?.Dispose(); } catch (Exception ignored) { Log.Ignored(ignored); }
            try { model?.Dispose(); } catch (Exception ignored) { Log.Ignored(ignored); }
            _listening = false;
            NotifyStatus();
        }
    }

    private void HandleRecognizedText(string rawText, bool isFinal, VoskRecognizer recognizer, ref string prevBroadcast)
    {
        string trimmed = rawText.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;
        _lastHeard = trimmed;

        if (_testMode && (isFinal || !string.Equals(trimmed, prevBroadcast, StringComparison.Ordinal)))
        {
            prevBroadcast = trimmed;
            try { _onHeard(trimmed, isFinal); } catch (Exception ignored) { Log.Ignored(ignored); }
        }

        string? matched = MatchAnyPhrase(trimmed, _phrasesRaw, _sensitivity);
        if (matched == null) return;

        int cd = _testMode ? 2 : Math.Clamp(_cooldownSec, 2, 60);
        if ((DateTime.UtcNow - _lastTriggerUtc).TotalSeconds < cd) return;

        _lastTriggerUtc = DateTime.UtcNow;
        _lastTriggeredPhrase = matched;
        _lastTriggerTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        try { recognizer.Reset(); } catch (Exception ignored) { Log.Ignored(ignored); }
        prevBroadcast = "";

        try { _onTriggered(matched, trimmed, _testMode); } catch (Exception ignored) { Log.Ignored(ignored); }
        NotifyStatus();
    }

    private static double ComputeRms16(byte[] pcm, int length)
    {
        int samples = length / 2;
        if (samples <= 0) return 0;
        double sumSq = 0;
        for (int i = 0; i < length - 1; i += 2)
        {
            short s = (short)(pcm[i] | (pcm[i + 1] << 8));
            sumSq += s * (double)s;
        }
        return Math.Sqrt(sumSq / samples);
    }

    private static string ExtractJsonField(string json, string prop)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
                return el.GetString() ?? "";
        }
        catch (Exception ignored) { Log.Ignored(ignored); }
        return "";
    }

    // ==================== PHRASE NORMALIZATION & FUZZY MATCHER ====================
    public static string NormalizeText(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s.ToLowerInvariant())
        {
            char mapped = ch switch
            {
                'ą' => 'a',
                'ć' => 'c',
                'ę' => 'e',
                'ł' => 'l',
                'ń' => 'n',
                'ó' => 'o',
                'ś' => 's',
                'ź' or 'ż' => 'z',
                _ => ch
            };
            sb.Append(char.IsLetterOrDigit(mapped) ? mapped : ' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    public static string? MatchAnyPhrase(string heardRaw, string phrasesRaw, string sensitivity = "normal")
    {
        string heardNorm = NormalizeText(heardRaw);
        if (string.IsNullOrEmpty(heardNorm)) return null;

        var phrases = (phrasesRaw ?? "")
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length >= 2)
            .ToList();
        if (phrases.Count == 0) return null;

        string sens = (sensitivity ?? "normal").ToLowerInvariant();
        string paddedHeard = " " + heardNorm + " ";
        var heardWords = heardNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawPhrase in phrases)
        {
            string pNorm = NormalizeText(rawPhrase);
            if (string.IsNullOrEmpty(pNorm)) continue;

            // 1. Exact word-bounded phrase match (works in all sensitivity modes)
            if (paddedHeard.Contains(" " + pNorm + " ", StringComparison.Ordinal))
                return rawPhrase;

            if (sens == "strict") continue;

            // 2. Relaxed substring match for distinctive phrases >= 5 chars (e.g. "klipuj" inside "zaklipuj")
            if (sens == "relaxed" && pNorm.Length >= 5 && heardNorm.Contains(pNorm, StringComparison.Ordinal))
                return rawPhrase;

            // 3. Fuzzy word-window Levenshtein matching (handles slight ASR phonetic variations like "klipuj" vs "klipój"/"clipuj")
            var pWords = pNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (pWords.Length == 1 && pNorm.Length >= 5)
            {
                int maxDist = (sens == "relaxed" && pNorm.Length >= 6) ? 2 : 1;
                foreach (var hw in heardWords)
                {
                    if (Math.Abs(hw.Length - pNorm.Length) <= maxDist && Levenshtein(hw, pNorm) <= maxDist)
                        return rawPhrase;
                }
            }
            else if (pWords.Length >= 2 && heardWords.Length >= pWords.Length)
            {
                for (int i = 0; i <= heardWords.Length - pWords.Length; i++)
                {
                    bool allClose = true;
                    for (int k = 0; k < pWords.Length; k++)
                    {
                        string pw = pWords[k];
                        string hw = heardWords[i + k];
                        int maxD = pw.Length >= 5 ? 1 : 0;
                        if (sens == "relaxed" && pw.Length >= 4) maxD = 1;
                        if (Levenshtein(hw, pw) > maxD) { allClose = false; break; }
                    }
                    if (allClose) return rawPhrase;
                }
            }
        }
        return null;
    }

    private static int Levenshtein(string a, string b)
    {
        if (a == b) return 0;
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }

    public void Dispose()
    {
        lock (_lock) StopLocked();
    }
}
