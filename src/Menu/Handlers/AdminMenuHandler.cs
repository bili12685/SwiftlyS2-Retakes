// Copyright (c) 2026 bili12685
// SPDX-License-Identifier: LicenseRef-MITNC-1.0

using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Menu;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Constants;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Models;

namespace SwiftlyS2_Retakes.Menu.Handlers;

/// <summary>
/// Modular admin panel modeled after T3-Admin's handler architecture, built on SwiftlyS2 1.5.8 Core.Menu.
/// </summary>
public sealed class AdminMenuHandler
{
  private readonly ISwiftlyCore _core;
  private readonly IRetakesStateService _state;
  private readonly IRetakesConfigService _config;
  private readonly IMapConfigService _mapConfig;
  private readonly ISpawnManager _spawnManager;
  private readonly ISpawnVisualizationService _spawnViz;
  private readonly IMessageService _messages;

  private Action<IPlayer>? _reloadConfigHandler;

  public AdminMenuHandler(
    ISwiftlyCore core,
    IRetakesStateService state,
    IRetakesConfigService config,
    IMapConfigService mapConfig,
    ISpawnManager spawnManager,
    ISpawnVisualizationService spawnViz,
    IMessageService messages)
  {
    _core = core;
    _state = state;
    _config = config;
    _mapConfig = mapConfig;
    _spawnManager = spawnManager;
    _spawnViz = spawnViz;
    _messages = messages;
  }

  public void SetReloadConfigHandler(Action<IPlayer> handler)
  {
    _reloadConfigHandler = handler;
  }

  public bool CanAccessAdminMenu(IPlayer player) =>
    RetakesMenuTheme.HasPermissionSafe(_core, player, RetakesPermissions.Admin) ||
    RetakesMenuTheme.HasPermissionSafe(_core, player, RetakesPermissions.Root);

  public IMenu BuildAdminMenu(IPlayer player, IMenu? parent = null)
  {
    var isAdmin = RetakesMenuTheme.HasPermissionSafe(_core, player, RetakesPermissions.Admin);
    var isRoot = RetakesMenuTheme.HasPermissionSafe(_core, player, RetakesPermissions.Root);
    var loc = _core.Translation.GetPlayerLocalizer(player);

    var builder = _core.Menu.CreateMenu("retakes.admin")
      .WithTitle(loc["menu.admin.title"])
      .AddHeader(RetakesMenuTheme.Divider(RetakesMenuTheme.AdminAccentColor));

    if (parent is not null)
    {
      builder.WithParent(parent);
    }

    if (isAdmin || isRoot)
    {
      var scrambleQueued = _state.ScrambleNextRound;
      builder.Add(RetakesMenuTheme.Button(
        scrambleQueued ? loc["menu.admin.scramble_queued"] : loc["menu.admin.scramble"],
        ctx =>
        {
          _state.ScrambleNextRound = true;
          var pLoc = _core.Translation.GetPlayerLocalizer(ctx.Player);
          _messages.Chat(ctx.Player, pLoc["command.scramble.next_round"].Colored());
          return ValueTask.CompletedTask;
        },
        closeOnSelect: true,
        focusColor: RetakesMenuTheme.AdminAccentColor,
        textColor: scrambleQueued ? RetakesMenuTheme.OnColor : null,
        comment: loc["menu.admin.scramble_comment"]));
    }

    if (isRoot)
    {
      var forcedLabel = _state.ForcedBombsite.HasValue
        ? loc["menu.admin.force_site_status_forced", _state.ForcedBombsite.Value]
        : loc["menu.admin.force_site_status_auto"];
      builder.Add(RetakesMenuTheme.Submenu(
        loc["menu.admin.force_site"],
        session => BuildForceBombsiteMenu(session.Player, session.Menu),
        comment: forcedLabel,
        focusColor: RetakesMenuTheme.AdminAccentColor));

      builder.Add(RetakesMenuTheme.Toggle(
        loc["menu.admin.force_smokes"],
        _state.SmokesForced,
        ctx =>
        {
          var pLoc = _core.Translation.GetPlayerLocalizer(ctx.Player);
          if (ctx.NewValue)
          {
            _state.ForceSmokes();
            _messages.Chat(ctx.Player, pLoc["command.forcesmokes.enabled"].Colored());
          }
          else
          {
            _state.ClearForcedSmokes();
            _messages.Chat(ctx.Player, pLoc["command.forcesmokes.disabled"].Colored());
          }
        },
        comment: loc["menu.admin.force_smokes_comment"],
        onSymbol: loc["menu.common.on"],
        offSymbol: loc["menu.common.off"]));

      builder.Add(RetakesMenuTheme.Divider(RetakesMenuTheme.MutedColor));

      var editingStatus = _state.ShowingSpawnsForBombsite.HasValue
        ? loc["menu.admin.spawn_editor_active", _state.ShowingSpawnsForBombsite.Value]
        : loc["menu.admin.spawn_editor_inactive"];
      builder.Add(RetakesMenuTheme.Submenu(
        loc["menu.admin.spawn_editor"],
        session => BuildSpawnEditorMenu(session.Player, session.Menu),
        comment: editingStatus,
        focusColor: RetakesMenuTheme.AdminAccentColor));

      builder.Add(RetakesMenuTheme.Button(
        loc["menu.admin.reload_cfg"],
        ctx =>
        {
          _reloadConfigHandler?.Invoke(ctx.Player);
          return ValueTask.CompletedTask;
        },
        closeOnSelect: true,
        focusColor: RetakesMenuTheme.AdminAccentColor,
        comment: loc["menu.admin.reload_cfg_comment"]));
    }

    return builder.Build();
  }

  private IMenu BuildForceBombsiteMenu(IPlayer player, IMenu? parent = null)
  {
    var loc = _core.Translation.GetPlayerLocalizer(player);
    var forced = _state.ForcedBombsite;
    var status = forced.HasValue
      ? loc["menu.admin.site_header_forced", forced.Value]
      : loc["menu.admin.site_header_auto"];

    var builder = _core.Menu.CreateMenu("retakes.admin.site")
      .WithTitle(loc["menu.admin.force_site"])
      .AddHeader(RetakesMenuTheme.SectionHeader(status, RetakesMenuTheme.AdminAccentColor))
      .AddHeader(RetakesMenuTheme.Divider(RetakesMenuTheme.AdminAccentColor));

    if (parent is not null)
    {
      builder.WithParent(parent);
    }

    var forceALabel = loc["menu.admin.site_force_a"];
    builder.Add(RetakesMenuTheme.Button(
      forced == Bombsite.A ? $"* {forceALabel}" : forceALabel,
      ctx =>
      {
        _state.ForceBombsite(Bombsite.A);
        var pLoc = _core.Translation.GetPlayerLocalizer(ctx.Player);
        _messages.Chat(ctx.Player, pLoc["command.forcesite.forced_a"].Colored());
        BuildForceBombsiteMenu(ctx.Player, parent).Open(ctx.Player);
        return ValueTask.CompletedTask;
      },
      focusColor: RetakesMenuTheme.AdminAccentColor,
      textColor: forced == Bombsite.A ? RetakesMenuTheme.OnColor : null));

    var forceBLabel = loc["menu.admin.site_force_b"];
    builder.Add(RetakesMenuTheme.Button(
      forced == Bombsite.B ? $"* {forceBLabel}" : forceBLabel,
      ctx =>
      {
        _state.ForceBombsite(Bombsite.B);
        var pLoc = _core.Translation.GetPlayerLocalizer(ctx.Player);
        _messages.Chat(ctx.Player, pLoc["command.forcesite.forced_b"].Colored());
        BuildForceBombsiteMenu(ctx.Player, parent).Open(ctx.Player);
        return ValueTask.CompletedTask;
      },
      focusColor: RetakesMenuTheme.AdminAccentColor,
      textColor: forced == Bombsite.B ? RetakesMenuTheme.OnColor : null));

    var autoLabel = loc["menu.admin.site_auto"];
    builder.Add(RetakesMenuTheme.Button(
      !forced.HasValue ? $"* {autoLabel}" : autoLabel,
      ctx =>
      {
        _state.ClearForcedBombsite();
        var pLoc = _core.Translation.GetPlayerLocalizer(ctx.Player);
        _messages.Chat(ctx.Player, pLoc["command.forcestop.cleared"].Colored());
        BuildForceBombsiteMenu(ctx.Player, parent).Open(ctx.Player);
        return ValueTask.CompletedTask;
      },
      focusColor: RetakesMenuTheme.AdminAccentColor,
      textColor: !forced.HasValue ? RetakesMenuTheme.OnColor : RetakesMenuTheme.MutedColor));

    return builder.Build();
  }

  private IMenu BuildSpawnEditorMenu(IPlayer player, IMenu? parent = null)
  {
    var loc = _core.Translation.GetPlayerLocalizer(player);
    var editing = _state.ShowingSpawnsForBombsite;
    var status = editing.HasValue
      ? loc["menu.admin.spawns_header_active", editing.Value]
      : loc["menu.admin.spawns_header_inactive"];

    var builder = _core.Menu.CreateMenu("retakes.admin.spawns")
      .WithTitle(loc["menu.admin.spawn_editor"])
      .AddHeader(RetakesMenuTheme.SectionHeader(status, RetakesMenuTheme.AdminAccentColor))
      .AddHeader(RetakesMenuTheme.Divider(RetakesMenuTheme.AdminAccentColor));

    if (parent is not null)
    {
      builder.WithParent(parent);
    }

    builder.Add(RetakesMenuTheme.Button(
      loc["menu.admin.spawns_edit_both"],
      ctx =>
      {
        StartEditing(ctx.Player, Bombsite.Both);
        return ValueTask.CompletedTask;
      },
      closeOnSelect: true,
      focusColor: RetakesMenuTheme.AdminAccentColor,
      comment: loc["menu.admin.spawns_edit_both_comment"]));

    builder.Add(RetakesMenuTheme.Button(
      loc["menu.admin.spawns_edit_a"],
      ctx =>
      {
        StartEditing(ctx.Player, Bombsite.A);
        return ValueTask.CompletedTask;
      },
      closeOnSelect: true,
      focusColor: RetakesMenuTheme.AdminAccentColor));

    builder.Add(RetakesMenuTheme.Button(
      loc["menu.admin.spawns_edit_b"],
      ctx =>
      {
        StartEditing(ctx.Player, Bombsite.B);
        return ValueTask.CompletedTask;
      },
      closeOnSelect: true,
      focusColor: RetakesMenuTheme.AdminAccentColor));

    builder.Add(RetakesMenuTheme.Divider(RetakesMenuTheme.MutedColor));

    builder.Add(RetakesMenuTheme.Button(
      loc["menu.admin.spawns_save"],
      async ctx =>
      {
        var caller = ctx.Player;
        var mapName = _mapConfig.LoadedMapName ?? "unknown";
        var count = _mapConfig.Spawns.Count;
        var ok = await _mapConfig.SaveAsync();
        _core.Scheduler.NextTick(() =>
        {
          if (ok)
          {
            _spawnManager.SetSpawns(_mapConfig.Spawns);
          }

          if (!caller.IsValid) return;
          var pLoc = _core.Translation.GetPlayerLocalizer(caller);
          if (ok)
          {
            _messages.Chat(caller, pLoc["command.savespawns.saved", count, mapName].Colored());
          }
          else
          {
            _messages.Chat(caller, pLoc["command.savespawns.failed"].Colored());
          }
        });
      },
      focusColor: RetakesMenuTheme.AdminAccentColor,
      textColor: RetakesMenuTheme.OnColor));

    builder.Add(RetakesMenuTheme.Button(
      loc["menu.admin.spawns_stop"],
      ctx =>
      {
        StopEditing(ctx.Player);
        return ValueTask.CompletedTask;
      },
      closeOnSelect: true,
      focusColor: RetakesMenuTheme.OffColor,
      textColor: editing.HasValue ? RetakesMenuTheme.OffColor : RetakesMenuTheme.MutedColor,
      comment: loc["menu.admin.spawns_stop_comment"]));

    return builder.Build();
  }

  private void StartEditing(IPlayer player, Bombsite bombsite)
  {
    _state.SetShowingSpawnsForBombsite(bombsite);

    _core.Engine.ExecuteCommand("mp_warmup_pausetimer 1");
    _core.Engine.ExecuteCommand("mp_warmuptime 999999");
    _core.Engine.ExecuteCommand("mp_warmup_start");

    _core.Scheduler.DelayBySeconds(1.0f, () =>
    {
      if (_state.ShowingSpawnsForBombsite is null) return;
      _spawnViz.ShowSpawnsAndSmokes(_mapConfig.Spawns, _mapConfig.SmokeScenarios, bombsite);
    });

    var loc = _core.Translation.GetPlayerLocalizer(player);
    _messages.Chat(player, loc["command.editspawns.start", bombsite].Colored());
    _messages.Chat(player, loc["command.editspawns.commands"].Colored());
  }

  private void StopEditing(IPlayer player)
  {
    _state.SetShowingSpawnsForBombsite(null);
    _spawnViz.HideSpawns();

    _core.Engine.ExecuteCommand("mp_warmup_pausetimer 0");
    _core.Engine.ExecuteCommand("mp_warmup_end");

    _core.Scheduler.DelayBySeconds(1.0f, () =>
    {
      _config.ApplyToConvars(false);
    });

    // Reload from disk so external edits apply immediately without server restart.
    if (_mapConfig.LoadedMapName is not null && _mapConfig.Load(_mapConfig.LoadedMapName))
    {
      _spawnManager.SetSpawns(_mapConfig.Spawns);
    }

    var loc = _core.Translation.GetPlayerLocalizer(player);
    _messages.Chat(player, loc["command.stopediting.stopped"].Colored());
  }
}
