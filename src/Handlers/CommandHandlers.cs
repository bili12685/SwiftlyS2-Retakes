using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using SwiftlyS2_Retakes.Configuration;
using SwiftlyS2_Retakes.Constants;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Menu;
using SwiftlyS2_Retakes.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace SwiftlyS2_Retakes.Handlers;

public sealed class CommandHandlers
{
  private ISwiftlyCore? _core;

  private readonly IMapConfigService _mapConfig;
  private readonly ISpawnManager _spawnManager;
  private readonly IPawnLifecycleService _pawnLifecycle;
  private readonly ISpawnVisualizationService _spawnViz;
  private readonly IRetakesStateService _state;
  private readonly IPlayerPreferencesService _prefs;
  private readonly IRetakesConfigService _config;
  private readonly IWeaponAliasConfigService _weaponAliasConfig;
  private readonly ISmokeScenarioService _smokeScenario;
  private readonly IAllocationService _allocation;
  private readonly IAfkManagerService _afkManager;
  private readonly WeaponCatalogHelper _weaponCatalog;
  private readonly IRetakesMenuService _menuService;
  private readonly IPerformanceMonitorService _perf;

  private readonly IMessageService _messages;
  private readonly List<Guid> _commandGuids = new();
  private readonly List<Guid> _aliasCommandGuids = new();

  public CommandHandlers(
    IMapConfigService mapConfig,
    ISpawnManager spawnManager,
    IPawnLifecycleService pawnLifecycle,
    ISpawnVisualizationService spawnViz,
    IRetakesStateService state,
    IPlayerPreferencesService prefs,
    IRetakesConfigService config,
    IWeaponAliasConfigService weaponAliasConfig,
    ISmokeScenarioService smokeScenario,
    IAllocationService allocation,
    IMessageService messages,
    IAfkManagerService afkManager,
    WeaponCatalogHelper weaponCatalog,
    IRetakesMenuService menuService,
    IPerformanceMonitorService perf
  )
  {
    _mapConfig = mapConfig;
    _spawnManager = spawnManager;
    _pawnLifecycle = pawnLifecycle;
    _spawnViz = spawnViz;
    _state = state;
    _prefs = prefs;
    _config = config;
    _weaponAliasConfig = weaponAliasConfig;
    _smokeScenario = smokeScenario;
    _allocation = allocation;
    _messages = messages;
    _afkManager = afkManager;
    _weaponCatalog = weaponCatalog;
    _menuService = menuService;
    _perf = perf;
  }

  public void Register(ISwiftlyCore core)
  {
    _core = core;

    // Team switching is controlled via EventPlayerTeam hook in PlayerEventHandlers.cs
    // Do NOT register jointeam/spectate commands as it blocks the native command execution

    _commandGuids.Add(core.Command.RegisterCommand("forcesite", ForceSite, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("forcestop", ForceStop, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("forcesmokes", ForceSmokes, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("stopsmokes", StopSmokes, registerRaw: true, permission: RetakesPermissions.Root));

    _commandGuids.Add(core.Command.RegisterCommand("editspawns", EditSpawns, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("addspawn", AddSpawn, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("remove", RemoveSpawn, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("gotospawn", GoToSpawn, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("namespawn", NameSpawn, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("addsmoke", AddSmoke, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("removesmoke", RemoveSmoke, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("replysmoke", ReplySmoke, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("savespawns", SaveSpawns, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("stopediting", StopEditing, registerRaw: true, permission: RetakesPermissions.Root));

    _commandGuids.Add(core.Command.RegisterCommand("loadcfg", LoadCfg, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("listcfg", ListCfg, registerRaw: true, permission: RetakesPermissions.Root));

    _commandGuids.Add(core.Command.RegisterCommand("scramble", Scramble, registerRaw: true, permission: RetakesPermissions.Admin));

    _commandGuids.Add(core.Command.RegisterCommand("guns", Guns, registerRaw: true));
    _commandGuids.Add(core.Command.RegisterCommand("gun", SelectGun, registerRaw: true));
    _commandGuids.Add(core.Command.RegisterCommand("retake", Retake, registerRaw: true));
    _commandGuids.Add(core.Command.RegisterCommand("retakeadmin", RetakeAdmin, registerRaw: true));
    _commandGuids.Add(core.Command.RegisterCommand("radmin", RetakeAdmin, registerRaw: true));
    _commandGuids.Add(core.Command.RegisterCommand("spawns", Spawns, registerRaw: true));
    // NOTE: `!awp` is intentionally NOT registered here — it comes from the
    // alias loop below (guns.jsonc maps `weapon_awp` → ["awp", "sniper"]).
    // Registering it in both places caused SwiftlyS2 to fire both handlers on
    // one chat command, toggling the AWP preference twice (net zero, but the
    // user saw "enabled" then "disabled" flicker). Same pattern as !scout /
    // !ssg / !ssg08 / !sniper — they only exist in the alias loop.
    _commandGuids.Add(core.Command.RegisterCommand("reloadcfg", ReloadCfg, registerRaw: true, permission: RetakesPermissions.Root));
    _commandGuids.Add(core.Command.RegisterCommand("perfdebug", PerfDebug, registerRaw: true, permission: RetakesPermissions.Root));

    _commandGuids.Add(core.Command.RegisterCommand("debugqueues", DebugQueues, registerRaw: true));

    _menuService.SetReloadConfigHandler(ReloadCfgFromMenu);

    RegisterAliasCommands(core);
  }

  private void RegisterAliasCommands(ISwiftlyCore core)
  {
    foreach (var alias in _weaponAliasConfig.AllAliases)
    {
      var resolvedWeapon = _weaponCatalog.ResolveWeaponName(alias);
      _aliasCommandGuids.Add(core.Command.RegisterCommand(alias, ctx => SelectGunByResolvedWeapon(ctx, resolvedWeapon), registerRaw: true));
    }
  }

  private void UnregisterAliasCommands(ISwiftlyCore core)
  {
    foreach (var id in _aliasCommandGuids)
      core.Command.UnregisterCommand(id);
    _aliasCommandGuids.Clear();
  }

  public void Unregister(ISwiftlyCore core)
  {
    _spawnViz.HideSpawns();

    UnregisterAliasCommands(core);

    foreach (var id in _commandGuids)
    {
      core.Command.UnregisterCommand(id);
    }

    _commandGuids.Clear();
    _core = null;
  }

  private string Tr(ICommandContext context, string key, params object[] args)
  {
    var core = _core;
    if (core is null) return key;

    IPlayer? player = null;
    if (context.IsSentByPlayer && context.Sender is not null)
    {
      player = context.Sender;
    }
    else
    {
      player = core.PlayerManager.GetAllPlayers().FirstOrDefault(p => p is not null && p.IsValid);
    }

    if (player is null) return key;

    var loc = core.Translation.GetPlayerLocalizer(player);
    var result = args.Length == 0 ? loc[key] : loc[key, args];
    return result.Colored();
  }

  private void ForceSite(ICommandContext context)
  {
    if (context.Args.Length < 1)
    {
      context.Reply(Tr(context, "command.forcesite.usage"));
      return;
    }

    var arg = context.Args[0].Trim();
    if (arg.Equals("A", StringComparison.OrdinalIgnoreCase))
    {
      _state.ForceBombsite(Bombsite.A);
      context.Reply(Tr(context, "command.forcesite.forced_a"));
      return;
    }

    if (arg.Equals("B", StringComparison.OrdinalIgnoreCase))
    {
      _state.ForceBombsite(Bombsite.B);
      context.Reply(Tr(context, "command.forcesite.forced_b"));
      return;
    }

    context.Reply(Tr(context, "command.forcesite.usage"));
  }

  private void ForceStop(ICommandContext context)
  {
    _state.ClearForcedBombsite();
    context.Reply(Tr(context, "command.forcestop.cleared"));
  }

  private void ForceSmokes(ICommandContext context)
  {
    _state.ForceSmokes();
    context.Reply(Tr(context, "command.forcesmokes.enabled"));
  }

  private void StopSmokes(ICommandContext context)
  {
    _state.ClearForcedSmokes();
    context.Reply(Tr(context, "command.forcesmokes.disabled"));
  }

  private void EditSpawns(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    Bombsite bombsite;
    if (context.Args.Length == 0)
    {
      bombsite = Bombsite.Both;
    }
    else
    {
      var arg = context.Args[0].Trim();
      if (arg.Equals("A", StringComparison.OrdinalIgnoreCase)) bombsite = Bombsite.A;
      else if (arg.Equals("B", StringComparison.OrdinalIgnoreCase)) bombsite = Bombsite.B;
      else if (arg.Equals("Both", StringComparison.OrdinalIgnoreCase)) bombsite = Bombsite.Both;
      else
      {
        context.Reply(Tr(context, "command.editspawns.usage"));
        return;
      }
    }

    _state.SetShowingSpawnsForBombsite(bombsite);

    core.Engine.ExecuteCommand("mp_warmup_pausetimer 1");
    core.Engine.ExecuteCommand("mp_warmuptime 999999");
    core.Engine.ExecuteCommand("mp_warmup_start");

    core.Scheduler.DelayBySeconds(1.0f, () =>
    {
      if (_state.ShowingSpawnsForBombsite is null) return;
      _spawnViz.ShowSpawnsAndSmokes(_mapConfig.Spawns, _mapConfig.SmokeScenarios, bombsite);
    });

    context.Reply(Tr(context, "command.editspawns.start", bombsite));
    context.Reply(Tr(context, "command.editspawns.commands"));
  }

  private void StopEditing(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    void RunStopEditing()
    {
      _state.SetShowingSpawnsForBombsite(null);
      _spawnViz.HideSpawns();

      core.Engine.ExecuteCommand("mp_warmup_pausetimer 0");
      core.Engine.ExecuteCommand("mp_warmup_end");

      // Ensure config is re-applied after leaving edit mode (warmup end)
      core.Scheduler.DelayBySeconds(1.0f, () =>
      {
        _config.ApplyToConvars(false);
      });

      // Reload from disk so external edits (e.g. spawn names) apply immediately without server restart.
      if (_mapConfig.LoadedMapName is not null && _mapConfig.Load(_mapConfig.LoadedMapName))
      {
        _spawnManager.SetSpawns(_mapConfig.Spawns);
      }
    }

    if (context.IsSentByPlayer && context.Sender is not null)
    {
      var caller = context.Sender;
      core.Scheduler.NextTick(() =>
      {
        RunStopEditing();
        if (!caller.IsValid) return;
        var loc = core.Translation.GetPlayerLocalizer(caller);
        _messages.Chat(caller, loc["command.stopediting.stopped"].Colored());
      });
      return;
    }

    RunStopEditing();
    context.Reply(Tr(context, "command.stopediting.stopped"));
  }

  private void AddSpawn(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply(Tr(context, "error.must_be_player"));
      return;
    }

    var bombsiteState = _state.ShowingSpawnsForBombsite;
    if (bombsiteState is null)
    {
      context.Reply(Tr(context, "error.must_be_in_spawn_edit_mode"));
      return;
    }

    if (context.Args.Length < 1)
    {
      context.Reply(Tr(context, "command.addspawn.usage"));
      return;
    }

    var teamArg = context.Args[0].Trim();
    Team team;
    if (teamArg.Equals("T", StringComparison.OrdinalIgnoreCase)) team = Team.T;
    else if (teamArg.Equals("CT", StringComparison.OrdinalIgnoreCase)) team = Team.CT;
    else
    {
      context.Reply(Tr(context, "command.addspawn.usage"));
      return;
    }

    // Parse optional args
    var canBePlanter = false;
    Bombsite? specifiedSite = null;

    for (var i = 1; i < context.Args.Length; i++)
    {
      var arg = context.Args[i].Trim();
      if (arg.Equals("planter", StringComparison.OrdinalIgnoreCase))
      {
        canBePlanter = true;
      }
      else if (arg.Equals("A", StringComparison.OrdinalIgnoreCase))
      {
        specifiedSite = Bombsite.A;
      }
      else if (arg.Equals("B", StringComparison.OrdinalIgnoreCase))
      {
        specifiedSite = Bombsite.B;
      }
    }

    Bombsite finalBombsite;
    if (bombsiteState.Value == Bombsite.Both)
    {
      if (specifiedSite is null)
      {
        context.Reply(Tr(context, "command.addspawn.both_mode_needs_site"));
        return;
      }
      finalBombsite = specifiedSite.Value;
    }
    else
    {
      finalBombsite = bombsiteState.Value;
      // If user specified a site that contradicts the current view, maybe warn? 
      // For now, let's just ignore it or assume they know what they are doing if it matches. 
      // If they are in A and type B, we could error, but let's stick to the view mode restriction for safety/simplicity 
      // or just allow the view mode to dictate.
      // Actually, if they are in A and type B, it might be confusing if it adds to A.
      // Let's enforce that if they specify a site, it must match the view (unless view is Both).
      if (specifiedSite is not null && specifiedSite.Value != finalBombsite)
      {
        context.Reply(Tr(context, "command.addspawn.site_mismatch", finalBombsite));
        return;
      }
    }

    if (canBePlanter && team != Team.T)
    {
      context.Reply(Tr(context, "command.addspawn.only_t_planter"));
      return;
    }

    var pawn = context.Sender.PlayerPawn;
    if (pawn is null)
    {
      context.Reply(Tr(context, "command.addspawn.must_have_pawn"));
      return;
    }

    var position = pawn.CBodyComponent?.SceneNode?.AbsOrigin;
    var angles = pawn.EyeAngles;
    if (position is null)
    {
      context.Reply(Tr(context, "command.addspawn.read_pos_failed"));
      return;
    }

    var newId = _mapConfig.AddSpawn(position.Value, angles, team, finalBombsite, canBePlanter);

    // Refresh visualization
    _spawnViz.HideSpawns();
    core.Scheduler.DelayBySeconds(0.5f, () =>
    {
      if (_state.ShowingSpawnsForBombsite is null) return;
      _spawnViz.ShowSpawnsAndSmokes(_mapConfig.Spawns, _mapConfig.SmokeScenarios, _state.ShowingSpawnsForBombsite.Value);
    });

    var planterText = canBePlanter ? " (planter)" : "";
    context.Reply(Tr(context, "command.addspawn.added", newId, team, finalBombsite, planterText));
    context.Reply(Tr(context, "spawns.save_hint"));
  }

  private void RemoveSpawn(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    var bombsite = _state.ShowingSpawnsForBombsite;
    if (bombsite is null)
    {
      context.Reply(Tr(context, "error.must_be_in_spawn_edit_mode"));
      return;
    }

    if (context.Args.Length < 1)
    {
      context.Reply(Tr(context, "command.remove.usage"));
      return;
    }

    if (!int.TryParse(context.Args[0], out var id))
    {
      context.Reply(Tr(context, "command.remove.usage"));
      return;
    }

    var spawn = _mapConfig.GetSpawnById(id);
    if (spawn is null)
    {
      context.Reply(Tr(context, "command.remove.spawn_not_found", id));
      return;
    }

    if (!_mapConfig.RemoveSpawn(id))
    {
      context.Reply(Tr(context, "command.remove.failed", id));
      return;
    }

    // Refresh visualization
    _spawnViz.HideSpawns();
    core.Scheduler.DelayBySeconds(0.5f, () =>
    {
      if (_state.ShowingSpawnsForBombsite is null) return;
      _spawnViz.ShowSpawnsAndSmokes(_mapConfig.Spawns, _mapConfig.SmokeScenarios, _state.ShowingSpawnsForBombsite.Value);
    });

    context.Reply(Tr(context, "command.remove.removed", id));
    context.Reply(Tr(context, "spawns.save_hint"));
  }

  private void NameSpawn(ICommandContext context)
  {
    var bombsite = _state.ShowingSpawnsForBombsite;
    if (bombsite is null)
    {
      context.Reply(Tr(context, "error.must_be_in_spawn_edit_mode"));
      return;
    }

    if (context.Args.Length < 2)
    {
      context.Reply(Tr(context, "command.namespawn.usage"));
      return;
    }

    if (!int.TryParse(context.Args[0], out var id))
    {
      context.Reply(Tr(context, "command.namespawn.usage"));
      return;
    }

    var name = string.Join(" ", context.Args.Skip(1));
    if (string.IsNullOrWhiteSpace(name))
    {
      context.Reply(Tr(context, "command.namespawn.usage"));
      return;
    }

    var spawn = _mapConfig.GetSpawnById(id);
    if (spawn is null)
    {
      context.Reply(Tr(context, "command.remove.spawn_not_found", id));
      return;
    }

    if (!_mapConfig.SetSpawnName(id, name))
    {
      context.Reply(Tr(context, "command.namespawn.failed_set", id));
      return;
    }

    context.Reply(Tr(context, "command.namespawn.named", id, name));
    context.Reply(Tr(context, "spawns.save_hint"));
  }

  private void SaveSpawns(ICommandContext context)
  {
    if (_mapConfig.LoadedMapName is null)
    {
      context.Reply(Tr(context, "command.savespawns.no_map_config"));
      return;
    }

    var core = _core;
    if (context.IsSentByPlayer && context.Sender is not null && core is not null)
    {
      var caller = context.Sender;
      var savedMapName = _mapConfig.LoadedMapName;
      var savedCount = _mapConfig.Spawns.Count;
      // Start SaveAsync on the game thread so the in-memory snapshot is taken thread-safely
      // before JSON serialization and atomic disk write run on the thread pool.
      var saveTask = _mapConfig.SaveAsync();
      _ = CompleteSaveSpawnsAsync(core, caller, savedCount, savedMapName, saveTask);
      return;
    }

    if (_mapConfig.Save())
    {
      _spawnManager.SetSpawns(_mapConfig.Spawns);
      context.Reply(Tr(context, "command.savespawns.saved", _mapConfig.Spawns.Count, _mapConfig.LoadedMapName));
    }
    else
    {
      context.Reply(Tr(context, "command.savespawns.failed"));
    }
  }

  private void AddSmoke(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply("Must be a player");
      return;
    }

    var bombsite = _state.ShowingSpawnsForBombsite;
    if (bombsite is null)
    {
      context.Reply("You must be in spawn edit mode. Use !editspawns first.");
      return;
    }

    if (context.Args.Length < 1)
    {
      context.Reply("Usage: !addsmoke <A|B> [name]");
      return;
    }

    var siteArg = context.Args[0];
    Bombsite targetSite;
    if (siteArg.Equals("A", StringComparison.OrdinalIgnoreCase)) targetSite = Bombsite.A;
    else if (siteArg.Equals("B", StringComparison.OrdinalIgnoreCase)) targetSite = Bombsite.B;
    else
    {
      context.Reply("Usage: !addsmoke <A|B> [name]");
      return;
    }

    var pawn = context.Sender.PlayerPawn;
    if (pawn is null)
    {
      context.Reply("Could not get player pawn");
      return;
    }

    var position = pawn.CBodyComponent?.SceneNode?.AbsOrigin;
    if (position is null)
    {
      context.Reply("Could not read position");
      return;
    }

    var name = context.Args.Length > 1 ? string.Join(" ", context.Args.Skip(1)) : null;
    var newSmokeId = _mapConfig.AddSmokeScenario(position.Value, targetSite, name);

    _spawnViz.HideSpawns();
    core.Scheduler.DelayBySeconds(0.5f, () =>
    {
      if (_state.ShowingSpawnsForBombsite is null) return;
      _spawnViz.ShowSpawnsAndSmokes(_mapConfig.Spawns, _mapConfig.SmokeScenarios, _state.ShowingSpawnsForBombsite.Value);
    });

    var nameText = string.IsNullOrWhiteSpace(name) ? "" : $" ({name})";
    context.Reply($"Added smoke scenario ID {newSmokeId} for bombsite {targetSite}{nameText}");
    context.Reply("Remember to use !savespawns to save your changes!");
  }

  private void RemoveSmoke(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    var bombsite = _state.ShowingSpawnsForBombsite;
    if (bombsite is null)
    {
      context.Reply("You must be in spawn edit mode. Use !editspawns first.");
      return;
    }

    if (context.Args.Length < 1)
    {
      context.Reply("Usage: !removesmoke <id>");
      return;
    }

    if (!int.TryParse(context.Args[0], out var smokeId))
    {
      context.Reply("Usage: !removesmoke <id>");
      return;
    }

    if (!_mapConfig.RemoveSmokeScenario(smokeId))
    {
      context.Reply($"Failed to remove smoke scenario with ID {smokeId}");
      return;
    }

    _spawnViz.HideSpawns();
    core.Scheduler.DelayBySeconds(0.5f, () =>
    {
      if (_state.ShowingSpawnsForBombsite is null) return;
      _spawnViz.ShowSpawnsAndSmokes(_mapConfig.Spawns, _mapConfig.SmokeScenarios, _state.ShowingSpawnsForBombsite.Value);
    });

    context.Reply($"Removed smoke scenario with ID {smokeId}");
    context.Reply("Remember to use !savespawns to save your changes!");
  }

  private void ReplySmoke(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply(Tr(context, "error.must_be_player"));
      return;
    }

    var bombsite = _state.ShowingSpawnsForBombsite;
    if (bombsite is null)
    {
      context.Reply(Tr(context, "error.must_be_in_spawn_edit_mode"));
      return;
    }

    if (context.Args.Length < 1)
    {
      context.Reply(Tr(context, "command.replysmoke.usage"));
      return;
    }

    if (!int.TryParse(context.Args[0], out var smokeId))
    {
      context.Reply(Tr(context, "command.replysmoke.usage"));
      return;
    }

    var scenario = _smokeScenario.SpawnSmokeById(smokeId);
    if (scenario is null)
    {
      context.Reply(Tr(context, "command.replysmoke.not_found", smokeId));
      return;
    }

    var nameSuffix = string.IsNullOrWhiteSpace(scenario.Name) ? string.Empty : $" ({scenario.Name.Trim()})";
    context.Reply(Tr(context, "command.replysmoke.spawned", scenario.Id, scenario.Bombsite, nameSuffix));
  }

  private void GoToSpawn(ICommandContext context)
  {
    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply(Tr(context, "error.must_be_player"));
      return;
    }

    if (context.Args.Length < 1)
    {
      context.Reply(Tr(context, "command.gotospawn.usage"));
      return;
    }

    if (!int.TryParse(context.Args[0], out var id))
    {
      context.Reply(Tr(context, "command.gotospawn.usage"));
      return;
    }

    var spawn = _mapConfig.Spawns.FirstOrDefault(s => s.Id == id);
    if (spawn is null)
    {
      context.Reply(Tr(context, "command.gotospawn.not_found", id));
      return;
    }

    _pawnLifecycle.WhenPawnReady(context.Sender, p => p.Teleport(spawn.Position, spawn.Angle, Vector.Zero));
    context.Reply(Tr(context, "command.gotospawn.teleporting", id));
  }

  private void LoadCfg(ICommandContext context)
  {
    if (context.Args.Length < 1)
    {
      context.Reply(Tr(context, "command.loadcfg.usage"));
      return;
    }

    var mapName = context.Args[0].Trim();
    if (string.IsNullOrWhiteSpace(mapName))
    {
      context.Reply(Tr(context, "command.loadcfg.usage"));
      return;
    }

    var core = _core;
    if (context.IsSentByPlayer && context.Sender is not null && core is not null)
    {
      var caller = context.Sender;
      var loadTask = _mapConfig.LoadAsync(mapName);
      _ = CompleteLoadCfgAsync(core, caller, mapName, loadTask);
      return;
    }

    var ok = _mapConfig.Load(mapName);
    if (!ok)
    {
      context.Reply(Tr(context, "command.loadcfg.failed", mapName));
      return;
    }

    _spawnManager.SetSpawns(_mapConfig.Spawns);
    context.Reply(Tr(context, "command.loadcfg.loaded", mapName, _mapConfig.Spawns.Count));
  }

  private void ListCfg(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    var mapsDir = Path.Combine(core.PluginPath, "resources", "maps");

    if (context.IsSentByPlayer && context.Sender is not null)
    {
      var caller = context.Sender;
      _ = Task.Run(() =>
      {
        string resultKey;
        string? listArg = null;
        try
        {
          if (!Directory.Exists(mapsDir))
          {
            resultKey = "command.listcfg.maps_dir_not_found";
          }
          else
          {
            var files = Directory.GetFiles(mapsDir, "*.json", SearchOption.TopDirectoryOnly)
              .Select(Path.GetFileNameWithoutExtension)
              .Where(x => !string.IsNullOrWhiteSpace(x))
              .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
              .ToList();

            if (files.Count == 0)
            {
              resultKey = "command.listcfg.none_found";
            }
            else
            {
              resultKey = "command.listcfg.list";
              listArg = string.Join(", ", files);
            }
          }
        }
        catch
        {
          resultKey = "command.listcfg.failed";
        }

        core.Scheduler.NextTick(() =>
        {
          if (!caller.IsValid) return;
          var loc = core.Translation.GetPlayerLocalizer(caller);
          var msg = listArg is null ? loc[resultKey] : loc[resultKey, listArg];
          _messages.Chat(caller, msg.Colored());
        });
      });
      return;
    }

    try
    {
      if (!Directory.Exists(mapsDir))
      {
        context.Reply(Tr(context, "command.listcfg.maps_dir_not_found"));
        return;
      }

      var files = Directory.GetFiles(mapsDir, "*.json", SearchOption.TopDirectoryOnly)
        .Select(Path.GetFileNameWithoutExtension)
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
        .ToList();

      if (files.Count == 0)
      {
        context.Reply(Tr(context, "command.listcfg.none_found"));
        return;
      }

      context.Reply(Tr(context, "command.listcfg.list", string.Join(", ", files)));
    }
    catch
    {
      context.Reply(Tr(context, "command.listcfg.failed"));
    }
  }

  private void Scramble(ICommandContext context)
  {
    _state.ScrambleNextRound = true;
    context.Reply(Tr(context, "command.scramble.next_round"));
  }

  private void Guns(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply(Tr(context, "error.must_be_player"));
      return;
    }

    _menuService.OpenGunsMenu(context.Sender);
  }

  private void Retake(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply(Tr(context, "error.must_be_player"));
      return;
    }

    _menuService.OpenRetakeMenu(context.Sender);
  }

  private void RetakeAdmin(ICommandContext context)
  {
    var core = _core;
    if (core is null)
    {
      context.Reply(Tr(context, "error.plugin_not_ready"));
      return;
    }

    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply(Tr(context, "error.must_be_player"));
      return;
    }

    _menuService.OpenAdminMenu(context.Sender);
  }

  private void Spawns(ICommandContext context)
  {
    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply(Tr(context, "error.must_be_player"));
      return;
    }

    if (!_config.Config.Preferences.SpawnMenuEnabled)
    {
      context.Reply(Tr(context, "command.spawns.feature_disabled"));
      return;
    }

    var enabled = _prefs.ToggleSpawnMenu(context.Sender.SteamID);
    context.Reply(enabled ? Tr(context, "command.spawns.enabled") : Tr(context, "command.spawns.disabled"));
  }

  private void SelectGunByResolvedWeapon(ICommandContext context, string weaponName)
  {
    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply(Tr(context, "error.must_be_player"));
      return;
    }

    // Preference-toggle aliases (!awp / !sniper / !scout / !ssg / !ssg08) always
    // set the persistent preference, regardless of whether a round is in progress
    // and regardless of whether the weapon is in the current round's allowed
    // primaries list. Handle them BEFORE the roundType check so the toggle also
    // works between rounds (matching the dedicated Awp handler).
    if (TryHandlePreferenceAlias(context, weaponName)) return;

    var roundType = _allocation.CurrentRoundType;
    if (roundType is null)
    {
      context.Reply(Tr(context, "command.gun.no_round"));
      return;
    }

    HandleGunSelection(context, roundType.Value, weaponName);
  }

  private void SelectGun(ICommandContext context)
  {
    if (!context.IsSentByPlayer || context.Sender is null)
    {
      context.Reply(Tr(context, "error.must_be_player"));
      return;
    }

    if (context.Args.Length < 1)
    {
      context.Reply(Tr(context, "command.gun.usage"));
      return;
    }

    var input = context.Args[0].Trim();
    var weaponName = _weaponCatalog.ResolveWeaponName(input);

    // See note in SelectGunByResolvedWeapon: `!gun awp` / `!gun scout` etc. also route
    // to the preference toggle before any round-scoped allowed-primaries check.
    if (TryHandlePreferenceAlias(context, weaponName)) return;

    var roundType = _allocation.CurrentRoundType;
    if (roundType is null)
    {
      context.Reply(Tr(context, "command.gun.no_round"));
      return;
    }

    HandleGunSelection(context, roundType.Value, weaponName);
  }

  private bool TryHandlePreferenceAlias(ICommandContext context, string weaponName)
  {
    var player = context.Sender;
    if (player is null) return false;

    if (weaponName.Equals("weapon_awp", StringComparison.OrdinalIgnoreCase))
    {
      // Turning AWP off is always allowed. Turning it on when the server's access
      // gate excludes this player would otherwise be confirmed and then silently
      // ignored at allocation time, so say what is actually going on instead.
      if (!_prefs.WantsAwp(player.SteamID) && !_allocation.IsAuthorisedForAwp(player.SteamID))
      {
        context.Reply(Tr(context, "command.awp.no_access"));
        return true;
      }

      var enabled = _prefs.ToggleAwp(player.SteamID);
      context.Reply(enabled ? Tr(context, "command.awp.enabled") : Tr(context, "command.awp.disabled"));
      return true;
    }

    if (weaponName.Equals("weapon_ssg08", StringComparison.OrdinalIgnoreCase))
    {
      // Single logical "scout preference" — the two cookies gate FullBuy and
      // HalfBuy allocation independently, but from the chat-command surface we
      // treat them as one switch to mirror `!awp`. If either is on, turn both
      // off; otherwise turn both on. Precise per-round-type control is still
      // available in the `!retake` menu.
      var currentlyOn = _prefs.WantsSsg08(player.SteamID) || _prefs.WantsSsg08HalfBuy(player.SteamID);
      var target = !currentlyOn;
      if (_prefs.WantsSsg08(player.SteamID) != target) _prefs.ToggleSsg08(player.SteamID);
      if (_prefs.WantsSsg08HalfBuy(player.SteamID) != target) _prefs.ToggleSsg08HalfBuy(player.SteamID);
      context.Reply(target ? Tr(context, "command.ssg08.enabled") : Tr(context, "command.ssg08.disabled"));
      return true;
    }

    return false;
  }

  private void HandleGunSelection(ICommandContext context, RoundType roundType, string weaponName)
  {
    var player = context.Sender;
    if (player is null) return;

    // Defense-in-depth: weapon_awp / weapon_ssg08 are governed by dedicated
    // preference toggles (WantsAwp / WantsSsg08) and MUST NEVER fall through
    // to SetFullBuyPrimary / SetHalfBuyPrimary / ReplaceWeaponInSlot below.
    // Every current caller already gates via TryHandlePreferenceAlias, but
    // this guarantees the invariant even if a future entry point forgets to.
    if (TryHandlePreferenceAlias(context, weaponName)) return;

    var isCt = (Team)player.Controller.TeamNum == Team.CT;

    var isPistol = _weaponCatalog.TryGetCanonicalWeapon(roundType, isCt, isPrimary: false, weaponName, out var pistolCanonical);
    var primaryCanonical = string.Empty;
    var isPrimary = roundType == RoundType.Pistol
      ? isPistol
      : _weaponCatalog.TryGetCanonicalWeapon(roundType, isCt, isPrimary: true, weaponName, out primaryCanonical);

    string? canonicalName = null;
    if (isPrimary && !isPistol) canonicalName = primaryCanonical;
    else if (isPistol) canonicalName = pistolCanonical;

    var roundLabel = Tr(context, roundType switch
    {
      RoundType.Pistol => "round.type.pistol",
      RoundType.HalfBuy => "round.type.half_buy",
      _ => "round.type.full_buy"
    });

    if (canonicalName is null)
    {
      context.Reply(Tr(context, "command.gun.not_allowed", WeaponCatalogHelper.WeaponDisplayName(weaponName), roundLabel));
      return;
    }

    var displayName = WeaponCatalogHelper.WeaponDisplayName(canonicalName);
    var steamId = player.SteamID;

    switch (roundType)
    {
      case RoundType.Pistol:
        if (!isPistol)
        {
          context.Reply(Tr(context, "command.gun.not_allowed", displayName, roundLabel));
          return;
        }
        if (IsAlreadyPreferred(_prefs.GetPistolPrimary(steamId, isCt), canonicalName))
        {
          context.Reply(Tr(context, "command.gun.already_set", displayName));
          return;
        }
        _prefs.SetPistolPrimary(steamId, isCt, canonicalName);
        if (_allocation.InstantSwapEnabled)
          ScheduleWeaponSwap(player, canonicalName, isPistolSlot: true);
        context.Reply(Tr(context, "command.gun.set", displayName, roundLabel));
        break;

      case RoundType.HalfBuy:
      case RoundType.FullBuy:
        if (isPrimary && !isPistol)
        {
          var currentPrimary = roundType == RoundType.HalfBuy
            ? _prefs.GetHalfBuyPack(steamId, isCt).Primary
            : _prefs.GetFullBuyPack(steamId, isCt).Primary;
          if (IsAlreadyPreferred(currentPrimary, canonicalName))
          {
            context.Reply(Tr(context, "command.gun.already_set", displayName));
            return;
          }
          if (roundType == RoundType.HalfBuy)
            _prefs.SetHalfBuyPrimary(steamId, isCt, canonicalName);
          else
            _prefs.SetFullBuyPrimary(steamId, isCt, canonicalName);
          if (_allocation.InstantSwapEnabled)
            ScheduleWeaponSwap(player, canonicalName, isPistolSlot: false);
          context.Reply(Tr(context, "command.gun.set_primary", displayName, roundLabel));
        }
        else if (isPistol)
        {
          var currentSecondary = roundType == RoundType.HalfBuy
            ? _prefs.GetHalfBuyPack(steamId, isCt).Secondary
            : _prefs.GetFullBuyPack(steamId, isCt).Secondary;
          if (IsAlreadyPreferred(currentSecondary, canonicalName))
          {
            context.Reply(Tr(context, "command.gun.already_set", displayName));
            return;
          }
          if (roundType == RoundType.HalfBuy)
            _prefs.SetHalfBuySecondary(steamId, isCt, canonicalName);
          else
            _prefs.SetFullBuySecondary(steamId, isCt, canonicalName);
          if (_allocation.InstantSwapEnabled)
            ScheduleWeaponSwap(player, canonicalName, isPistolSlot: true);
          context.Reply(Tr(context, "command.gun.set_secondary", displayName, roundLabel));
        }
        else
        {
          context.Reply(Tr(context, "command.gun.not_allowed", displayName, roundLabel));
        }
        break;
    }
  }

  private void ScheduleWeaponSwap(IPlayer player, string canonicalWeapon, bool isPistolSlot)
  {
    var core = _core;
    if (core is null)
    {
      WeaponCatalogHelper.ReplaceWeaponInSlot(player, canonicalWeapon, isPistolSlot);
      return;
    }

    core.Scheduler.NextTick(() =>
    {
      if (!player.IsValid) return;
      WeaponCatalogHelper.ReplaceWeaponInSlot(player, canonicalWeapon, isPistolSlot);
    });
  }

  private static bool IsAlreadyPreferred(string? current, string desired)
  {
    return !string.IsNullOrWhiteSpace(current) && current.Equals(desired, StringComparison.OrdinalIgnoreCase);
  }

  private bool ExecuteReloadConfig()
  {
    var core = _core;
    try
    {
      _config.LoadOrCreate();
      _afkManager.RefreshRegistration();
      if (core is not null)
        UnregisterAliasCommands(core);
      _weaponAliasConfig.LoadOrCreate();
      if (core is not null)
        RegisterAliasCommands(core);
      _config.ApplyToConvars(restartGame: true);
      return true;
    }
    catch
    {
      return false;
    }
  }

  private void ReloadCfgFromMenu(IPlayer caller)
  {
    var core = _core;
    if (core is null || caller is null || !caller.IsValid) return;
    var loc = core.Translation.GetPlayerLocalizer(caller);
    var ok = ExecuteReloadConfig();
    _messages.Chat(caller, (ok ? loc["command.reloadcfg.success"] : loc["command.reloadcfg.failed"]).Colored());
  }

  private void ReloadCfg(ICommandContext context)
  {
    var core = _core;
    if (context.IsSentByPlayer && context.Sender is not null && core is not null)
    {
      var caller = context.Sender;
      core.Scheduler.NextTick(() => ReloadCfgFromMenu(caller));
      return;
    }

    var ok = ExecuteReloadConfig();
    context.Reply(Tr(context, ok ? "command.reloadcfg.success" : "command.reloadcfg.failed"));
  }

  private async Task CompleteSaveSpawnsAsync(ISwiftlyCore core, IPlayer caller, int savedCount, string savedMapName, Task<bool> saveTask)
  {
    var ok = await saveTask.ConfigureAwait(false);
    core.Scheduler.NextTick(() =>
    {
      if (ok)
      {
        _spawnManager.SetSpawns(_mapConfig.Spawns);
      }

      if (!caller.IsValid) return;
      var loc = core.Translation.GetPlayerLocalizer(caller);
      if (ok)
      {
        _messages.Chat(caller, loc["command.savespawns.saved", savedCount, savedMapName].Colored());
      }
      else
      {
        _messages.Chat(caller, loc["command.savespawns.failed"].Colored());
      }
    });
  }

  private async Task CompleteLoadCfgAsync(ISwiftlyCore core, IPlayer caller, string mapName, Task<bool> loadTask)
  {
    var ok = await loadTask.ConfigureAwait(false);
    core.Scheduler.NextTick(() =>
    {
      if (ok)
      {
        _spawnManager.SetSpawns(_mapConfig.Spawns);
      }

      if (!caller.IsValid) return;
      var loc = core.Translation.GetPlayerLocalizer(caller);
      if (!ok)
      {
        _messages.Chat(caller, loc["command.loadcfg.failed", mapName].Colored());
        return;
      }

      _messages.Chat(caller, loc["command.loadcfg.loaded", mapName, _mapConfig.Spawns.Count].Colored());
    });
  }

  private void PerfDebug(ICommandContext context)
  {
    var enabled = _perf.Toggle();
    context.Reply(enabled
      ? $"[Retakes Perf] Performance debugger ENABLED -> {_perf.LogFilePath}"
      : $"[Retakes Perf] Performance debugger DISABLED. Log saved at {_perf.LogFilePath}");
  }

  private void DebugQueues(ICommandContext context)
  {
    context.Reply(_pawnLifecycle.DebugSummary());
  }
}
