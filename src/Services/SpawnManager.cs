using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2.Shared.Menu;
using SwiftlyS2.Shared.Menu.Components;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Models;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Menu;
using SwiftlyS2_Retakes.Utils;

namespace SwiftlyS2_Retakes.Services;

public sealed class SpawnManager : ISpawnManager
{
  private readonly ISwiftlyCore _core;
  private readonly IPawnLifecycleService _pawnLifecycle;
  private readonly Random _random;
  private readonly IPlayerPreferencesService _prefs;

  private readonly Dictionary<Bombsite, Dictionary<Team, List<Spawn>>> _spawns = new();

  private readonly Dictionary<ulong, Spawn> _lastAssignments = new();
  private readonly Dictionary<int, Spawn> _pendingTeleportBySlot = new();
  private ulong? _assignedPlanterSteamId;
  private Spawn? _assignedPlanterSpawn;

  private readonly Dictionary<ulong, IMenu> _openSpawnMenuBySteamId = new();
  private readonly List<(ulong SteamId, IMenu Menu)> _closeMenuScratch = new();
  private IConVar<bool>? _autoPlantConVar;

  public SpawnManager(ISwiftlyCore core, IPawnLifecycleService pawnLifecycle, Random random, IPlayerPreferencesService prefs)
  {
    _core = core;
    _pawnLifecycle = pawnLifecycle;
    _random = random;
    _prefs = prefs;

    _spawns[Bombsite.A] = new Dictionary<Team, List<Spawn>>
    {
      [Team.T] = new List<Spawn>(),
      [Team.CT] = new List<Spawn>()
    };

    _spawns[Bombsite.B] = new Dictionary<Team, List<Spawn>>
    {
      [Team.T] = new List<Spawn>(),
      [Team.CT] = new List<Spawn>()
    };
  }

  public void SetSpawns(IEnumerable<Spawn> spawns)
  {
    _spawns[Bombsite.A][Team.T].Clear();
    _spawns[Bombsite.A][Team.CT].Clear();
    _spawns[Bombsite.B][Team.T].Clear();
    _spawns[Bombsite.B][Team.CT].Clear();
    _pendingTeleportBySlot.Clear();
    _lastAssignments.Clear();
    _assignedPlanterSteamId = null;
    _assignedPlanterSpawn = null;

    var seen = new HashSet<string>(StringComparer.Ordinal);
    var removedDuplicates = 0;
    var removedInvalid = 0;

    foreach (var spawn in spawns)
    {
      if (spawn.Team != Team.T && spawn.Team != Team.CT)
      {
        continue;
      }

      if (!_spawns.TryGetValue(spawn.Bombsite, out var teamMap))
      {
        continue;
      }

      Vector pos;
      QAngle ang;
      try
      {
        pos = ParseUtil.ParseVector(spawn.Vector);
        ang = ParseUtil.ParseQAngle(spawn.QAngle);
      }
      catch
      {
        removedInvalid++;
        continue;
      }

      static float R(float v) => MathF.Round(v, 2);
      var key = $"{spawn.Bombsite}|{spawn.Team}|{R(pos.X)}|{R(pos.Y)}|{R(pos.Z)}";
      if (!seen.Add(key))
      {
        removedDuplicates++;
        continue;
      }

      teamMap[spawn.Team].Add(spawn);
    }

    foreach (var teamMap in _spawns.Values)
    {
      foreach (var list in teamMap.Values)
      {
        list.Sort((a, b) => a.Id.CompareTo(b.Id));
      }
    }

    if (removedDuplicates > 0)
    {
      _core.Logger.LogWarning("Retakes: removed {Count} duplicate spawns from map config (same team/bombsite/position)", removedDuplicates);
    }

    if (removedInvalid > 0)
    {
      _core.Logger.LogWarning("Retakes: removed {Count} invalid spawns from map config (bad Vector/QAngle format)", removedInvalid);
    }
  }

  public bool HandleRoundSpawns(Bombsite bombsite)
  {
    _lastAssignments.Clear();
    _pendingTeleportBySlot.Clear();
    _assignedPlanterSteamId = null;
    _assignedPlanterSpawn = null;

    var tPlayers = new List<IPlayer>();
    var ctPlayers = new List<IPlayer>();

    foreach (var p in _core.PlayerManager.GetAllPlayers())
    {
      if (p is null || !p.IsValid) continue;
      var team = (Team)p.Controller.TeamNum;
      if (team == Team.T) tPlayers.Add(p);
      else if (team == Team.CT) ctPlayers.Add(p);
    }

    var tSpawns = _spawns[bombsite][Team.T];
    var ctSpawns = _spawns[bombsite][Team.CT];

    if (tPlayers.Count == 0 && ctPlayers.Count == 0)
    {
      return true;
    }

    _autoPlantConVar ??= _core.ConVar.Find<bool>("retakes_auto_plant");
    var autoPlantEnabled = _autoPlantConVar?.Value ?? false;

    List<Spawn> tSpawnPool;
    List<Spawn>? planterSpawns = null;
    if (autoPlantEnabled)
    {
      tSpawnPool = new List<Spawn>(tSpawns.Count);
      planterSpawns = new List<Spawn>();
      foreach (var s in tSpawns)
      {
        if (s.CanBePlanter) planterSpawns.Add(s);
        else tSpawnPool.Add(s);
      }

      if (tSpawnPool.Count < tPlayers.Count && planterSpawns.Count > 0)
      {
        tSpawnPool.AddRange(planterSpawns);
      }
    }
    else
    {
      tSpawnPool = new List<Spawn>(tSpawns);
    }

    if (tSpawnPool.Count < tPlayers.Count || ctSpawns.Count < ctPlayers.Count)
    {
      _core.Logger.LogWarning(
        "Retakes: Not enough spawns for {Bombsite}. T: {TPlayers}/{TSpawns}, CT: {CTPlayers}/{CTSpawns}",
        bombsite,
        tPlayers.Count,
        tSpawnPool.Count,
        ctPlayers.Count,
        ctSpawns.Count
      );
      return false;
    }

    var ctSpawnPool = new List<Spawn>(ctSpawns);

    Shuffle(tPlayers);
    Shuffle(ctPlayers);
    Shuffle(tSpawnPool);
    Shuffle(ctSpawnPool);

    ApplyPreferredSpawns(bombsite, isCt: false, tPlayers, tSpawnPool, autoPlantEnabled);

    if (autoPlantEnabled && tPlayers.Count > 0)
    {
      if (planterSpawns is not null && planterSpawns.Count > 0)
      {
        _assignedPlanterSteamId = tPlayers[0].SteamID;
        _assignedPlanterSpawn = planterSpawns[_random.Next(planterSpawns.Count)];
      }
    }
    else if (!autoPlantEnabled && tPlayers.Count > 0 && tSpawnPool.Count > 0)
    {
      var planterIndex = tSpawnPool.FindIndex(s => s.CanBePlanter);
      if (planterIndex >= 0)
      {
        (tSpawnPool[0], tSpawnPool[planterIndex]) = (tSpawnPool[planterIndex], tSpawnPool[0]);
        _assignedPlanterSteamId = tPlayers[0].SteamID;
        _assignedPlanterSpawn = tSpawnPool[0];
      }
    }

    for (var i = 0; i < tPlayers.Count; i++)
    {
      var player = tPlayers[i];
      var spawn = tSpawnPool[i];

      _lastAssignments[player.SteamID] = spawn;
      if (!autoPlantEnabled && _assignedPlanterSteamId is null && spawn.CanBePlanter)
      {
        _assignedPlanterSteamId = player.SteamID;
        _assignedPlanterSpawn = spawn;
      }

      _pendingTeleportBySlot[player.Slot] = spawn;
    }

    var ctSpawnIndex = 0;
    for (var i = 0; i < ctPlayers.Count; i++)
    {
      var player = ctPlayers[i];

      if (!_prefs.WantsSpawnMenu(player.SteamID))
      {
        // If the player disabled the spawn menu, auto-assign a spawn.
        if (ctSpawnIndex < ctSpawnPool.Count)
        {
          var spawn = ctSpawnPool[ctSpawnIndex++];
          _lastAssignments[player.SteamID] = spawn;
          _pendingTeleportBySlot[player.Slot] = spawn;
        }
      }
      else
      {
        // Spawns are selected interactively each round (menu opened at round start).
        // Do not auto-teleport here.
        _lastAssignments.Remove(player.SteamID);
        _pendingTeleportBySlot.Remove(player.Slot);
      }
    }

    return true;
  }

  public void CloseSpawnMenus()
  {
    if (_openSpawnMenuBySteamId.Count == 0) return;

    _closeMenuScratch.Clear();
    foreach (var kvp in _openSpawnMenuBySteamId)
    {
      _closeMenuScratch.Add((kvp.Key, kvp.Value));
    }
    _openSpawnMenuBySteamId.Clear();

    foreach (var (steamId, menu) in _closeMenuScratch)
    {
      var player = _core.PlayerManager.GetPlayerFromSteamId(steamId);
      if (player is null || !player.IsValid) continue;

      try
      {
        menu.Close(player);
      }
      catch
      {
      }
    }
    _closeMenuScratch.Clear();
  }

  public void OpenCtSpawnSelectionMenu(Bombsite bombsite)
  {
    CloseSpawnMenus();

    var spawns = _spawns[bombsite][Team.CT];
    if (spawns.Count == 0)
    {
      return;
    }

    foreach (var player in _core.PlayerManager.GetAllPlayers())
    {
      if (player is null || !player.IsValid) continue;
      if ((Team)player.Controller.TeamNum != Team.CT) continue;
      if (!PlayerUtil.IsHuman(player)) continue;
      if (!_prefs.WantsSpawnMenu(player.SteamID)) continue;

      var targetPlayer = player;
      _pawnLifecycle.WhenPawnReady(targetPlayer, _ =>
      {
        var menu = BuildCtSpawnMenu(targetPlayer, bombsite, spawns);
        menu.Closed += session =>
        {
          var p = session.Player;
          if (p is null || !p.IsValid) return;
          if (_openSpawnMenuBySteamId.TryGetValue(p.SteamID, out var tracked) && ReferenceEquals(tracked, menu))
          {
            _openSpawnMenuBySteamId.Remove(p.SteamID);
          }
        };

        _openSpawnMenuBySteamId[targetPlayer.SteamID] = menu;
        menu.Open(targetPlayer);
      });
    }
  }

  private IMenu BuildCtSpawnMenu(IPlayer player, Bombsite bombsite, List<Spawn> spawns)
  {
    var loc = _core.Translation.GetPlayerLocalizer(player);
    var builder = _core.Menu.CreateMenu("retakes.spawns")
      .WithTitle(loc["menu.ct_spawns.title", bombsite])
      .AddHeader(RetakesMenuTheme.SectionHeader(loc["menu.ct_spawns.header"], RetakesMenuTheme.CtColor))
      .AddHeader(RetakesMenuTheme.Divider(RetakesMenuTheme.CtColor));

    foreach (var s in spawns)
    {
      var label = string.IsNullOrWhiteSpace(s.Name) ? $"#{s.Id}" : $"#{s.Id} - {s.Name}";
      builder.Add(RetakesMenuTheme.Button(
        label,
        ctx =>
        {
          var pawn = ctx.Player.Pawn;
          if (pawn is not null && pawn.IsValid)
          {
            pawn.Teleport(s.Position, s.Angle, Vector.Zero);
          }
          else
          {
            _pawnLifecycle.WhenPawnReady(ctx.Player, p => p.Teleport(s.Position, s.Angle, Vector.Zero));
          }
          return ValueTask.CompletedTask;
        },
        closeOnSelect: false,
        focusColor: RetakesMenuTheme.CtColor));
    }

    return builder.Build();
  }

  private void ApplyPreferredSpawns(Bombsite bombsite, bool isCt, List<IPlayer> players, List<Spawn> spawnPool, bool autoPlantEnabled)
  {
    if (players.Count == 0 || spawnPool.Count == 0) return;

    for (var i = players.Count - 1; i >= 0; i--)
    {
      var player = players[i];
      var preferredId = _prefs.GetPreferredSpawn(player.SteamID, isCt, bombsite);
      if (!preferredId.HasValue) continue;

      var idx = spawnPool.FindIndex(s => s.Id == preferredId.Value);
      if (idx < 0) continue;

      var spawn = spawnPool[idx];
      spawnPool.RemoveAt(idx);
      players.RemoveAt(i);

      _lastAssignments[player.SteamID] = spawn;
      if (!autoPlantEnabled && _assignedPlanterSteamId is null && !isCt && spawn.CanBePlanter)
      {
        _assignedPlanterSteamId = player.SteamID;
        _assignedPlanterSpawn = spawn;
      }

      _pendingTeleportBySlot[player.Slot] = spawn;
    }
  }

  public bool TryGetAssignedPlanter(out ulong steamId, out Spawn spawn)
  {
    if (_assignedPlanterSteamId is not null && _assignedPlanterSpawn is not null)
    {
      steamId = _assignedPlanterSteamId.Value;
      spawn = _assignedPlanterSpawn;
      return true;
    }

    steamId = 0;
    spawn = null!;
    return false;
  }

  public bool TryConsumeSpawnFor(int slot, out Spawn spawn)
  {
    if (_pendingTeleportBySlot.TryGetValue(slot, out var s))
    {
      _pendingTeleportBySlot.Remove(slot);
      spawn = s;
      return true;
    }

    spawn = null!;
    return false;
  }

  private void Shuffle<T>(IList<T> list)
  {
    for (var i = list.Count - 1; i > 0; i--)
    {
      var j = _random.Next(i + 1);
      (list[i], list[j]) = (list[j], list[i]);
    }
  }
}
