// Copyright (c) 2026 bili12685
// SPDX-License-Identifier: LicenseRef-MITNC-1.0

using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using SwiftlyS2.Shared.Translation;
using SwiftlyS2_Retakes.Configuration;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Models;

namespace SwiftlyS2_Retakes.Menu;

/// <summary>
/// Shared weapon display, alias resolution, and per-config cached allowed-weapon lookup
/// used by both <see cref="Handlers.CommandHandlers"/> and the weapon preference menus.
/// </summary>
public sealed class WeaponCatalogHelper
{
  private readonly IRetakesConfigService _config;
  private readonly IWeaponAliasConfigService _weaponAliasConfig;

  private WeaponsConfig? _cachedWeaponsConfig;
  private readonly Dictionary<(RoundType RoundType, bool IsCt, bool IsPrimary), CachedWeaponPool> _poolCache = new();

  private readonly record struct CachedWeaponPool(
    IReadOnlyList<string> SortedWeapons,
    Dictionary<string, string> CanonicalByName);

  private static readonly Dictionary<string, string> WeaponNameOverrides = new(StringComparer.OrdinalIgnoreCase)
  {
    ["weapon_ak47"] = "AK-47",
    ["weapon_m4a1"] = "M4A4",
    ["weapon_m4a1_silencer"] = "M4A1-S",
    ["weapon_awp"] = "AWP",
    ["weapon_ssg08"] = "SSG 08",
    ["weapon_aug"] = "AUG",
    ["weapon_sg556"] = "SG 553",
    ["weapon_famas"] = "FAMAS",
    ["weapon_galilar"] = "Galil AR",
    ["weapon_mac10"] = "MAC-10",
    ["weapon_mp9"] = "MP9",
    ["weapon_mp7"] = "MP7",
    ["weapon_mp5sd"] = "MP5-SD",
    ["weapon_ump45"] = "UMP-45",
    ["weapon_p90"] = "P90",
    ["weapon_bizon"] = "PP-Bizon",
    ["weapon_xm1014"] = "XM1014",
    ["weapon_nova"] = "Nova",
    ["weapon_sawedoff"] = "Sawed-Off",
    ["weapon_mag7"] = "MAG-7",
    ["weapon_negev"] = "Negev",
    ["weapon_m249"] = "M249",
    ["weapon_glock"] = "Glock-18",
    ["weapon_hkp2000"] = "P2000",
    ["weapon_usp_silencer"] = "USP-S",
    ["weapon_p250"] = "P250",
    ["weapon_fiveseven"] = "Five-SeveN",
    ["weapon_tec9"] = "Tec-9",
    ["weapon_cz75a"] = "CZ75-Auto",
    ["weapon_deagle"] = "Desert Eagle",
    ["weapon_revolver"] = "R8 Revolver",
    ["weapon_elite"] = "Dual Berettas",
  };

  private static readonly Dictionary<string, string> DisplayNameToWeapon = BuildDisplayNameLookup(normalize: false);
  private static readonly Dictionary<string, string> NormalizedDisplayNameToWeapon = BuildDisplayNameLookup(normalize: true);

  private static readonly Dictionary<string, string> WeaponAliases = new(StringComparer.OrdinalIgnoreCase)
  {
    // M4 variants
    ["m4"] = "weapon_m4a1",
    ["m4a4"] = "weapon_m4a1",
    ["m4a1"] = "weapon_m4a1_silencer",
    ["m4a1s"] = "weapon_m4a1_silencer",
    ["m4a1_s"] = "weapon_m4a1_silencer",
    ["m4s"] = "weapon_m4a1_silencer",
    // USP
    ["usp"] = "weapon_usp_silencer",
    ["usps"] = "weapon_usp_silencer",
    ["usp_s"] = "weapon_usp_silencer",
    // Common shorthands
    ["deag"] = "weapon_deagle",
    ["deagle"] = "weapon_deagle",
    ["ak"] = "weapon_ak47",
    ["glock"] = "weapon_glock",
    ["awp"] = "weapon_awp",
    ["sniper"] = "weapon_awp",
    ["scout"] = "weapon_ssg08",
    ["ssg"] = "weapon_ssg08",
    ["ssg08"] = "weapon_ssg08",
    ["galil"] = "weapon_galilar",
    ["famas"] = "weapon_famas",
    ["aug"] = "weapon_aug",
    ["sg553"] = "weapon_sg556",
    ["krieg"] = "weapon_sg556",
    ["mac10"] = "weapon_mac10",
    ["mp7"] = "weapon_mp7",
    ["mp9"] = "weapon_mp9",
    ["mp5"] = "weapon_mp5sd",
    ["ump"] = "weapon_ump45",
    ["p90"] = "weapon_p90",
    ["bizon"] = "weapon_bizon",
    ["p250"] = "weapon_p250",
    ["cz"] = "weapon_cz75a",
    ["cz75"] = "weapon_cz75a",
    ["tec9"] = "weapon_tec9",
    ["fiveseven"] = "weapon_fiveseven",
    ["57"] = "weapon_fiveseven",
    ["revolver"] = "weapon_revolver",
    ["r8"] = "weapon_revolver",
    ["dualies"] = "weapon_elite",
    ["elite"] = "weapon_elite",
    ["nova"] = "weapon_nova",
    ["xm"] = "weapon_xm1014",
    ["mag7"] = "weapon_mag7",
    ["negev"] = "weapon_negev",
    ["m249"] = "weapon_m249",
    ["p2000"] = "weapon_hkp2000",
  };

  public WeaponCatalogHelper(IRetakesConfigService config, IWeaponAliasConfigService weaponAliasConfig)
  {
    _config = config;
    _weaponAliasConfig = weaponAliasConfig;
  }

  private static Dictionary<string, string> BuildDisplayNameLookup(bool normalize)
  {
    var map = new Dictionary<string, string>(WeaponNameOverrides.Count, StringComparer.OrdinalIgnoreCase);
    foreach (var (weapon, display) in WeaponNameOverrides)
    {
      var key = normalize ? display.Replace("-", "").Replace(" ", "") : display;
      map.TryAdd(key, weapon);
    }
    return map;
  }

  private CachedWeaponPool GetOrBuildPool(RoundType roundType, bool isCt, bool isPrimary)
  {
    var weapons = _config.Config.Weapons;
    if (!ReferenceEquals(_cachedWeaponsConfig, weapons))
    {
      _poolCache.Clear();
      _cachedWeaponsConfig = weapons;
    }

    var cacheKey = (roundType, isCt, isPrimary);
    if (_poolCache.TryGetValue(cacheKey, out var cached))
    {
      return cached;
    }

    IReadOnlyList<string> source;
    if (!isPrimary || roundType == RoundType.Pistol)
    {
      source = weapons.GetPistols(isCt);
    }
    else
    {
      RoundWeaponsConfig? roundCfg = roundType switch
      {
        RoundType.FullBuy => weapons.FullBuy,
        RoundType.HalfBuy => weapons.HalfBuy,
        _ => null,
      };

      source = roundCfg is null ? Array.Empty<string>() : roundCfg.ForTeam(isCt);
    }

    var canonical = new Dictionary<string, string>(source.Count, StringComparer.OrdinalIgnoreCase);
    var sorted = new List<string>(source.Count);
    for (var i = 0; i < source.Count; i++)
    {
      var w = source[i];
      if (canonical.TryAdd(w, w))
      {
        sorted.Add(w);
      }
    }

    sorted.Sort(StringComparer.OrdinalIgnoreCase);

    var pool = new CachedWeaponPool(sorted, canonical);
    _poolCache[cacheKey] = pool;
    return pool;
  }

  public IReadOnlyList<string> GetAllowedWeaponsForMenu(RoundType roundType, bool isCt, bool isPrimary) =>
    GetOrBuildPool(roundType, isCt, isPrimary).SortedWeapons;

  public bool TryGetCanonicalWeapon(RoundType roundType, bool isCt, bool isPrimary, string weaponName, out string canonicalName)
  {
    var map = GetOrBuildPool(roundType, isCt, isPrimary).CanonicalByName;
    if (map.TryGetValue(weaponName, out var found))
    {
      canonicalName = found;
      return true;
    }

    canonicalName = string.Empty;
    return false;
  }

  public string? ResolveDefaultWeapon(RoundType roundType, bool isCt, bool isPrimary)
  {
    var team = isCt ? Team.CT : Team.T;
    var defaults = roundType switch
    {
      RoundType.Pistol => _config.Config.Weapons.Defaults.Pistol,
      RoundType.HalfBuy => _config.Config.Weapons.Defaults.HalfBuy,
      RoundType.FullBuy => _config.Config.Weapons.Defaults.FullBuy,
      _ => null,
    };

    if (defaults is null) return null;

    var selection = isPrimary ? defaults.Primary : defaults.Secondary;
    if (team == Team.CT && !string.IsNullOrWhiteSpace(selection.Ct)) return selection.Ct;
    if (team == Team.T && !string.IsNullOrWhiteSpace(selection.T)) return selection.T;
    return null;
  }

  /// <summary>
  /// Resolves user input to a weapon_ entity name.
  /// Accepts: weapon_ak47, ak47, AK-47, m4a1-s, M4A1-S, usp, deagle, etc.
  /// </summary>
  public string ResolveWeaponName(string input)
  {
    if (input.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase))
      return input;

    if (_weaponAliasConfig.TryResolve(input, out var customAlias))
      return customAlias;

    if (WeaponAliases.TryGetValue(input, out var alias))
      return alias;

    if (DisplayNameToWeapon.TryGetValue(input, out var exactDisplay))
      return exactDisplay;

    var normalized = input.Replace("-", "").Replace(" ", "");
    if (_weaponAliasConfig.TryResolve(normalized, out var normalizedCustomAlias))
      return normalizedCustomAlias;

    if (WeaponAliases.TryGetValue(normalized, out var normalizedAlias))
      return normalizedAlias;

    if (NormalizedDisplayNameToWeapon.TryGetValue(normalized, out var normalizedDisplay))
      return normalizedDisplay;

    return $"weapon_{input}";
  }

  public static string WeaponDisplayName(string weapon)
  {
    if (WeaponNameOverrides.TryGetValue(weapon, out var known)) return known;

    var s = weapon;
    if (s.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)) s = s[7..];
    s = s.Replace('_', ' ');

    return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries)
      .Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));
  }

  public static string SelectedOrFallback(string? weapon, string? defaultWeapon, ILocalizer loc)
  {
    if (string.IsNullOrWhiteSpace(weapon))
      return string.IsNullOrWhiteSpace(defaultWeapon) ? loc["menu.common.random"] : WeaponDisplayName(defaultWeapon);

    return WeaponDisplayName(weapon);
  }

  public static string PackSummary(string? primary, string? secondary, string? defaultPrimary, string? defaultSecondary, ILocalizer loc) =>
    $"{SelectedOrFallback(primary, defaultPrimary, loc)} + {SelectedOrFallback(secondary, defaultSecondary, loc)}";

  public static string DefaultLabel(string? defaultWeapon, ILocalizer loc) =>
    string.IsNullOrWhiteSpace(defaultWeapon)
      ? loc["menu.common.default_random"]
      : loc["menu.common.default_weapon", WeaponDisplayName(defaultWeapon)];

  public static void ReplaceWeaponInSlot(IPlayer player, string weaponName, bool isPistolSlot)
  {
    var pawn = player.PlayerPawn;
    if (pawn is null) return;

    var weaponServices = pawn.WeaponServices;
    var itemServices = pawn.ItemServices;
    if (weaponServices is null || itemServices is null) return;

    var slot = isPistolSlot ? gear_slot_t.GEAR_SLOT_PISTOL : gear_slot_t.GEAR_SLOT_RIFLE;
    weaponServices.RemoveWeaponBySlot(slot);
    itemServices.GiveItem(weaponName);
  }

  public static async Task ReplaceWeaponInSlotAsync(IPlayer player, string weaponName, bool isPistolSlot)
  {
    var pawn = player.PlayerPawn;
    if (pawn is null) return;

    var weaponServices = pawn.WeaponServices;
    var itemServices = pawn.ItemServices;
    if (weaponServices is null || itemServices is null) return;

    var slot = isPistolSlot ? gear_slot_t.GEAR_SLOT_PISTOL : gear_slot_t.GEAR_SLOT_RIFLE;
    await weaponServices.RemoveWeaponBySlotAsync(slot);
    await itemServices.GiveItemAsync(weaponName);
  }
}
