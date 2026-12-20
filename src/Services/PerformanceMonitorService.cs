// Copyright (c) 2026 bili12685
// SPDX-License-Identifier: LicenseRef-MITNC-1.0

using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Utils;

namespace SwiftlyS2_Retakes.Services;

/// <summary>
/// Runtime server monitor for diagnosing stutters, tick stalls, GC pauses, and Retakes phase durations.
/// Completely inert (no OnTick subscription, no file I/O) unless <c>retakes_perf_debug 1</c> or <c>!perfdebug</c> is active.
/// Writes timestamped logs asynchronously on a background thread so logging never stalls the game thread.
/// </summary>
public sealed class PerformanceMonitorService : IPerformanceMonitorService
{
  private const string PerfDebugConVarName = "retakes_perf_debug";

  private readonly ISwiftlyCore _core;
  private readonly ILogger _logger;
  private readonly IConVar<bool> _enabled;
  private readonly IConVar<float> _spikeThresholdMs;
  private readonly string _logFilePath;

  private bool _registered;
  private bool _tickSubscribed;

  private Channel<string>? _logChannel;
  private Task? _writerTask;

  private long _lastTickTimestamp;
  private long _roundStartTimestamp;
  private long _freezeEndTimestamp;
  private string _lastPhase = "idle";

  // 1-second rolling window stats during the first 6 seconds after FreezeEnd
  private bool _trackingPostFreezeWindow;
  private int _postFreezeWindowIndex;
  private long _windowStartTimestamp;
  private int _windowTickCount;
  private double _windowTickSumMs;
  private double _windowMaxTickMs;
  private int _windowSpikeCount;
  private int _windowStartGc0;
  private int _windowStartGc1;
  private int _windowStartGc2;

  private int _lastGc0;
  private int _lastGc1;
  private int _lastGc2;

  // Aggregated loadout metrics per round
  private int _loadoutCount;
  private double _loadoutTotalMs;
  private double _loadoutStripMs;
  private double _loadoutPrefsMs;
  private double _loadoutGiveMs;
  private double _loadoutMaxMs;
  private bool _loadoutSummaryScheduled;

  public bool IsEnabled => _enabled.Value;
  public string LogFilePath => _logFilePath;

  public PerformanceMonitorService(ISwiftlyCore core, ILogger logger)
  {
    _core = core;
    _logger = logger;

    var baseDir = !string.IsNullOrWhiteSpace(core.PluginDataDirectory)
      ? core.PluginDataDirectory
      : core.PluginPath;
    _logFilePath = Path.Combine(baseDir, "perf-debug.log");

    _enabled = core.ConVar.CreateOrFind(
      PerfDebugConVarName,
      "Enable Retakes server tick / GC / phase performance debugger",
      false);

    _spikeThresholdMs = core.ConVar.CreateOrFind(
      "retakes_perf_spike_ms",
      "Tick delta threshold in milliseconds to log a server tick stall warning",
      35.0f,
      18.0f,
      5000.0f);
  }

  public void Register()
  {
    if (_registered) return;
    _core.Event.OnConVarValueChanged += OnConVarValueChanged;
    _registered = true;
    SyncTickSubscription(_enabled.Value);
  }

  public void Unregister()
  {
    if (!_registered) return;
    _core.Event.OnConVarValueChanged -= OnConVarValueChanged;
    _registered = false;
    SyncTickSubscription(false);
  }

  public bool Toggle()
  {
    var next = !_enabled.Value;
    _enabled.Value = next;
    SyncTickSubscription(next);
    return next;
  }

  private void OnConVarValueChanged(IOnConVarValueChanged e)
  {
    if (!e.ConVarName.Equals(PerfDebugConVarName, StringComparison.OrdinalIgnoreCase))
      return;

    var nowEnabled = e.NewValue.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                     e.NewValue.Equals("true", StringComparison.OrdinalIgnoreCase);
    SyncTickSubscription(nowEnabled);
  }

  private void SyncTickSubscription(bool shouldRun)
  {
    if (shouldRun && !_tickSubscribed)
    {
      StartFileWriter();
      _lastTickTimestamp = Stopwatch.GetTimestamp();
      _lastGc0 = GC.CollectionCount(0);
      _lastGc1 = GC.CollectionCount(1);
      _lastGc2 = GC.CollectionCount(2);
      _trackingPostFreezeWindow = false;
      _core.Event.OnTick += OnTick;
      _tickSubscribed = true;

      EmitLog($"Debugger ENABLED (spikeThreshold={_spikeThresholdMs.Value:F1}ms, map={GetMapName()}, file={_logFilePath}). Toggle off with 'retakes_perf_debug 0' or '!perfdebug'.");
    }
    else if (!shouldRun && _tickSubscribed)
    {
      _core.Event.OnTick -= OnTick;
      _tickSubscribed = false;
      _trackingPostFreezeWindow = false;
      EmitLog("Debugger DISABLED.");
      StopFileWriter();
    }
  }

  private void StartFileWriter()
  {
    StopFileWriter();

    var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
    {
      SingleReader = true,
      SingleWriter = false
    });
    _logChannel = channel;
    var path = _logFilePath;

    _writerTask = Task.Run(async () =>
    {
      try
      {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
          Directory.CreateDirectory(dir);
        }

        await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, useAsync: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        await foreach (var line in channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
          await writer.WriteLineAsync(line).ConfigureAwait(false);
          await writer.FlushAsync().ConfigureAwait(false);
        }
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "[Retakes Perf] Failed to write perf log file {Path}", path);
      }
    });
  }

  private void StopFileWriter()
  {
    var channel = _logChannel;
    _logChannel = null;
    channel?.Writer.TryComplete();
    _writerTask = null;
  }

  private void EmitLog(string message)
  {
    var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [Retakes Perf] {message}";
    _logChannel?.Writer.TryWrite(line);
    _logger.LogWarning("[Retakes Perf] {Message}", message);
  }

  private void OnTick()
  {
    if (!_enabled.Value)
    {
      SyncTickSubscription(false);
      return;
    }

    var now = Stopwatch.GetTimestamp();
    var deltaMs = ElapsedMs(_lastTickTimestamp, now);
    _lastTickTimestamp = now;

    var gc0 = GC.CollectionCount(0);
    var gc1 = GC.CollectionCount(1);
    var gc2 = GC.CollectionCount(2);
    var dGc0 = gc0 - _lastGc0;
    var dGc1 = gc1 - _lastGc1;
    var dGc2 = gc2 - _lastGc2;
    _lastGc0 = gc0;
    _lastGc1 = gc1;
    _lastGc2 = gc2;

    var threshold = _spikeThresholdMs.Value;
    if (deltaMs >= threshold)
    {
      var sinceStart = _roundStartTimestamp > 0 ? ElapsedSeconds(_roundStartTimestamp, now) : -1.0;
      var sinceFreeze = _freezeEndTimestamp > 0 ? ElapsedSeconds(_freezeEndTimestamp, now) : -1.0;

      EmitLog(
        $"TICK STALL {deltaMs:F1}ms | map={GetMapName()} | sinceStart={sinceStart:F2}s | sinceFreezeEnd={sinceFreeze:F2}s | lastPhase={_lastPhase} | GC(+{dGc0}/+{dGc1}/+{dGc2}) | humansAlive={CountAliveHumans()}");
    }

    if (_trackingPostFreezeWindow)
    {
      _windowTickCount++;
      _windowTickSumMs += deltaMs;
      if (deltaMs > _windowMaxTickMs) _windowMaxTickMs = deltaMs;
      if (deltaMs >= threshold) _windowSpikeCount++;

      var windowElapsedSec = ElapsedSeconds(_windowStartTimestamp, now);
      if (windowElapsedSec >= 1.0)
      {
        _postFreezeWindowIndex++;
        var avgMs = _windowTickCount > 0 ? _windowTickSumMs / _windowTickCount : 0.0;
        var wGc0 = gc0 - _windowStartGc0;
        var wGc1 = gc1 - _windowStartGc1;
        var wGc2 = gc2 - _windowStartGc2;

        EmitLog(
          $"FreezeEnd +{_postFreezeWindowIndex}s | map={GetMapName()} | ticks={_windowTickCount} | avg={avgMs:F1}ms | max={_windowMaxTickMs:F1}ms | spikes={_windowSpikeCount} | GC({wGc0}/{wGc1}/{wGc2}) | humansAlive={CountAliveHumans()}");

        if (_postFreezeWindowIndex >= 6)
        {
          _trackingPostFreezeWindow = false;
        }
        else
        {
          ResetWindow(now, gc0, gc1, gc2);
        }
      }
    }
  }

  public void MarkRoundPrestart(double totalMs, double queueMs, double scrambleMs, double balanceMs, double spawnsMs)
  {
    if (!_enabled.Value) return;
    _lastPhase = "RoundPrestart";
    _freezeEndTimestamp = 0;
    _trackingPostFreezeWindow = false;
    ResetLoadoutBatch();

    EmitLog(
      $"RoundPrestart total={totalMs:F2}ms (queue={queueMs:F2}ms, scramble={scrambleMs:F2}ms, balance={balanceMs:F2}ms, spawns={spawnsMs:F2}ms) | map={GetMapName()}");
  }

  public void MarkRoundStart(double totalMs, string bombsite, string roundType)
  {
    if (!_enabled.Value) return;
    _roundStartTimestamp = Stopwatch.GetTimestamp();
    _freezeEndTimestamp = 0;
    _lastPhase = "RoundStart";

    EmitLog(
      $"RoundStart total={totalMs:F2}ms | map={GetMapName()} | site={bombsite} | type={roundType} | humansAlive={CountAliveHumans()}");
  }

  public void MarkRoundFreezeEnd(double totalMs)
  {
    if (!_enabled.Value) return;
    var now = Stopwatch.GetTimestamp();
    _freezeEndTimestamp = now;
    _lastPhase = "RoundFreezeEnd";

    var sinceStart = _roundStartTimestamp > 0 ? ElapsedSeconds(_roundStartTimestamp, now) : -1.0;
    EmitLog(
      $"FreezeEnd total={totalMs:F2}ms (roundStart+{sinceStart:F2}s) | map={GetMapName()} | humansAlive={CountAliveHumans()} -> monitoring next 6s");

    _trackingPostFreezeWindow = true;
    _postFreezeWindowIndex = 0;
    ResetWindow(now, GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
  }

  public void MarkRoundEnd()
  {
    if (!_enabled.Value) return;
    _lastPhase = "RoundEnd";
    _trackingPostFreezeWindow = false;
  }

  public void MarkPhase(string phaseName, double elapsedMs, string? details = null)
  {
    if (!_enabled.Value) return;
    var now = Stopwatch.GetTimestamp();
    _lastPhase = phaseName;

    var sinceStart = _roundStartTimestamp > 0 ? ElapsedSeconds(_roundStartTimestamp, now) : -1.0;
    var sinceFreeze = _freezeEndTimestamp > 0 ? ElapsedSeconds(_freezeEndTimestamp, now) : -1.0;
    var suffix = string.IsNullOrEmpty(details) ? string.Empty : $" | {details}";

    EmitLog($"Phase {phaseName} took {elapsedMs:F2}ms (start+{sinceStart:F2}s, freeze+{sinceFreeze:F2}s){suffix}");
  }

  public void RecordLoadout(int slot, double totalMs, double stripMs, double prefsMs, double giveMs)
  {
    if (!_enabled.Value) return;

    _loadoutCount++;
    _loadoutTotalMs += totalMs;
    _loadoutStripMs += stripMs;
    _loadoutPrefsMs += prefsMs;
    _loadoutGiveMs += giveMs;
    if (totalMs > _loadoutMaxMs) _loadoutMaxMs = totalMs;

    if (totalMs >= 5.0)
    {
      EmitLog(
        $"Slow GiveLoadout slot={slot}: total={totalMs:F2}ms (strip={stripMs:F2}ms, prefs={prefsMs:F2}ms, give={giveMs:F2}ms)");
    }

    if (!_loadoutSummaryScheduled)
    {
      _loadoutSummaryScheduled = true;
      _core.Scheduler.NextTick(() =>
      {
        _loadoutSummaryScheduled = false;
        if (!_enabled.Value || _loadoutCount == 0) return;

        EmitLog(
          $"GiveLoadout batch: {_loadoutCount} players | total={_loadoutTotalMs:F2}ms (max={_loadoutMaxMs:F2}ms, strip={_loadoutStripMs:F2}ms, prefs={_loadoutPrefsMs:F2}ms, give={_loadoutGiveMs:F2}ms)");
        ResetLoadoutBatch();
      });
    }
  }

  private void ResetWindow(long now, int gc0, int gc1, int gc2)
  {
    _windowStartTimestamp = now;
    _windowTickCount = 0;
    _windowTickSumMs = 0;
    _windowMaxTickMs = 0;
    _windowSpikeCount = 0;
    _windowStartGc0 = gc0;
    _windowStartGc1 = gc1;
    _windowStartGc2 = gc2;
  }

  private void ResetLoadoutBatch()
  {
    _loadoutCount = 0;
    _loadoutTotalMs = 0;
    _loadoutStripMs = 0;
    _loadoutPrefsMs = 0;
    _loadoutGiveMs = 0;
    _loadoutMaxMs = 0;
  }

  private string GetMapName()
  {
    try
    {
      return (_core.Engine.GlobalVars.MapName.Value ?? "unknown").Trim();
    }
    catch
    {
      return "unknown";
    }
  }

  private int CountAliveHumans()
  {
    var count = 0;
    try
    {
      foreach (var p in _core.PlayerManager.GetAlive())
      {
        if (p is not null && p.IsValid && PlayerUtil.IsHuman(p))
          count++;
      }
    }
    catch
    {
      // ignore
    }

    return count;
  }

  private static double ElapsedMs(long start, long end) =>
    (end - start) * 1000.0 / Stopwatch.Frequency;

  private static double ElapsedSeconds(long start, long end) =>
    (end - start) / (double)Stopwatch.Frequency;
}
