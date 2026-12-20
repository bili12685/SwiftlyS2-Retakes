// Copyright (c) 2026 bili12685
// SPDX-License-Identifier: LicenseRef-MITNC-1.0

using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Menu;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Models;

namespace SwiftlyS2_Retakes.Menu.Handlers;

/// <summary>
/// Builds the weapon preference menus (<c>!guns</c>): round-type overview, pack selection,
/// and weapon slot pickers with active selection indicators and instant swap support.
/// </summary>
public sealed class WeaponMenuHandler
{
  private readonly ISwiftlyCore _core;
  private readonly IRetakesConfigService _config;
  private readonly IPlayerPreferencesService _prefs;
  private readonly IAllocationService _allocation;
  private readonly WeaponCatalogHelper _catalog;

  public WeaponMenuHandler(
    ISwiftlyCore core,
    IRetakesConfigService config,
    IPlayerPreferencesService prefs,
    IAllocationService allocation,
    WeaponCatalogHelper catalog)
  {
    _core = core;
    _config = config;
    _prefs = prefs;
    _allocation = allocation;
    _catalog = catalog;
  }

  public IMenu BuildGunsMenu(IPlayer player, IMenu? parent = null)
  {
    if (!_config.Config.Preferences.UsePerTeamPreferences)
    {
      var currentIsCt = (Team)player.Controller.TeamNum == Team.CT;
      return BuildTeamGunsMenu(player, currentIsCt, parent);
    }

    var loc = _core.Translation.GetPlayerLocalizer(player);
    var builder = _core.Menu.CreateMenu("retakes.guns.teams")
      .WithTitle(loc["menu.guns.title"])
      .AddHeader(RetakesMenuTheme.Divider(RetakesMenuTheme.AccentColor));

    if (parent is not null)
    {
      builder.WithParent(parent);
    }

    builder.Add(RetakesMenuTheme.Submenu(
      loc["menu.guns.loadout_header", "CT"],
      session => BuildTeamGunsMenu(session.Player, isCt: true, session.Menu),
      comment: BuildTeamPreviewComment(player.SteamID, isCt: true, loc),
      focusColor: RetakesMenuTheme.CtColor));

    builder.Add(RetakesMenuTheme.Submenu(
      loc["menu.guns.loadout_header", "T"],
      session => BuildTeamGunsMenu(session.Player, isCt: false, session.Menu),
      comment: BuildTeamPreviewComment(player.SteamID, isCt: false, loc),
      focusColor: RetakesMenuTheme.TColor));

    return builder.Build();
  }

  private string BuildTeamPreviewComment(ulong steamId, bool isCt, SwiftlyS2.Shared.Translation.ILocalizer loc)
  {
    var weapons = _config.Config.Weapons;
    if (weapons.FullBuy.ForTeam(isCt).Count > 0)
    {
      var pack = _prefs.GetFullBuyPack(steamId, isCt);
      var defP = _catalog.ResolveDefaultWeapon(RoundType.FullBuy, isCt, isPrimary: true);
      var defS = _catalog.ResolveDefaultWeapon(RoundType.FullBuy, isCt, isPrimary: false);
      return WeaponCatalogHelper.PackSummary(pack.Primary, pack.Secondary, defP, defS, loc);
    }

    if (weapons.HalfBuy.ForTeam(isCt).Count > 0)
    {
      var pack = _prefs.GetHalfBuyPack(steamId, isCt);
      var defP = _catalog.ResolveDefaultWeapon(RoundType.HalfBuy, isCt, isPrimary: true);
      var defS = _catalog.ResolveDefaultWeapon(RoundType.HalfBuy, isCt, isPrimary: false);
      return WeaponCatalogHelper.PackSummary(pack.Primary, pack.Secondary, defP, defS, loc);
    }

    var selected = _prefs.GetPistolPrimary(steamId, isCt);
    var defPistol = _catalog.ResolveDefaultWeapon(RoundType.Pistol, isCt, isPrimary: true);
    return WeaponCatalogHelper.SelectedOrFallback(selected, defPistol, loc);
  }

  private IMenu BuildTeamGunsMenu(IPlayer player, bool isCt, IMenu? parent = null)
  {
    var weapons = _config.Config.Weapons;
    var loc = _core.Translation.GetPlayerLocalizer(player);
    var teamTag = isCt ? "CT" : "T";
    var teamColor = isCt ? RetakesMenuTheme.CtColor : RetakesMenuTheme.TColor;

    var hasPistols = weapons.GetPistols(isCt).Count > 0;
    var hasHalfBuy = weapons.HalfBuy.ForTeam(isCt).Count > 0;
    var hasFullBuy = weapons.FullBuy.ForTeam(isCt).Count > 0;

    var builder = _core.Menu.CreateMenu(isCt ? "retakes.guns.ct" : "retakes.guns.t")
      .WithTitle(loc["menu.guns.loadout_header", teamTag])
      .AddHeader(RetakesMenuTheme.Divider(teamColor));

    if (parent is not null)
    {
      builder.WithParent(parent);
    }

    if (hasFullBuy)
    {
      var pack = _prefs.GetFullBuyPack(player.SteamID, isCt);
      var defP = _catalog.ResolveDefaultWeapon(RoundType.FullBuy, isCt, isPrimary: true);
      var defS = _catalog.ResolveDefaultWeapon(RoundType.FullBuy, isCt, isPrimary: false);
      var summary = WeaponCatalogHelper.PackSummary(pack.Primary, pack.Secondary, defP, defS, loc);

      builder.Add(RetakesMenuTheme.Submenu(
        loc["menu.guns.full_buy"],
        session => BuildRoundPackMenu(session.Player, isCt, RoundType.FullBuy, session.Menu),
        comment: summary,
        focusColor: teamColor));
    }

    if (hasHalfBuy)
    {
      var pack = _prefs.GetHalfBuyPack(player.SteamID, isCt);
      var defP = _catalog.ResolveDefaultWeapon(RoundType.HalfBuy, isCt, isPrimary: true);
      var defS = _catalog.ResolveDefaultWeapon(RoundType.HalfBuy, isCt, isPrimary: false);
      var summary = WeaponCatalogHelper.PackSummary(pack.Primary, pack.Secondary, defP, defS, loc);

      builder.Add(RetakesMenuTheme.Submenu(
        loc["menu.guns.half_buy"],
        session => BuildRoundPackMenu(session.Player, isCt, RoundType.HalfBuy, session.Menu),
        comment: summary,
        focusColor: teamColor));
    }

    if (hasPistols)
    {
      var selected = _prefs.GetPistolPrimary(player.SteamID, isCt);
      var defPistol = _catalog.ResolveDefaultWeapon(RoundType.Pistol, isCt, isPrimary: true);
      var summary = WeaponCatalogHelper.SelectedOrFallback(selected, defPistol, loc);

      builder.Add(RetakesMenuTheme.Submenu(
        loc["menu.guns.pistol_round"],
        session => BuildPistolMenu(session.Player, isCt, session.Menu),
        comment: summary,
        focusColor: teamColor));
    }

    return builder.Build();
  }

  private IMenu BuildRoundPackMenu(IPlayer player, bool isCt, RoundType roundType, IMenu? parent = null)
  {
    var loc = _core.Translation.GetPlayerLocalizer(player);
    var teamTag = isCt ? "CT" : "T";
    var teamColor = isCt ? RetakesMenuTheme.CtColor : RetakesMenuTheme.TColor;

    var pack = roundType == RoundType.FullBuy
      ? _prefs.GetFullBuyPack(player.SteamID, isCt)
      : _prefs.GetHalfBuyPack(player.SteamID, isCt);

    var defaultPrimary = _catalog.ResolveDefaultWeapon(roundType, isCt, isPrimary: true);
    var defaultSecondary = _catalog.ResolveDefaultWeapon(roundType, isCt, isPrimary: false);
    var primaryText = WeaponCatalogHelper.SelectedOrFallback(pack.Primary, defaultPrimary, loc);
    var secondaryText = WeaponCatalogHelper.SelectedOrFallback(pack.Secondary, defaultSecondary, loc);
    var title = roundType == RoundType.FullBuy ? loc["menu.guns.full_buy_title"] : loc["menu.guns.half_buy_title"];
    var summary = WeaponCatalogHelper.PackSummary(pack.Primary, pack.Secondary, defaultPrimary, defaultSecondary, loc);

    var builder = _core.Menu.CreateMenu("retakes.guns.pack")
      .WithTitle(title)
      .AddHeader(RetakesMenuTheme.SectionHeader($"{teamTag} | {summary}", teamColor))
      .AddHeader(RetakesMenuTheme.Divider(teamColor));

    if (parent is not null)
    {
      builder.WithParent(parent);
    }

    builder.Add(RetakesMenuTheme.Submenu(
      loc["menu.guns.primary_item", primaryText],
      session => BuildPackSlotMenu(session.Player, isCt, roundType, isPrimary: true, session.Menu),
      comment: loc["menu.guns.primary_comment"],
      focusColor: teamColor));

    builder.Add(RetakesMenuTheme.Submenu(
      loc["menu.guns.secondary_item", secondaryText],
      session => BuildPackSlotMenu(session.Player, isCt, roundType, isPrimary: false, session.Menu),
      comment: loc["menu.guns.secondary_comment"],
      focusColor: teamColor));

    return builder.Build();
  }

  private IMenu BuildPackSlotMenu(IPlayer player, bool isCt, RoundType roundType, bool isPrimary, IMenu? parent = null)
  {
    var loc = _core.Translation.GetPlayerLocalizer(player);
    var teamColor = isCt ? RetakesMenuTheme.CtColor : RetakesMenuTheme.TColor;
    var slotLabel = isPrimary ? loc["menu.guns.slot_primary"] : loc["menu.guns.slot_secondary"];
    var roundLabel = roundType == RoundType.FullBuy ? loc["menu.guns.full_buy"] : loc["menu.guns.half_buy"];

    var pack = roundType == RoundType.FullBuy
      ? _prefs.GetFullBuyPack(player.SteamID, isCt)
      : _prefs.GetHalfBuyPack(player.SteamID, isCt);
    var currentWeapon = isPrimary ? pack.Primary : pack.Secondary;
    var defaultWeapon = _catalog.ResolveDefaultWeapon(roundType, isCt, isPrimary);
    var list = _catalog.GetAllowedWeaponsForMenu(roundType, isCt, isPrimary);

    var builder = _core.Menu.CreateMenu("retakes.guns.slot")
      .WithTitle(loc["menu.guns.slot_title", roundLabel, slotLabel])
      .AddHeader(RetakesMenuTheme.Divider(teamColor));

    if (parent is not null)
    {
      builder.WithParent(parent);
    }

    var selectedComment = loc["menu.guns.selected_comment"];
    for (var i = 0; i < list.Count; i++)
    {
      var w = list[i];
      var isSelected = !string.IsNullOrWhiteSpace(currentWeapon) &&
                       currentWeapon.Equals(w, StringComparison.OrdinalIgnoreCase);
      var displayName = WeaponCatalogHelper.WeaponDisplayName(w);
      var label = isSelected ? $"* {displayName}" : displayName;

      builder.Add(RetakesMenuTheme.Button(
        label,
        async ctx =>
        {
          if (roundType == RoundType.FullBuy)
          {
            if (isPrimary) _prefs.SetFullBuyPrimary(ctx.Player.SteamID, isCt, w);
            else _prefs.SetFullBuySecondary(ctx.Player.SteamID, isCt, w);
          }
          else
          {
            if (isPrimary) _prefs.SetHalfBuyPrimary(ctx.Player.SteamID, isCt, w);
            else _prefs.SetHalfBuySecondary(ctx.Player.SteamID, isCt, w);
          }

          if (ShouldInstantSwap(ctx.Player, isCt, roundType))
            await WeaponCatalogHelper.ReplaceWeaponInSlotAsync(ctx.Player, w, isPistolSlot: !isPrimary);

          BuildRoundPackMenu(ctx.Player, isCt, roundType, parent?.Parent).Open(ctx.Player);
        },
        focusColor: teamColor,
        textColor: isSelected ? RetakesMenuTheme.OnColor : null,
        comment: isSelected ? selectedComment : null));
    }

    var isDefaultSelected = string.IsNullOrWhiteSpace(currentWeapon);
    var defaultText = WeaponCatalogHelper.DefaultLabel(defaultWeapon, loc);
    var clearLabel = isDefaultSelected ? $"* {defaultText}" : defaultText;

    builder.Add(RetakesMenuTheme.Button(
      clearLabel,
      ctx =>
      {
        if (roundType == RoundType.FullBuy)
        {
          if (isPrimary) _prefs.SetFullBuyPrimary(ctx.Player.SteamID, isCt, null);
          else _prefs.SetFullBuySecondary(ctx.Player.SteamID, isCt, null);
        }
        else
        {
          if (isPrimary) _prefs.SetHalfBuyPrimary(ctx.Player.SteamID, isCt, null);
          else _prefs.SetHalfBuySecondary(ctx.Player.SteamID, isCt, null);
        }

        BuildRoundPackMenu(ctx.Player, isCt, roundType, parent?.Parent).Open(ctx.Player);
        return ValueTask.CompletedTask;
      },
      focusColor: teamColor,
      textColor: isDefaultSelected ? RetakesMenuTheme.OnColor : RetakesMenuTheme.MutedColor,
      comment: loc["menu.guns.reset_default_comment"]));

    return builder.Build();
  }

  private IMenu BuildPistolMenu(IPlayer player, bool isCt, IMenu? parent = null)
  {
    var loc = _core.Translation.GetPlayerLocalizer(player);
    var teamTag = isCt ? "CT" : "T";
    var teamColor = isCt ? RetakesMenuTheme.CtColor : RetakesMenuTheme.TColor;

    var selected = _prefs.GetPistolPrimary(player.SteamID, isCt);
    var defaultWeapon = _catalog.ResolveDefaultWeapon(RoundType.Pistol, isCt, isPrimary: true);
    var selectedText = WeaponCatalogHelper.SelectedOrFallback(selected, defaultWeapon, loc);
    var pistols = _catalog.GetAllowedWeaponsForMenu(RoundType.Pistol, isCt, isPrimary: true);

    var builder = _core.Menu.CreateMenu("retakes.guns.pistols")
      .WithTitle(loc["menu.guns.pistol_title", selectedText])
      .AddHeader(RetakesMenuTheme.SectionHeader(loc["menu.guns.pistol_header", teamTag], teamColor))
      .AddHeader(RetakesMenuTheme.Divider(teamColor));

    if (parent is not null)
    {
      builder.WithParent(parent);
    }

    var selectedComment = loc["menu.guns.selected_comment"];
    for (var i = 0; i < pistols.Count; i++)
    {
      var w = pistols[i];
      var isSelected = !string.IsNullOrWhiteSpace(selected) &&
                       selected.Equals(w, StringComparison.OrdinalIgnoreCase);
      var displayName = WeaponCatalogHelper.WeaponDisplayName(w);
      var label = isSelected ? $"* {displayName}" : displayName;

      builder.Add(RetakesMenuTheme.Button(
        label,
        async ctx =>
        {
          _prefs.SetPistolPrimary(ctx.Player.SteamID, isCt, w);
          if (ShouldInstantSwap(ctx.Player, isCt, RoundType.Pistol))
            await WeaponCatalogHelper.ReplaceWeaponInSlotAsync(ctx.Player, w, isPistolSlot: true);
          BuildPistolMenu(ctx.Player, isCt, parent).Open(ctx.Player);
        },
        focusColor: teamColor,
        textColor: isSelected ? RetakesMenuTheme.OnColor : null,
        comment: isSelected ? selectedComment : null));
    }

    var isDefaultSelected = string.IsNullOrWhiteSpace(selected);
    var defaultText = WeaponCatalogHelper.DefaultLabel(defaultWeapon, loc);
    var clearLabel = isDefaultSelected ? $"* {defaultText}" : defaultText;

    builder.Add(RetakesMenuTheme.Button(
      clearLabel,
      ctx =>
      {
        _prefs.SetPistolPrimary(ctx.Player.SteamID, isCt, null);
        BuildPistolMenu(ctx.Player, isCt, parent).Open(ctx.Player);
        return ValueTask.CompletedTask;
      },
      focusColor: teamColor,
      textColor: isDefaultSelected ? RetakesMenuTheme.OnColor : RetakesMenuTheme.MutedColor,
      comment: loc["menu.guns.reset_default_comment"]));

    return builder.Build();
  }

  private bool ShouldInstantSwap(IPlayer player, bool isCt, RoundType roundType)
  {
    if (!_allocation.InstantSwapEnabled || _allocation.CurrentRoundType != roundType)
      return false;

    var team = (Team)player.Controller.TeamNum;
    if (team != Team.CT && team != Team.T)
      return false;

    if (!_config.Config.Preferences.UsePerTeamPreferences)
      return true;

    return isCt ? team == Team.CT : team == Team.T;
  }
}
