// Copyright (c) 2026 bili12685
// SPDX-License-Identifier: LicenseRef-MITNC-1.0

using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Menu;
using SwiftlyS2.Shared.Menu.Components;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;

namespace SwiftlyS2_Retakes.Menu.Handlers;

/// <summary>
/// Builds the main player hub menu (<c>!retake</c>) using native in-place <see cref="ToggleComponent"/>s
/// and links to Weapon Preferences and (for authorised staff) the Admin Panel.
/// </summary>
public sealed class PreferencesMenuHandler
{
  private readonly ISwiftlyCore _core;
  private readonly IRetakesConfigService _config;
  private readonly IPlayerPreferencesService _prefs;
  private readonly IAllocationService _allocation;
  private readonly IMessageService _messages;
  private readonly WeaponMenuHandler _weaponMenu;
  private readonly AdminMenuHandler _adminMenu;

  public PreferencesMenuHandler(
    ISwiftlyCore core,
    IRetakesConfigService config,
    IPlayerPreferencesService prefs,
    IAllocationService allocation,
    IMessageService messages,
    WeaponMenuHandler weaponMenu,
    AdminMenuHandler adminMenu)
  {
    _core = core;
    _config = config;
    _prefs = prefs;
    _allocation = allocation;
    _messages = messages;
    _weaponMenu = weaponMenu;
    _adminMenu = adminMenu;
  }

  public IMenu BuildRetakeMenu(IPlayer player)
  {
    var steamId = player.SteamID;
    var loc = _core.Translation.GetPlayerLocalizer(player);
    var onLabel = loc["menu.common.on"];
    var offLabel = loc["menu.common.off"];

    var builder = _core.Menu.CreateMenu("retakes.menu")
      .WithTitle(loc["menu.retake.title"])
      .AddHeader(RetakesMenuTheme.Divider(RetakesMenuTheme.AccentColor));

    // Direct access to weapon loadouts (!guns)
    builder.Add(RetakesMenuTheme.Submenu(
      loc["menu.retake.weapons"],
      session => _weaponMenu.BuildGunsMenu(session.Player, session.Menu),
      comment: loc["menu.retake.weapons_comment"]));

    var showSpawnMenu = _config.Config.Preferences.SpawnMenuEnabled;
    var showAwp = _allocation.IsAwpAllocationEnabled;
    var showSsg08 = _allocation.IsSsg08AllocationEnabled;
    var showSsg08Half = _allocation.IsSsg08HalfBuyAllocationEnabled;

    var requiredFlag = (_config.Config.Allocation.AwpPriorityFlag ?? string.Empty).Trim();
    var pct = Math.Clamp(_config.Config.Allocation.AwpPriorityPct, 0, 100);
    var showAwpPriority = showAwp &&
                          !string.IsNullOrWhiteSpace(requiredFlag) &&
                          pct > 0 &&
                          RetakesMenuTheme.HasPermissionSafe(_core, player, requiredFlag);

    if (showSpawnMenu || showAwp || showSsg08 || showSsg08Half || showAwpPriority)
    {
      builder.Add(RetakesMenuTheme.Divider(RetakesMenuTheme.MutedColor));
    }

    if (showSpawnMenu)
    {
      var spawnMenuEnabled = _prefs.WantsSpawnMenu(steamId);
      builder.Add(RetakesMenuTheme.Toggle(
        loc["menu.retake.spawn_menu"],
        spawnMenuEnabled,
        ctx =>
        {
          if (_prefs.WantsSpawnMenu(ctx.Player.SteamID) != ctx.NewValue)
          {
            _prefs.ToggleSpawnMenu(ctx.Player.SteamID);
          }
        },
        comment: loc["menu.retake.spawn_menu_comment"],
        onSymbol: onLabel,
        offSymbol: offLabel));
    }

    if (showAwp)
    {
      var awpEnabled = _prefs.WantsAwp(steamId);
      var awpAuthorised = _allocation.IsAuthorisedForAwp(steamId);
      var awpToggle = new ToggleComponent(
        loc["menu.retake.awp"],
        awpEnabled,
        ctx =>
        {
          if (_prefs.WantsAwp(ctx.Player.SteamID) != ctx.NewValue)
          {
            _prefs.ToggleAwp(ctx.Player.SteamID);
          }
        })
      {
        OnSymbol = onLabel,
        OffSymbol = awpAuthorised ? offLabel : loc["menu.common.no_access"],
        OnColor = RetakesMenuTheme.OnColor,
        OffColor = awpAuthorised ? RetakesMenuTheme.OffColor : RetakesMenuTheme.MutedColor,
        Comment = awpAuthorised ? loc["menu.retake.awp_comment"] : loc["menu.retake.awp_no_access_comment"],
        Enabled = awpAuthorised || awpEnabled,
        Validating = ctx =>
        {
          // Same rule as !awp: switching off is always allowed, switching on requires authorisation.
          if (!_prefs.WantsAwp(ctx.Player.SteamID) && !_allocation.IsAuthorisedForAwp(ctx.Player.SteamID))
          {
            var pLoc = _core.Translation.GetPlayerLocalizer(ctx.Player);
            _messages.Chat(ctx.Player, pLoc["command.awp.no_access"].Colored());
            return ValueTask.FromResult(false);
          }
          return ValueTask.FromResult(true);
        }
      };
      builder.Add(awpToggle);
    }

    if (showSsg08)
    {
      var ssgEnabled = _prefs.WantsSsg08(steamId);
      builder.Add(RetakesMenuTheme.Toggle(
        loc["menu.retake.ssg08"],
        ssgEnabled,
        ctx =>
        {
          if (_prefs.WantsSsg08(ctx.Player.SteamID) != ctx.NewValue)
          {
            _prefs.ToggleSsg08(ctx.Player.SteamID);
          }
        },
        comment: loc["menu.retake.ssg08_comment"],
        onSymbol: onLabel,
        offSymbol: offLabel));
    }

    if (showSsg08Half)
    {
      var ssgHalfEnabled = _prefs.WantsSsg08HalfBuy(steamId);
      builder.Add(RetakesMenuTheme.Toggle(
        loc["menu.retake.ssg08_half"],
        ssgHalfEnabled,
        ctx =>
        {
          if (_prefs.WantsSsg08HalfBuy(ctx.Player.SteamID) != ctx.NewValue)
          {
            _prefs.ToggleSsg08HalfBuy(ctx.Player.SteamID);
          }
        },
        comment: loc["menu.retake.ssg08_half_comment"],
        onSymbol: onLabel,
        offSymbol: offLabel));
    }

    if (showAwpPriority)
    {
      var prioEnabled = _prefs.WantsAwpPriority(steamId);
      builder.Add(RetakesMenuTheme.Toggle(
        loc["menu.retake.awp_priority", pct],
        prioEnabled,
        ctx =>
        {
          if (_prefs.WantsAwpPriority(ctx.Player.SteamID) != ctx.NewValue)
          {
            _prefs.ToggleAwpPriority(ctx.Player.SteamID);
          }
        },
        comment: loc["menu.retake.awp_priority_comment"],
        onSymbol: onLabel,
        offSymbol: offLabel));
    }

    if (_adminMenu.CanAccessAdminMenu(player))
    {
      builder.Add(RetakesMenuTheme.Divider(RetakesMenuTheme.AdminAccentColor));
      builder.Add(RetakesMenuTheme.Submenu(
        loc["menu.retake.admin_panel"],
        session => _adminMenu.BuildAdminMenu(session.Player, session.Menu),
        comment: loc["menu.retake.admin_panel_comment"],
        focusColor: RetakesMenuTheme.AdminAccentColor));
    }

    return builder.Build();
  }
}
