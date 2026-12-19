using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using SwiftlyS2_Retakes.Configuration;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Logging;
using SwiftlyS2_Retakes.Models;
using System.Globalization;

namespace SwiftlyS2_Retakes.Services;

public sealed class BuyMenuService : IBuyMenuService
{
  private readonly ISwiftlyCore _core;
  private readonly ILogger _logger;
  private readonly IRetakesConfigService _config;
  private readonly IAllocationService _allocation;
  private readonly IPlayerPreferencesService _prefs;
  private readonly IMessageService _messages;

  private readonly IConVar<bool> _enabled;

  private readonly IConVar<int> _pistolMoney;
  private readonly IConVar<int> _halfBuyMoney;
  private readonly IConVar<int> _fullBuyMoney;
  private readonly IConVar<float> _buyTimeSeconds;

  private IConVar<int>? _mpMaxMoney;
  private IConVar<int>? _mpStartMoney;
  private IConVar<int>? _mpAfterRoundMoney;
  private IConVar<bool>? _mpPlayerCashAwards;
  private IConVar<bool>? _mpTeamCashAwards;
  private IConVar<float>? _mpBuyTime;
  private IConVar<int>? _mpBuyAnywhere;
  private IConVar<bool>? _mpBuyAllowGrenades;
  private IConVar<int>? _mpBuyAllowGuns;
  private readonly HashSet<string> _fallbackConVars = new(StringComparer.Ordinal);

  private HashSet<string> _allowedWeapons = new(StringComparer.OrdinalIgnoreCase);
  private RoundType? _cachedAllowedRoundType;
  private WeaponsConfig? _cachedWeaponsConfig;
  private string? _cachedProhibitedArg;
  private int _cachedAllowGunsMask;

  private Guid _itemPurchaseHook;
  private CancellationTokenSource? _initEnforcementCts;
  private CancellationTokenSource? _roundEnforcementCts;

  public BuyMenuService(ISwiftlyCore core, ILogger logger, IRetakesConfigService config, IAllocationService allocation, IPlayerPreferencesService prefs, IMessageService messages)
  {
    _core = core;
    _logger = logger;
    _config = config;
    _allocation = allocation;
    _prefs = prefs;
    _messages = messages;

    _enabled = core.ConVar.CreateOrFind("retakes_buymenu_enabled", "Enable in-game buy menu with round type restrictions", false);

    _pistolMoney = core.ConVar.CreateOrFind("retakes_buymenu_money_pistol", "Money to give on pistol rounds (0-16000)", 800, 0, 16000);
    _halfBuyMoney = core.ConVar.CreateOrFind("retakes_buymenu_money_half", "Money to give on half-buy rounds (0-16000)", 2500, 0, 16000);
    _fullBuyMoney = core.ConVar.CreateOrFind("retakes_buymenu_money_full", "Money to give on full-buy rounds (0-16000)", 5000, 0, 16000);
    _buyTimeSeconds = core.ConVar.CreateOrFind("retakes_buymenu_buytime_seconds", "Buy time in seconds (applied each round)", 5.0f, 0.0f, 300.0f);
  }

  public void Initialize()
  {
    _itemPurchaseHook = _core.GameEvent.HookPre<EventItemPurchase>(OnItemPurchase);

    _logger.LogPluginDebug("Retakes: BuyMenuService initialized. retakes_buymenu_enabled={Enabled}", _enabled.Value);

    _core.Scheduler.NextTick(ApplyEnforcement);
    _initEnforcementCts?.Cancel();
    _initEnforcementCts?.Dispose();
    _initEnforcementCts = _core.Scheduler.DelayBySeconds(1.0f, ApplyEnforcement);
  }

  private void ApplyEnforcement()
  {
    if (!_enabled.Value)
    {
      return;
    }

    ApplyBuyMenuConvars();
  }

  public void Unregister()
  {
    _initEnforcementCts?.Cancel();
    _initEnforcementCts?.Dispose();
    _initEnforcementCts = null;

    _roundEnforcementCts?.Cancel();
    _roundEnforcementCts?.Dispose();
    _roundEnforcementCts = null;

    if (_itemPurchaseHook != Guid.Empty)
    {
      _core.GameEvent.Unhook(_itemPurchaseHook);
      _itemPurchaseHook = Guid.Empty;
    }
  }

  private void EnsureConVarBool(ref IConVar<bool>? cache, string name, bool desired)
  {
    if (cache is null && !_fallbackConVars.Contains(name))
    {
      try
      {
        cache = _core.ConVar.Find<bool>(name);
      }
      catch
      {
        _fallbackConVars.Add(name);
      }
    }

    if (cache is not null)
    {
      if (cache.Value != desired)
      {
        cache.Value = desired;
      }
      return;
    }

    _core.Engine.ExecuteCommand($"{name} {(desired ? 1 : 0)}");
  }

  private void EnsureConVarInt(ref IConVar<int>? cache, string name, int desired)
  {
    if (cache is null && !_fallbackConVars.Contains(name))
    {
      try
      {
        cache = _core.ConVar.Find<int>(name);
      }
      catch
      {
        _fallbackConVars.Add(name);
      }
    }

    if (cache is not null)
    {
      if (cache.Value != desired)
      {
        cache.Value = desired;
      }
      return;
    }

    _core.Engine.ExecuteCommand($"{name} {desired}");
  }

  private void EnsureConVarFloat(ref IConVar<float>? cache, string name, float desired)
  {
    if (cache is null && !_fallbackConVars.Contains(name))
    {
      try
      {
        cache = _core.ConVar.Find<float>(name);
      }
      catch
      {
        _fallbackConVars.Add(name);
      }
    }

    if (cache is not null)
    {
      if (MathF.Abs(cache.Value - desired) > 0.0001f)
      {
        cache.Value = desired;
      }
      return;
    }

    _core.Engine.ExecuteCommand($"{name} {desired.ToString(CultureInfo.InvariantCulture)}");
  }

  public void ApplyBuyMenuConvars()
  {
    if (!_enabled.Value)
    {
      EnsureConVarInt(ref _mpMaxMoney, "mp_maxmoney", 0);
      EnsureConVarInt(ref _mpStartMoney, "mp_startmoney", 0);
      EnsureConVarInt(ref _mpAfterRoundMoney, "mp_afterroundmoney", 0);
      EnsureConVarBool(ref _mpPlayerCashAwards, "mp_playercashawards", false);
      EnsureConVarBool(ref _mpTeamCashAwards, "mp_teamcashawards", false);
      EnsureConVarFloat(ref _mpBuyTime, "mp_buytime", 0f);
      return;
    }

    // Buy time (in seconds -> minutes for mp_buytime)
    var buyTimeSec = Math.Clamp(_buyTimeSeconds.Value, 0f, 300f);
    var buyTimeMinutes = buyTimeSec / 60f;

    // Retakes default cfg may clamp money to 0; ensure economy allows purchases.
    EnsureConVarInt(ref _mpMaxMoney, "mp_maxmoney", 16000);
    EnsureConVarInt(ref _mpStartMoney, "mp_startmoney", 0);
    EnsureConVarInt(ref _mpAfterRoundMoney, "mp_afterroundmoney", 0);
    EnsureConVarBool(ref _mpPlayerCashAwards, "mp_playercashawards", false);
    EnsureConVarBool(ref _mpTeamCashAwards, "mp_teamcashawards", false);

    EnsureConVarFloat(ref _mpBuyTime, "mp_buytime", buyTimeMinutes);
    EnsureConVarInt(ref _mpBuyAnywhere, "mp_buy_anywhere", 1);
    EnsureConVarBool(ref _mpBuyAllowGrenades, "mp_buy_allow_grenades", false);

    _logger.LogPluginDebug("Retakes: Buy menu enabled - mp_buy_anywhere=1 buytime={BuyTimeSec}s", buyTimeSec);
  }

  public void OnRoundStart()
  {
    ApplyBuyMenuConvars();

    if (!_enabled.Value)
    {
      EnsurePlayersHaveMoney();
      return;
    }

    _roundEnforcementCts?.Cancel();
    _roundEnforcementCts?.Dispose();
    _roundEnforcementCts = _core.Scheduler.DelayBySeconds(1.0f, ApplyEnforcement);
    _core.Scheduler.StopOnMapChange(_roundEnforcementCts);
  }

  public void OnRoundTypeSelected()
  {
    if (!_enabled.Value)
    {
      return;
    }

    UpdateAllowedWeapons();
    EnsurePlayersHaveMoney();
  }

  private void EnsurePlayersHaveMoney()
  {
    try
    {
      var desired = _enabled.Value ? 16000 : 0;

      foreach (var player in _core.PlayerManager.GetAllPlayers())
      {
        if (player is null || !player.IsValid) continue;

        var team = (Team)player.Controller.TeamNum;
        if (team != Team.T && team != Team.CT) continue;

        var money = player.Controller.InGameMoneyServices;
        if (money is null) continue;

        if (money.Account != desired)
        {
          money.Account = desired;
          money.AccountUpdated();
        }

        if (money.StartAccount != desired)
        {
          money.StartAccount = desired;
          money.StartAccountUpdated();
        }
      }
    }
    catch
    {
    }
  }

  private void UpdateAllowedWeapons()
  {
    var roundType = _allocation.CurrentRoundType ?? RoundType.FullBuy;
    var weapons = _config.Config.Weapons;

    if (_cachedAllowedRoundType != roundType || !ReferenceEquals(_cachedWeaponsConfig, weapons))
    {
      // Build allowed weapons list from unified config (pistols + round-specific primaries).
      // There is no team context here -- mp_items_prohibited is applied server-wide -- so
      // both teams' pistols have to be allowed. A per-team restriction is enforced at
      // allocation time instead, which is how per-team primaries already work.
      var pistols = weapons.GetAllPistols();

      _allowedWeapons = roundType switch
      {
        RoundType.Pistol => new HashSet<string>(pistols, StringComparer.OrdinalIgnoreCase),
        RoundType.HalfBuy => BuildAllowedSet(pistols, weapons.HalfBuy),
        RoundType.FullBuy => BuildAllowedSet(pistols, weapons.FullBuy),
        _ => BuildAllowedSet(pistols, weapons.FullBuy),
      };

      var prohibited = new List<string>(AllPurchasableWeapons.Length);
      for (var i = 0; i < AllPurchasableWeapons.Length; i++)
      {
        var (fullName, shortName) = AllPurchasableWeapons[i];
        if (!_allowedWeapons.Contains(fullName))
        {
          prohibited.Add(shortName);
        }
      }

      _cachedProhibitedArg = string.Join(",", prohibited);
      _cachedAllowGunsMask = CalculateAllowGunsBitmask(_allowedWeapons);
      _cachedAllowedRoundType = roundType;
      _cachedWeaponsConfig = weapons;
    }

    // Prohibit weapons not in allowed list to hide them from buy menu
    _core.Engine.ExecuteCommand($"mp_items_prohibited {_cachedProhibitedArg}");

    // Apply mp_buy_allow_guns to restrict buy menu categories
    // Bitmask: 1=pistols, 2=SMGs, 4=rifles, 8=shotguns, 16=snipers, 32=machine guns
    EnsureConVarInt(ref _mpBuyAllowGuns, "mp_buy_allow_guns", _cachedAllowGunsMask);

    _logger.LogDebug("Retakes: Buy menu updated for {RoundType} round - {Count} weapons allowed, mp_buy_allow_guns={AllowGuns}", roundType, _allowedWeapons.Count, _cachedAllowGunsMask);
  }

  private static readonly (string FullName, string ShortName)[] AllPurchasableWeapons =
  {
    ("weapon_ak47", "ak47"), ("weapon_m4a1", "m4a1"), ("weapon_m4a1_silencer", "m4a1_silencer"), ("weapon_aug", "aug"), ("weapon_sg556", "sg556"), ("weapon_famas", "famas"), ("weapon_galilar", "galilar"),
    ("weapon_awp", "awp"), ("weapon_ssg08", "ssg08"), ("weapon_scar20", "scar20"), ("weapon_g3sg1", "g3sg1"),
    ("weapon_mac10", "mac10"), ("weapon_mp9", "mp9"), ("weapon_mp7", "mp7"), ("weapon_mp5sd", "mp5sd"), ("weapon_ump45", "ump45"), ("weapon_p90", "p90"), ("weapon_bizon", "bizon"),
    ("weapon_nova", "nova"), ("weapon_xm1014", "xm1014"), ("weapon_sawedoff", "sawedoff"), ("weapon_mag7", "mag7"),
    ("weapon_negev", "negev"), ("weapon_m249", "m249"),
    ("weapon_glock", "glock"), ("weapon_usp_silencer", "usp_silencer"), ("weapon_hkp2000", "hkp2000"), ("weapon_p250", "p250"), ("weapon_fiveseven", "fiveseven"), ("weapon_tec9", "tec9"), ("weapon_cz75a", "cz75a"), ("weapon_deagle", "deagle"), ("weapon_revolver", "revolver"), ("weapon_elite", "elite")
  };

  private static readonly Dictionary<string, (gear_slot_t Slot, int CategoryBit)> ExactWeaponInfo = new(StringComparer.OrdinalIgnoreCase)
  {
    // Pistols (bit 1)
    ["weapon_glock"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    ["weapon_usp_silencer"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    ["weapon_hkp2000"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    ["weapon_p250"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    ["weapon_fiveseven"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    ["weapon_tec9"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    ["weapon_cz75a"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    ["weapon_deagle"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    ["weapon_revolver"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    ["weapon_elite"] = (gear_slot_t.GEAR_SLOT_PISTOL, 1),
    // SMGs (bit 2)
    ["weapon_mac10"] = (gear_slot_t.GEAR_SLOT_RIFLE, 2),
    ["weapon_mp9"] = (gear_slot_t.GEAR_SLOT_RIFLE, 2),
    ["weapon_mp7"] = (gear_slot_t.GEAR_SLOT_RIFLE, 2),
    ["weapon_mp5sd"] = (gear_slot_t.GEAR_SLOT_RIFLE, 2),
    ["weapon_ump45"] = (gear_slot_t.GEAR_SLOT_RIFLE, 2),
    ["weapon_p90"] = (gear_slot_t.GEAR_SLOT_RIFLE, 2),
    ["weapon_bizon"] = (gear_slot_t.GEAR_SLOT_RIFLE, 2),
    // Rifles (bit 4)
    ["weapon_ak47"] = (gear_slot_t.GEAR_SLOT_RIFLE, 4),
    ["weapon_m4a1"] = (gear_slot_t.GEAR_SLOT_RIFLE, 4),
    ["weapon_m4a1_silencer"] = (gear_slot_t.GEAR_SLOT_RIFLE, 4),
    ["weapon_aug"] = (gear_slot_t.GEAR_SLOT_RIFLE, 4),
    ["weapon_sg556"] = (gear_slot_t.GEAR_SLOT_RIFLE, 4),
    ["weapon_famas"] = (gear_slot_t.GEAR_SLOT_RIFLE, 4),
    ["weapon_galilar"] = (gear_slot_t.GEAR_SLOT_RIFLE, 4),
    // Shotguns (bit 8)
    ["weapon_nova"] = (gear_slot_t.GEAR_SLOT_RIFLE, 8),
    ["weapon_xm1014"] = (gear_slot_t.GEAR_SLOT_RIFLE, 8),
    ["weapon_sawedoff"] = (gear_slot_t.GEAR_SLOT_RIFLE, 8),
    ["weapon_mag7"] = (gear_slot_t.GEAR_SLOT_RIFLE, 8),
    // Snipers (bit 16)
    ["weapon_awp"] = (gear_slot_t.GEAR_SLOT_RIFLE, 16),
    ["weapon_ssg08"] = (gear_slot_t.GEAR_SLOT_RIFLE, 16),
    ["weapon_scar20"] = (gear_slot_t.GEAR_SLOT_RIFLE, 16),
    ["weapon_g3sg1"] = (gear_slot_t.GEAR_SLOT_RIFLE, 16),
    // Machine guns (bit 32)
    ["weapon_negev"] = (gear_slot_t.GEAR_SLOT_RIFLE, 32),
    ["weapon_m249"] = (gear_slot_t.GEAR_SLOT_RIFLE, 32),
  };

  private static int CalculateAllowGunsBitmask(HashSet<string> allowed)
  {
    int mask = 0;
    foreach (var weapon in allowed)
    {
      if (ExactWeaponInfo.TryGetValue(weapon, out var info))
      {
        mask |= info.CategoryBit;
      }
      else if (ContainsAny(weapon, PistolKeywords)) mask |= 1;
      else if (ContainsAny(weapon, SmgKeywords)) mask |= 2;
      else if (ContainsAny(weapon, RifleKeywords)) mask |= 4;
      else if (ContainsAny(weapon, ShotgunKeywords)) mask |= 8;
      else if (ContainsAny(weapon, SniperKeywords)) mask |= 16;
      else if (ContainsAny(weapon, MachineGunKeywords)) mask |= 32;
    }
    return mask == 0 ? 1 : mask;
  }

  private static readonly HashSet<string> SmgKeywords = new(StringComparer.OrdinalIgnoreCase)
  {
    "mac10", "mp9", "mp7", "mp5sd", "ump45", "p90", "bizon"
  };

  private static readonly HashSet<string> RifleKeywords = new(StringComparer.OrdinalIgnoreCase)
  {
    "ak47", "m4a1", "famas", "galilar", "aug", "sg556"
  };

  private static readonly HashSet<string> ShotgunKeywords = new(StringComparer.OrdinalIgnoreCase)
  {
    "nova", "xm1014", "sawedoff", "mag7"
  };

  private static readonly HashSet<string> SniperKeywords = new(StringComparer.OrdinalIgnoreCase)
  {
    "awp", "ssg08", "scar20", "g3sg1"
  };

  private static readonly HashSet<string> MachineGunKeywords = new(StringComparer.OrdinalIgnoreCase)
  {
    "negev", "m249"
  };

  private static HashSet<string> BuildAllowedSet(IReadOnlyList<string> pistols, RoundWeaponsConfig round)
  {
    var set = new HashSet<string>(pistols, StringComparer.OrdinalIgnoreCase);
    foreach (var w in round.All) set.Add(w);
    foreach (var w in round.T) set.Add(w);
    foreach (var w in round.Ct) set.Add(w);
    return set;
  }

  private HookResult OnItemPurchase(EventItemPurchase @event)
  {
    if (!_enabled.Value)
    {
      return HookResult.Continue;
    }

    var weaponName = @event.Weapon;
    if (string.IsNullOrEmpty(weaponName))
    {
      return HookResult.Continue;
    }

    // Normalize weapon name (event may not have weapon_ prefix)
    var normalizedName = weaponName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)
      ? weaponName
      : $"weapon_{weaponName}";

    var player = @event.UserIdPlayer;

    // Block helmet on pistol rounds when PistolHelmet is disabled
    if (normalizedName.Equals("item_assaultsuit", StringComparison.OrdinalIgnoreCase)
        || weaponName.Equals("item_assaultsuit", StringComparison.OrdinalIgnoreCase)
        || weaponName.Equals("assaultsuit", StringComparison.OrdinalIgnoreCase))
    {
      if (_allocation.CurrentRoundType == RoundType.Pistol && !_config.Config.Allocation.PistolHelmet)
      {
        if (player is not null && player.IsValid)
        {
          _core.Scheduler.NextTick(() =>
          {
            if (player is null || !player.IsValid) return;
            var pawn = player.Pawn;
            if (pawn is null || !pawn.IsValid) return;
            if (pawn.ItemServices is CCSPlayer_ItemServices svc)
            {
              svc.HasHelmet = false;
              svc.HasHelmetUpdated();
            }
          });
        }
        return HookResult.Continue;
      }
    }

    if (IsAlwaysAllowed(normalizedName))
    {
      return HookResult.Continue;
    }

    if (player is null || !player.IsValid)
    {
      return HookResult.Continue;
    }

    if (_allowedWeapons.Contains(normalizedName) || _allowedWeapons.Contains(weaponName))
    {
      // Game drops old weapon before event fires - schedule cleanup of dropped weapons near player
      var playerPos = player.Pawn?.AbsOrigin;
      if (playerPos.HasValue)
      {
        var pos = playerPos.Value;
        var purchaseSlot = GetWeaponSlot(normalizedName);
        _core.Scheduler.StopOnMapChange(_core.Scheduler.DelayBySeconds(0.1f, () => RemoveDroppedWeaponsNearPlayer(player, pos, purchaseSlot)));
      }

      // Save purchased weapon to preferences for next round of same type
      SavePurchasedWeapon(player, normalizedName);
      return HookResult.Continue;
    }

    // Weapon not allowed - block and remove
    var slot = GetWeaponSlot(normalizedName);
    var roundType = _allocation.CurrentRoundType ?? RoundType.FullBuy;

    _core.Scheduler.StopOnMapChange(_core.Scheduler.DelayBySeconds(0.1f, () =>
    {
      if (player is null || !player.IsValid) return;

      var pawn = player.Pawn;
      if (pawn is null || !pawn.IsValid) return;

      var weaponServices = pawn.WeaponServices;
      if (weaponServices is null) return;

      try
      {
        if (slot.HasValue)
        {
          weaponServices.RemoveWeaponBySlot(slot.Value);
        }
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Retakes: Failed to remove restricted weapon {Weapon}", normalizedName);
      }

      var loc = _core.Translation.GetPlayerLocalizer(player);
      var roundTypeKey = roundType switch
      {
        RoundType.Pistol => "round.type.pistol",
        RoundType.HalfBuy => "round.type.half_buy",
        _ => "round.type.full_buy"
      };
      _messages.Chat(player, loc["buy.restricted", GetWeaponDisplayName(normalizedName), loc[roundTypeKey]]);
    }));

    return HookResult.Handled;
  }

  private static readonly HashSet<string> PistolKeywords = new(StringComparer.OrdinalIgnoreCase)
  {
    "glock", "usp", "hkp2000", "p250", "fiveseven", "tec9", "cz75a", "deagle", "revolver", "elite"
  };

  private static readonly HashSet<string> PrimaryKeywords = new(StringComparer.OrdinalIgnoreCase)
  {
    "ak47", "m4a1", "awp", "aug", "sg556", "famas", "galilar",
    "ssg08", "scar20", "g3sg1",
    "mac10", "mp9", "mp7", "mp5sd", "ump45", "p90", "bizon",
    "nova", "xm1014", "sawedoff", "mag7",
    "negev", "m249"
  };

  private static readonly HashSet<string> AlwaysAllowedKeywords = new(StringComparer.OrdinalIgnoreCase)
  {
    "knife", "bayonet", "flashbang", "smokegrenade", "hegrenade", "molotov", "incgrenade", "decoy"
  };

  private static readonly HashSet<string> AlwaysAllowedExact = new(StringComparer.OrdinalIgnoreCase)
  {
    "weapon_c4", "weapon_taser", "weapon_knife", "weapon_knife_t",
    "weapon_flashbang", "weapon_smokegrenade", "weapon_hegrenade",
    "weapon_molotov", "weapon_incgrenade", "weapon_decoy"
  };

  private static readonly string[] PistolDesignerNames =
  {
    "weapon_glock", "weapon_usp_silencer", "weapon_hkp2000", "weapon_p250", "weapon_fiveseven",
    "weapon_tec9", "weapon_cz75a", "weapon_deagle", "weapon_revolver", "weapon_elite"
  };

  private static readonly string[] PrimaryDesignerNames =
  {
    "weapon_ak47", "weapon_m4a1", "weapon_m4a1_silencer", "weapon_awp", "weapon_aug", "weapon_sg556",
    "weapon_famas", "weapon_galilar", "weapon_mac10", "weapon_mp9", "weapon_mp7", "weapon_mp5sd",
    "weapon_ump45", "weapon_p90", "weapon_bizon", "weapon_ssg08", "weapon_scar20", "weapon_g3sg1",
    "weapon_nova", "weapon_xm1014", "weapon_sawedoff", "weapon_mag7", "weapon_negev", "weapon_m249"
  };

  private static gear_slot_t? GetWeaponSlot(string weaponName)
  {
    if (ExactWeaponInfo.TryGetValue(weaponName, out var info))
      return info.Slot;

    if (ContainsAny(weaponName, PistolKeywords))
      return gear_slot_t.GEAR_SLOT_PISTOL;

    if (ContainsAny(weaponName, PrimaryKeywords))
      return gear_slot_t.GEAR_SLOT_RIFLE;

    return null;
  }

  private static bool IsAlwaysAllowed(string weaponName)
  {
    if (AlwaysAllowedExact.Contains(weaponName)) return true;
    if (weaponName.StartsWith("item_", StringComparison.OrdinalIgnoreCase)) return true;
    if (ExactWeaponInfo.ContainsKey(weaponName)) return false;
    return ContainsAny(weaponName, AlwaysAllowedKeywords);
  }

  private static bool ContainsAny(string text, HashSet<string> keywords)
  {
    foreach (var keyword in keywords)
    {
      if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
        return true;
    }
    return false;
  }

  private static string GetWeaponDisplayName(string weaponName)
  {
    if (string.IsNullOrEmpty(weaponName)) return "Unknown";

    var name = weaponName.Replace("weapon_", "", StringComparison.OrdinalIgnoreCase);
    if (name.Length > 0)
    {
      name = char.ToUpper(name[0]) + name.Substring(1);
    }

    return name;
  }

  private void SavePurchasedWeapon(IPlayer? player, string weaponName)
  {
    if (player is null || !player.IsValid) return;

    var roundType = _allocation.CurrentRoundType ?? RoundType.FullBuy;
    var isCt = (Team)player.Controller.TeamNum == Team.CT;
    var isPistol = IsPistolWeapon(weaponName);

    try
    {
      if (roundType == RoundType.Pistol)
      {
        // Pistol round - save as pistol preference
        _prefs.SetPistolPrimary(player.SteamID, isCt, weaponName);
      }
      else if (isPistol)
      {
        // Bought a pistol on half/full buy - save as secondary
        if (roundType == RoundType.HalfBuy)
          _prefs.SetHalfBuySecondary(player.SteamID, isCt, weaponName);
        else
          _prefs.SetFullBuySecondary(player.SteamID, isCt, weaponName);
      }
      else
      {
        // Bought a primary weapon on half/full buy
        if (roundType == RoundType.HalfBuy)
          _prefs.SetHalfBuyPrimary(player.SteamID, isCt, weaponName);
        else
          _prefs.SetFullBuyPrimary(player.SteamID, isCt, weaponName);
      }

      _logger.LogPluginDebug("Retakes: Saved weapon preference {Weapon} for {RoundType} ({Slot}) steamId={SteamId}",
        weaponName, roundType, isPistol ? "secondary" : "primary", player.SteamID);
    }
    catch (Exception ex)
    {
      _logger.LogPluginWarning(ex, "Retakes: Failed to save weapon preference for steamId={SteamId}", player.SteamID);
    }
  }

  private static bool IsPistolWeapon(string weaponName) =>
    ExactWeaponInfo.TryGetValue(weaponName, out var info)
      ? info.Slot == gear_slot_t.GEAR_SLOT_PISTOL
      : ContainsAny(weaponName, PistolKeywords);

  private void RemoveDroppedWeaponsNearPlayer(IPlayer? player, Vector purchasePos, gear_slot_t? slot)
  {
    if (player is null || !player.IsValid) return;
    if (!slot.HasValue) return;

    try
    {
      // Find dropped weapons of the same slot type near the purchase position
      var designerNames = slot.Value == gear_slot_t.GEAR_SLOT_PISTOL
        ? PistolDesignerNames
        : PrimaryDesignerNames;

      foreach (var designerName in designerNames)
      {
        var weapons = _core.EntitySystem.GetAllEntitiesByDesignerName<CBasePlayerWeapon>(designerName);
        foreach (var weapon in weapons)
        {
          if (weapon is null || !weapon.IsValid) continue;

          // Check if weapon is dropped (no owner)
          var owner = weapon.OwnerEntity.Value;
          if (owner is not null && owner.IsValid) continue;

          // Check distance from purchase position
          var weaponPos = weapon.AbsOrigin;
          if (!weaponPos.HasValue) continue;

          var wPos = weaponPos.Value;
          var dx = wPos.X - purchasePos.X;
          var dy = wPos.Y - purchasePos.Y;
          var dz = wPos.Z - purchasePos.Z;
          var distSq = dx * dx + dy * dy + dz * dz;

          // Within 150 units of where player was standing
          if (distSq < 150 * 150)
          {
            weapon.Despawn();
            _logger.LogPluginDebug("Retakes: Removed dropped weapon {Weapon} near player", designerName);
            return; // Only remove one weapon per purchase
          }
        }
      }
    }
    catch (Exception ex)
    {
      _logger.LogPluginDebug(ex, "Retakes: Failed to remove dropped weapons");
    }
  }
}
