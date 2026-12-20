// Copyright (c) 2026 bili12685
// SPDX-License-Identifier: LicenseRef-MITNC-1.0

using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Menu.Handlers;

namespace SwiftlyS2_Retakes.Menu;

/// <summary>
/// Central Retakes menu manager coordinating player preferences, weapon loadouts,
/// and admin menus (modeled after T3-Admin's modular menu architecture on Core.Menu).
/// </summary>
public sealed class RetakesMenuService : IRetakesMenuService
{
  private readonly ISwiftlyCore _core;
  private readonly IMessageService _messages;
  private readonly WeaponMenuHandler _weaponMenu;
  private readonly PreferencesMenuHandler _preferencesMenu;
  private readonly AdminMenuHandler _adminMenu;

  public RetakesMenuService(
    ISwiftlyCore core,
    IRetakesConfigService config,
    IPlayerPreferencesService prefs,
    IAllocationService allocation,
    IRetakesStateService state,
    IMapConfigService mapConfig,
    ISpawnManager spawnManager,
    ISpawnVisualizationService spawnViz,
    IMessageService messages,
    WeaponCatalogHelper weaponCatalog)
  {
    _core = core;
    _messages = messages;
    _weaponMenu = new WeaponMenuHandler(core, config, prefs, allocation, weaponCatalog);
    _adminMenu = new AdminMenuHandler(core, state, config, mapConfig, spawnManager, spawnViz, messages);
    _preferencesMenu = new PreferencesMenuHandler(core, config, prefs, allocation, messages, _weaponMenu, _adminMenu);
  }

  public void SetReloadConfigHandler(Action<IPlayer> handler)
  {
    _adminMenu.SetReloadConfigHandler(handler);
  }

  public void OpenRetakeMenu(IPlayer player)
  {
    if (player is null || !player.IsValid) return;
    // Defer off NetChan::ProcessMessages (CNETMsg_StringCmd) so menu construction,
    // cookie reads, and Core.Menu entity rendering are never charged to the caller's NetChan CPU budget.
    _core.Scheduler.NextTick(() =>
    {
      if (!player.IsValid) return;
      _preferencesMenu.BuildRetakeMenu(player).Open(player);
    });
  }

  public void OpenGunsMenu(IPlayer player)
  {
    if (player is null || !player.IsValid) return;
    _core.Scheduler.NextTick(() =>
    {
      if (!player.IsValid) return;
      _weaponMenu.BuildGunsMenu(player).Open(player);
    });
  }

  public void OpenAdminMenu(IPlayer player)
  {
    if (player is null || !player.IsValid) return;
    _core.Scheduler.NextTick(() =>
    {
      if (!player.IsValid) return;
      if (!_adminMenu.CanAccessAdminMenu(player))
      {
        var loc = _core.Translation.GetPlayerLocalizer(player);
        _messages.Chat(player, loc["menu.admin.no_permission"].Colored());
        return;
      }

      _adminMenu.BuildAdminMenu(player).Open(player);
    });
  }
}
