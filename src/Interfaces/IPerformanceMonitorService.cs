// Copyright (c) 2026 bili12685
// SPDX-License-Identifier: LicenseRef-MITNC-1.0

namespace SwiftlyS2_Retakes.Interfaces;

/// <summary>
/// Toggleable runtime server tick, GC, and Retakes phase performance monitor.
/// Zero tick overhead when <c>retakes_perf_debug</c> is disabled.
/// </summary>
public interface IPerformanceMonitorService
{
  bool IsEnabled { get; }
  string LogFilePath { get; }

  void Register();
  void Unregister();

  /// <summary>
  /// Toggles monitoring on or off and returns the new enabled state.
  /// </summary>
  bool Toggle();

  void MarkRoundPrestart(double totalMs, double queueMs, double scrambleMs, double balanceMs, double spawnsMs);
  void MarkRoundStart(double totalMs, string bombsite, string roundType);
  void MarkRoundFreezeEnd(double totalMs);
  void MarkRoundEnd();
  void MarkPhase(string phaseName, double elapsedMs, string? details = null);
  void RecordLoadout(int slot, double totalMs, double stripMs, double prefsMs, double giveMs);
}
