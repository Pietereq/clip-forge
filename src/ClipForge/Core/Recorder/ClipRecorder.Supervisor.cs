using System.Diagnostics;

namespace ClipForge.Core;

/// <summary>Every two seconds: which game is running, private windows, automatic start and stop, new sound sources.</summary>
public sealed partial class ClipRecorder
{
    private string _detectedGame = "";
    private string _detectedProcess = "";
    private bool _pausedByDrm;
    private string _pauseReason = "";
    private string? _resumeModeAfterDrm;
    private DateTimeOffset? _drmFirstSeenUtc;
    private bool _startedByAutoGame;
    private DateTimeOffset _lastGameSeenAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAudioCheckAt = DateTimeOffset.MinValue;
    private DateTimeOffset _autoStartRetryAt = DateTimeOffset.MinValue;
    private readonly Queue<DateTimeOffset> _recoveryTimestamps = new();
    private CancellationTokenSource? _supervisorCts;

    private void StartSupervisor()
    {
        _supervisorCts = new CancellationTokenSource();
        var token = _supervisorCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(2000, token);
                    RunSupervisorTick();
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { Log.WarnThrottled("nagrywanie", "Błąd nadzoru nagrywania", ex); }
            }
        });
    }

    private void RunSupervisorTick()
    {
        var cfg = ConfigStore.Load();
        var fg = Win32Helpers.GetForegroundAppInfo();
        var game = GameDetector.Detect(fg, _catalog, cfg.KnownGames);
        bool gameAlive = UpdateDetectedGame(game);

        if (HandlePrivacyPause(cfg.Recorder, fg)) return;
        if (_pausedByDrm) return;
        if (HandleAutoRecord(cfg.Recorder, game != null, gameAlive)) return;
        if (game != null) ApplyProfileIfNeeded(cfg);
        AttachNewAudioApps(cfg);
    }

    /// <summary>A game counts as running until its process ends, so Alt+Tab to a browser changes nothing.</summary>
    private bool UpdateDetectedGame(DetectedGame? game)
    {
        if (game != null)
        {
            _lastGameSeenAt = DateTimeOffset.UtcNow;
            GameDetector.Remember(game);
            if (!string.Equals(_detectedGame, game.Name, StringComparison.OrdinalIgnoreCase))
            {
                _detectedGame = game.Name;
                _detectedProcess = game.Process;
                Log.Info("gry", $"Wykryto grę: {game.Name} ({game.Process}, {game.Source})");
                if (IsActive) EmitState();
            }
            return true;
        }
        if (_detectedProcess.Length == 0) return false;
        bool ignored = ConfigStore.Load().KnownGames.Any(k => k.Ignored && string.Equals(k.Process, _detectedProcess, StringComparison.OrdinalIgnoreCase));
        if (!ignored && IsProcessRunning(_detectedProcess)) return true;
        _detectedGame = "";
        _detectedProcess = "";
        if (IsActive) EmitState();
        return false;
    }

    private static bool IsProcessRunning(string name)
    {
        var list = Process.GetProcessesByName(name);
        foreach (var p in list) p.Dispose();
        return list.Length > 0;
    }

    /// <summary>Restarting empties the buffer, so it happens only when the profile really changes something.</summary>
    private void ApplyProfileIfNeeded(AppConfig cfg)
    {
        lock (_lock)
        {
            if (_mode != "replay") return;
            var profile = FindProfile(cfg, _detectedGame);
            if (profile == null || string.Equals(_activeProfileName, profile.GameName, StringComparison.OrdinalIgnoreCase)) return;
            var tuned = CloneWithProfile(_baseSettings, profile);
            bool mediaPlaying = profile.MuteMedia && _slotOwners.Values.Any(IsMediaApp);
            if (!SameQuality(tuned, _activeSettings) || mediaPlaying)
            {
                try { StartWithFallback("replay", _baseSettings, _activeManualApps, 0); }
                catch (Exception ex) { Log.Error("nagrywanie", $"Nie udało się włączyć profilu {profile.GameName}", ex); }
                return;
            }
            _activeProfileName = profile.GameName;
            EmitState();
        }
    }

    private static bool SameQuality(RecorderConfig a, RecorderConfig b) =>
        a.Resolution == b.Resolution && a.Fps == b.Fps && a.Quality == b.Quality && a.BufferSeconds == b.BufferSeconds;

    /// <returns>True when the capture was just paused or resumed.</returns>
    private bool HandlePrivacyPause(RecorderConfig rec, ForegroundAppInfo? fg)
    {
        string reason = "";
        bool isPrivate = rec.PauseOnDrmPrivacy && Win32Helpers.IsDrmOrPrivateWindow(fg, out reason, rec.DrmCustomKeywords, rec.DrmExcludedKeywords);
        if (isPrivate)
        {
            _drmFirstSeenUtc ??= DateTimeOffset.UtcNow;
            // Five seconds of grace: a quick click on the second monitor must not cost the whole buffer
            if ((DateTimeOffset.UtcNow - _drmFirstSeenUtc.Value).TotalSeconds < 5.0) return false;
            lock (_lock)
            {
                if (_mode == "idle" || _pausedByDrm) return false;
                _resumeModeAfterDrm = _mode;
                _pausedByDrm = true;
                _pauseReason = $"Pauza prywatności / DRM ({reason})";
                StopInternal(clearDrmState: false);
                return true;
            }
        }

        _drmFirstSeenUtc = null;
        lock (_lock)
        {
            if (!_pausedByDrm) return false;
            string? mode = _resumeModeAfterDrm;
            _pausedByDrm = false;
            _pauseReason = "";
            _resumeModeAfterDrm = null;
            if (!string.IsNullOrEmpty(mode))
            {
                try { StartWithFallback(mode, _baseSettings, _activeManualApps, 0); return true; }
                catch (Exception ex)
                {
                    Log.Error("nagrywanie", "Nie udało się wznowić nagrywania po pauzie prywatności", ex);
                    Win32Helpers.PlayErrorAlertSound();
                }
            }
            EmitState();
            return true;
        }
    }

    private bool HandleAutoRecord(RecorderConfig rec, bool gameInFront, bool gameAlive)
    {
        if (!rec.AutoRecordGamesOnly) return false;
        lock (_lock)
        {
            if (gameInFront && _mode == "idle" && DateTimeOffset.UtcNow >= _autoStartRetryAt)
            {
                try
                {
                    StartWithFallback("replay", rec, null, 0);
                    _startedByAutoGame = true;
                }
                catch (Exception ex)
                {
                    _autoStartRetryAt = DateTimeOffset.UtcNow.AddSeconds(30);
                    Log.Error("nagrywanie", "Automatyczny start w grze nie powiódł się, kolejna próba za 30 s", ex);
                    Win32Helpers.PlayErrorAlertSound();
                }
                return true;
            }
            if (!gameAlive && _mode == "replay" && _startedByAutoGame && (DateTimeOffset.UtcNow - _lastGameSeenAt).TotalSeconds > 12)
            {
                _startedByAutoGame = false;
                StopInternal(clearDrmState: true);
                return true;
            }
        }
        return false;
    }

    /// <summary>Connects programs that started making sound later to the reserve tracks. The capture keeps running.</summary>
    private void AttachNewAudioApps(AppConfig cfg)
    {
        lock (_lock)
        {
            if (_mode == "idle" || !_activeSettings.AutoCaptureAllApps || !_activeSettings.DynamicAudioRefresh) return;
            if ((DateTimeOffset.UtcNow - _lastAudioCheckAt).TotalSeconds < 4) return;
            _lastAudioCheckAt = DateTimeOffset.UtcNow;
            if (!_audioSessions.Any(IsReserve)) return;
        }

        var apps = WasapiEngine.ListAudioApps(excludeSystemNoise: true);
        lock (_lock)
        {
            if (_mode == "idle") return;
            bool muteMedia = FindProfile(cfg, _detectedGame)?.MuteMedia == true;
            bool changed = false;
            foreach (var app in apps)
            {
                if (_activeAudioProcs.Contains(AudioKey(app)) || (muteMedia && IsMediaApp(app))) continue;
                var slot = PickSlot(app);
                if (slot == null)
                {
                    Log.WarnThrottled("dźwięk", $"Brak wolnej ścieżki dla {app.name}");
                    continue;
                }
                if (_slotOwners.TryGetValue(slot, out var old)) _activeAudioProcs.Remove(AudioKey(old));
                slot.Assign(app.pid, app.name);
                _slotOwners[slot] = app;
                _activeAudioProcs.Add(AudioKey(app));
                Log.Info("dźwięk", $"Dołączono {app.name} w trakcie nagrywania");
                changed = true;
            }
            if (changed) EmitState();
        }
    }

    private static bool IsReserve(WasapiPipeSession s) => s.PipeName.Contains("_spare_", StringComparison.Ordinal);

    private WasapiPipeSession? PickSlot(AudioAppItem app)
    {
        var reserve = _audioSessions.Where(IsReserve).ToList();
        // The same program after a restart returns to its own track
        return reserve.FirstOrDefault(s => _slotOwners.TryGetValue(s, out var o) && string.Equals(o.process, app.process, StringComparison.OrdinalIgnoreCase) && !IsAlive(o.pid))
            ?? reserve.FirstOrDefault(s => !s.IsAssigned)
            ?? reserve.FirstOrDefault(s => _slotOwners.TryGetValue(s, out var o) && !IsAlive(o.pid));
    }

    private static bool IsAlive(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
    }
}
