using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.SchemaDefinitions;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Models;
using SwiftlyS2_Retakes.Utils;

namespace SwiftlyS2_Retakes.Services;

public sealed class SpawnVisualizationService : ISpawnVisualizationService
{
  private const float OrientationUpdateIntervalSeconds = 0.1f;
  private const float ViewerMoveThresholdSq = 4.0f;

  private readonly ILogger _logger;
  private readonly ISwiftlyCore _core;

  private readonly List<uint> _beamEntityIndices = new();

  private readonly Dictionary<int, List<uint>> _textEntityIndicesByViewer = new();
  private readonly Dictionary<int, (float X, float Y)> _lastViewerPositions = new();
  private readonly Dictionary<uint, Vector> _textPositions = new();
  private readonly HashSet<int> _activeViewers = new();
  private readonly List<int> _staleViewersScratch = new();

  private bool _handlersRegistered;
  private CancellationTokenSource? _orientationTimerCts;

  public SpawnVisualizationService(ILogger logger, ISwiftlyCore core)
  {
    _logger = logger;
    _core = core;
  }

  private void EnsureHandlersRegistered()
  {
    if (!_handlersRegistered)
    {
      _core.Event.OnClientDisconnected += OnClientDisconnected;
      _handlersRegistered = true;
    }

    if (_orientationTimerCts is null || _orientationTimerCts.IsCancellationRequested)
    {
      _orientationTimerCts?.Dispose();
      _orientationTimerCts = _core.Scheduler.DelayAndRepeatBySeconds(
        OrientationUpdateIntervalSeconds,
        OrientationUpdateIntervalSeconds,
        UpdateLabelOrientations);
      _core.Scheduler.StopOnMapChange(_orientationTimerCts);
    }
  }

  private void UnregisterHandlersIfNotNeeded()
  {
    if (_activeViewers.Count != 0) return;

    _orientationTimerCts?.Cancel();
    _orientationTimerCts?.Dispose();
    _orientationTimerCts = null;

    if (!_handlersRegistered) return;
    _core.Event.OnClientDisconnected -= OnClientDisconnected;
    _handlersRegistered = false;
  }

  private void OnClientDisconnected(IOnClientDisconnectedEvent @event)
  {
    RemoveViewer(@event.PlayerId);
  }

  private void RemoveViewer(int viewerSlot)
  {
    var removed = _activeViewers.Remove(viewerSlot);
    _lastViewerPositions.Remove(viewerSlot);

    if (_textEntityIndicesByViewer.TryGetValue(viewerSlot, out var textIndices))
    {
      foreach (var idx in textIndices)
      {
        var text = _core.EntitySystem.GetEntityByIndex<CPointWorldText>(idx);
        if (text is not null && text.IsValid)
        {
          text.Despawn();
        }

        _textPositions.Remove(idx);
      }

      textIndices.Clear();
      _textEntityIndicesByViewer.Remove(viewerSlot);
      removed = true;
    }

    if (removed)
    {
      UnregisterHandlersIfNotNeeded();
    }
  }

  private void UpdateLabelOrientations()
  {
    if (_activeViewers.Count == 0) return;

    _staleViewersScratch.Clear();

    foreach (var viewerSlot in _activeViewers)
    {
      var player = _core.PlayerManager.GetPlayer(viewerSlot);
      if (player is null || !player.IsValid)
      {
        _staleViewersScratch.Add(viewerSlot);
        continue;
      }

      if (player.PlayerPawn is null) continue;

      var playerPos = player.PlayerPawn.AbsOrigin;
      if (playerPos is null) continue;

      var px = playerPos.Value.X;
      var py = playerPos.Value.Y;

      if (_lastViewerPositions.TryGetValue(viewerSlot, out var lastPos))
      {
        var moveDx = px - lastPos.X;
        var moveDy = py - lastPos.Y;
        if (moveDx * moveDx + moveDy * moveDy < ViewerMoveThresholdSq)
        {
          continue;
        }
      }

      _lastViewerPositions[viewerSlot] = (px, py);

      if (!_textEntityIndicesByViewer.TryGetValue(viewerSlot, out var textIndices)) continue;

      foreach (var index in textIndices)
      {
        var text = _core.EntitySystem.GetEntityByIndex<CPointWorldText>(index);
        if (text is null || !text.IsValid) continue;

        if (!_textPositions.TryGetValue(index, out var textPos)) continue;

        var dx = px - textPos.X;
        var dy = py - textPos.Y;
        var yaw = MathF.Atan2(dy, dx) * (180f / MathF.PI) + 90f;

        var newAngles = new QAngle(0f, yaw, 90f);
        text.Teleport(textPos, newAngles, Vector.Zero);
      }
    }

    if (_staleViewersScratch.Count > 0)
    {
      foreach (var staleSlot in _staleViewersScratch)
      {
        RemoveViewer(staleSlot);
      }
      _staleViewersScratch.Clear();
    }
  }

  public void ShowSpawns(IEnumerable<Spawn> spawns, Bombsite bombsite)
  {
    HideSpawns();

    var spawnList = spawns.Where(s => (bombsite == Bombsite.Both || s.Bombsite == bombsite) && (s.Team == Team.T || s.Team == Team.CT)).ToList();
    if (spawnList.Count == 0)
    {
      return;
    }

    foreach (var spawn in spawnList)
    {
      CreateBeam(spawn);
    }

    var viewers = GetHumanViewers();
    if (viewers.Count > 0)
    {
      var spawnLabels = new string[spawnList.Count];
      for (var i = 0; i < spawnList.Count; i++)
      {
        spawnLabels[i] = BuildLabel(spawnList[i]);
      }

      foreach (var viewer in viewers)
      {
        EnsureViewerInitialized(viewer);
        for (var i = 0; i < spawnList.Count; i++)
        {
          CreateLabelForViewer(viewer, spawnList[i], spawnLabels[i], viewers);
        }
      }
    }

    _logger.LogInformation("Retakes: Showing {Count} spawns for {Bombsite}", spawnList.Count, bombsite);
  }

  public void ShowSpawnsAndSmokes(IEnumerable<Spawn> spawns, IEnumerable<SmokeScenario> smokes, Bombsite bombsite)
  {
    HideSpawns();

    var spawnList = spawns
      .Where(s => (bombsite == Bombsite.Both || s.Bombsite == bombsite) && (s.Team == Team.T || s.Team == Team.CT))
      .ToList();

    var smokeList = smokes
      .Where(s => bombsite == Bombsite.Both || s.Bombsite == bombsite)
      .ToList();

    if (spawnList.Count == 0 && smokeList.Count == 0)
    {
      return;
    }

    foreach (var spawn in spawnList)
    {
      CreateBeam(spawn);
    }

    for (var i = 0; i < smokeList.Count; i++)
    {
      CreateSmokeBeam(smokeList[i]);
    }

    var viewers = GetHumanViewers();
    if (viewers.Count > 0)
    {
      var spawnLabels = new string[spawnList.Count];
      for (var i = 0; i < spawnList.Count; i++)
      {
        spawnLabels[i] = BuildLabel(spawnList[i]);
      }

      var smokeLabels = new string[smokeList.Count];
      for (var i = 0; i < smokeList.Count; i++)
      {
        smokeLabels[i] = BuildSmokeLabel(smokeList[i]);
      }

      foreach (var viewer in viewers)
      {
        EnsureViewerInitialized(viewer);

        for (var i = 0; i < spawnList.Count; i++)
        {
          CreateLabelForViewer(viewer, spawnList[i], spawnLabels[i], viewers);
        }

        for (var i = 0; i < smokeList.Count; i++)
        {
          CreateSmokeLabelForViewer(viewer, smokeList[i], smokeLabels[i], viewers);
        }
      }
    }

    _logger.LogInformation(
      "Retakes: Showing {SpawnCount} spawns and {SmokeCount} smokes for {Bombsite}",
      spawnList.Count,
      smokeList.Count,
      bombsite);
  }

  private List<IPlayer> GetHumanViewers()
  {
    var viewers = new List<IPlayer>();
    foreach (var p in _core.PlayerManager.GetAllPlayers())
    {
      if (p is not null && p.IsValid && PlayerUtil.IsHuman(p))
      {
        viewers.Add(p);
      }
    }
    return viewers;
  }

  public void HideSpawns()
  {
    foreach (var idx in _beamEntityIndices)
    {
      var beam = _core.EntitySystem.GetEntityByIndex<CBeam>(idx);
      if (beam is not null && beam.IsValid)
      {
        beam.Despawn();
      }
    }

    foreach (var kvp in _textEntityIndicesByViewer)
    {
      foreach (var idx in kvp.Value)
      {
        var text = _core.EntitySystem.GetEntityByIndex<CPointWorldText>(idx);
        if (text is not null && text.IsValid)
        {
          text.Despawn();
        }

        _textPositions.Remove(idx);
      }
      kvp.Value.Clear();
    }

    _beamEntityIndices.Clear();

    _textEntityIndicesByViewer.Clear();
    _lastViewerPositions.Clear();
    _textPositions.Clear();
    _activeViewers.Clear();
    UnregisterHandlersIfNotNeeded();
  }

  private void EnsureViewerInitialized(IPlayer viewer)
  {
    if (!_textEntityIndicesByViewer.ContainsKey(viewer.Slot))
    {
      _textEntityIndicesByViewer[viewer.Slot] = new List<uint>();
    }

    var viewerPos = viewer.PlayerPawn?.AbsOrigin;
    if (viewerPos is not null)
    {
      _lastViewerPositions[viewer.Slot] = (viewerPos.Value.X, viewerPos.Value.Y);
    }

    _activeViewers.Add(viewer.Slot);
    EnsureHandlersRegistered();
  }

  private void CreateLabelForViewer(IPlayer viewer, Spawn spawn, string labelText, List<IPlayer> allViewers)
  {
    try
    {
      var text = _core.EntitySystem.CreateEntityByDesignerName<CPointWorldText>("point_worldtext");
      if (text is null)
      {
        return;
      }

      text.DispatchSpawn();

      text.MessageText = labelText;
      text.Enabled = true;
      text.Color = new Color(255, 255, 255, 255);
      text.FontSize = 48f;
      text.Fullbright = true;
      text.WorldUnitsPerPx = 0.1f;
      text.JustifyHorizontal = PointWorldTextJustifyHorizontal_t.POINT_WORLD_TEXT_JUSTIFY_HORIZONTAL_CENTER;
      text.JustifyVertical = PointWorldTextJustifyVertical_t.POINT_WORLD_TEXT_JUSTIFY_VERTICAL_CENTER;

      var spawnPos = spawn.Position;
      var pos = new Vector(spawnPos.X, spawnPos.Y, spawnPos.Z + 50f);

      var viewerPos = viewer.PlayerPawn?.AbsOrigin;
      float yaw;
      if (viewerPos is not null)
      {
        var dx = viewerPos.Value.X - pos.X;
        var dy = viewerPos.Value.Y - pos.Y;
        yaw = MathF.Atan2(dy, dx) * (180f / MathF.PI) + 90f;
      }
      else
      {
        yaw = spawn.Angle.Yaw;
      }

      var angles = new QAngle(0f, yaw, 90f);
      text.Teleport(pos, angles, Vector.Zero);

      if (_textEntityIndicesByViewer.TryGetValue(viewer.Slot, out var list))
      {
        list.Add(text.Index);
      }

      _textPositions[text.Index] = pos;

      foreach (var other in allViewers)
      {
        if (other.Slot == viewer.Slot) continue;
        other.ShouldBlockTransmitEntity((int)text.Index, true);
      }
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Retakes: Failed to create spawn label for spawn {Id}", spawn.Id);
    }
  }

  private static string BuildLabel(Spawn spawn)
  {
    var teamLabel = spawn.Team == Team.CT ? "CT" : "T";
    var nameLabel = string.IsNullOrWhiteSpace(spawn.Name) ? "" : $" \"{spawn.Name}\"";
    return $"[{teamLabel}] {spawn.Bombsite} | ID {spawn.Id}{nameLabel}";
  }

  private void CreateSmokeLabelForViewer(IPlayer viewer, SmokeScenario smoke, string labelText, List<IPlayer> allViewers)
  {
    try
    {
      var text = _core.EntitySystem.CreateEntityByDesignerName<CPointWorldText>("point_worldtext");
      if (text is null)
      {
        return;
      }

      text.DispatchSpawn();

      text.MessageText = labelText;
      text.Enabled = true;
      text.Color = new Color(255, 255, 255, 255);
      text.FontSize = 48f;
      text.Fullbright = true;
      text.WorldUnitsPerPx = 0.1f;
      text.JustifyHorizontal = PointWorldTextJustifyHorizontal_t.POINT_WORLD_TEXT_JUSTIFY_HORIZONTAL_CENTER;
      text.JustifyVertical = PointWorldTextJustifyVertical_t.POINT_WORLD_TEXT_JUSTIFY_VERTICAL_CENTER;

      var smokePos = smoke.Position;
      var pos = new Vector(smokePos.X, smokePos.Y, smokePos.Z + 50f);

      var viewerPos = viewer.PlayerPawn?.AbsOrigin;
      var yaw = 0f;
      if (viewerPos is not null)
      {
        var dx = viewerPos.Value.X - pos.X;
        var dy = viewerPos.Value.Y - pos.Y;
        yaw = MathF.Atan2(dy, dx) * (180f / MathF.PI) + 90f;
      }

      var angles = new QAngle(0f, yaw, 90f);
      text.Teleport(pos, angles, Vector.Zero);

      if (_textEntityIndicesByViewer.TryGetValue(viewer.Slot, out var list))
      {
        list.Add(text.Index);
      }

      _textPositions[text.Index] = pos;

      foreach (var other in allViewers)
      {
        if (other.Slot == viewer.Slot) continue;
        other.ShouldBlockTransmitEntity((int)text.Index, true);
      }
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Retakes: Failed to create smoke label for smoke id {SmokeId}", smoke.Id);
    }
  }

  private static string BuildSmokeLabel(SmokeScenario smoke)
  {
    var nameLabel = string.IsNullOrWhiteSpace(smoke.Name) ? "" : $" \"{smoke.Name}\"";
    return $"[SMOKE] {smoke.Bombsite} | ID {smoke.Id}{nameLabel}";
  }

  private void CreateBeam(Spawn spawn)
  {
    var start = spawn.Position;

    var color = spawn.Team == Team.CT
      ? new Color(0, 128, 255, 255)
      : (spawn.CanBePlanter ? new Color(255, 0, 0, 255) : new Color(255, 140, 0, 255));

    try
    {
      var beam = _core.EntitySystem.CreateEntityByDesignerName<CBeam>("beam");
      if (beam is null)
      {
        return;
      }

      beam.StartFrame = 0;
      beam.FrameRate = 0;
      beam.LifeState = 1;
      beam.Width = 5.0f;
      beam.EndWidth = 5.0f;
      beam.Amplitude = 0;
      beam.Speed = 50;
      beam.BeamFlags = 0;
      beam.BeamType = BeamType_t.BEAM_LASER;
      beam.FadeLength = 10.0f;
      beam.Render = color;
      beam.TurnedOff = false;

      beam.EndPos.X = start.X;
      beam.EndPos.Y = start.Y;
      beam.EndPos.Z = start.Z + 100.0f;

      beam.Teleport(start, new QAngle(0, 0, 0), Vector.Zero);
      beam.DispatchSpawn();

      beam.LifeStateUpdated();
      beam.StartFrameUpdated();
      beam.FrameRateUpdated();
      beam.WidthUpdated();
      beam.EndWidthUpdated();
      beam.AmplitudeUpdated();
      beam.SpeedUpdated();
      beam.BeamFlagsUpdated();
      beam.BeamTypeUpdated();
      beam.FadeLengthUpdated();
      beam.TurnedOffUpdated();
      beam.EndPosUpdated();
      beam.RenderUpdated();

      _beamEntityIndices.Add(beam.Index);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Retakes: Failed to create beam for spawn {Id}", spawn.Id);
    }
  }

  private void CreateSmokeBeam(SmokeScenario smoke)
  {
    var start = smoke.Position;
    var color = new Color(180, 0, 255, 255);

    try
    {
      var beam = _core.EntitySystem.CreateEntityByDesignerName<CBeam>("beam");
      if (beam is null)
      {
        return;
      }

      beam.StartFrame = 0;
      beam.FrameRate = 0;
      beam.LifeState = 1;
      beam.Width = 5.0f;
      beam.EndWidth = 5.0f;
      beam.Amplitude = 0;
      beam.Speed = 50;
      beam.BeamFlags = 0;
      beam.BeamType = BeamType_t.BEAM_LASER;
      beam.FadeLength = 10.0f;
      beam.Render = color;
      beam.TurnedOff = false;

      beam.EndPos.X = start.X;
      beam.EndPos.Y = start.Y;
      beam.EndPos.Z = start.Z + 100.0f;

      beam.Teleport(start, new QAngle(0, 0, 0), Vector.Zero);
      beam.DispatchSpawn();

      beam.LifeStateUpdated();
      beam.StartFrameUpdated();
      beam.FrameRateUpdated();
      beam.WidthUpdated();
      beam.EndWidthUpdated();
      beam.AmplitudeUpdated();
      beam.SpeedUpdated();
      beam.BeamFlagsUpdated();
      beam.BeamTypeUpdated();
      beam.FadeLengthUpdated();
      beam.TurnedOffUpdated();
      beam.EndPosUpdated();
      beam.RenderUpdated();

      _beamEntityIndices.Add(beam.Index);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Retakes: Failed to create beam for smoke scenario");
    }
  }
}
