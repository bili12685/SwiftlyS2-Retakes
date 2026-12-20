using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using SwiftlyS2_Retakes.Configuration;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Models;
using SwiftlyS2_Retakes.Utils;

namespace SwiftlyS2_Retakes.Services;

public sealed class AllocationService : IAllocationService
{
  private readonly ISwiftlyCore _core;
  private readonly ILogger _logger;
  private readonly Random _random;
  private readonly IPlayerPreferencesService _prefs;
  private readonly IRetakesConfigService _config;

  public RoundType? CurrentRoundType { get; private set; }
  public bool InstantSwapEnabled => _instantSwap.Value;
  public bool IsAwpAllocationEnabled => _awpEnabled.Value && _awpPerTeam.Value > 0;
  public bool IsSsg08AllocationEnabled => _ssg08Enabled.Value && _ssg08PerTeam.Value > 0;
  public bool IsSsg08HalfBuyAllocationEnabled => _ssg08HalfEnabled.Value && _ssg08HalfPerTeam.Value > 0;

  private bool _stripWeaponsDisabled;

  private readonly IConVar<bool> _enabled;
  private readonly IConVar<string> _roundType;
  private readonly IConVar<int> _pistolPct;
  private readonly IConVar<int> _halfBuyPct;
  private readonly IConVar<int> _fullBuyPct;

  private readonly IConVar<bool> _awpEnabled;
  private readonly IConVar<int> _awpPerTeam;
  private readonly IConVar<bool> _awpAllowEveryone;
  private readonly IConVar<string> _awpAccessFlag;
  private readonly IConVar<int> _awpLowPlayersThreshold;
  private readonly IConVar<int> _awpLowPlayersChance;
  private readonly IConVar<int> _awpLowPlayersVipChance;

  private readonly IConVar<bool> _ssg08Enabled;
  private readonly IConVar<int> _ssg08PerTeam;
  private readonly IConVar<bool> _ssg08AllowEveryone;

  private readonly IConVar<bool> _ssg08HalfEnabled;
  private readonly IConVar<int> _ssg08HalfPerTeam;
  private readonly IConVar<bool> _ssg08HalfAllowEveryone;

  private readonly IConVar<string> _awpPriorityFlag;
  private readonly IConVar<int> _awpPriorityPct;

  private readonly IConVar<bool> _instantSwap;
  private readonly IConVar<bool> _stripWeapons;
  private readonly IConVar<bool> _givePistolOnRifleRounds;
  private readonly IConVar<bool> _stripRemove;
  private readonly IRetakesStateService _state;
  private readonly IDamageReportService _damageReport;
  private readonly IPerformanceMonitorService _perf;

  public AllocationService(ISwiftlyCore core, ILogger logger, Random random, IPlayerPreferencesService prefs, IRetakesConfigService config, IRetakesStateService state, IDamageReportService damageReport, IPerformanceMonitorService perf)
  {
    _core = core;
    _logger = logger;
    _random = random;
    _prefs = prefs;
    _config = config;
    _state = state;
    _damageReport = damageReport;
    _perf = perf;

    _enabled = core.ConVar.CreateOrFind("retakes_allocation_enabled", "Enable weapon allocation", true);
    _roundType = core.ConVar.CreateOrFind("retakes_round_type", "Round type: random|pistol|half|full|sequence", "random");

    _pistolPct = core.ConVar.CreateOrFind("retakes_round_type_pct_pistol", "Random round type pct: pistol", 20, 0, 100);
    _halfBuyPct = core.ConVar.CreateOrFind("retakes_round_type_pct_half", "Random round type pct: half", 30, 0, 100);
    _fullBuyPct = core.ConVar.CreateOrFind("retakes_round_type_pct_full", "Random round type pct: full", 50, 0, 100);

    _awpEnabled = core.ConVar.CreateOrFind("retakes_allocation_awp_enabled", "Enable AWP preference allocation on FullBuy", true);
    _awpPerTeam = core.ConVar.CreateOrFind("retakes_allocation_awp_per_team", "Number of AWPs per team on FullBuy", 1, 0, 5);
    _awpAllowEveryone = core.ConVar.CreateOrFind("retakes_allocation_awp_allow_everyone", "Authorise every player for AWP (each player still needs their own !awp preference on)", false);
    _awpAccessFlag = core.ConVar.CreateOrFind("retakes_allocation_awp_access_flag", "Permission required for AWP when awp_allow_everyone is 0 (empty = fall back to the queue VIP flag, then to no gate)", "");
    _awpLowPlayersThreshold = core.ConVar.CreateOrFind("retakes_allocation_awp_low_players_threshold", "Number of players on a team to consider 'low population'", 4, 0, 64);
    _awpLowPlayersChance = core.ConVar.CreateOrFind("retakes_allocation_awp_low_players_chance", "Chance (0-100) to allocate AWP when player count is low", 50, 0, 100);
    _awpLowPlayersVipChance = core.ConVar.CreateOrFind("retakes_allocation_awp_low_players_vip_chance", "Chance (0-100) to allocate AWP when player count is low and an eligible VIP is present", 60, 0, 100);

    _ssg08Enabled = core.ConVar.CreateOrFind("retakes_allocation_ssg08_enabled", "Enable SSG08 preference allocation on FullBuy", true);
    _ssg08PerTeam = core.ConVar.CreateOrFind("retakes_allocation_ssg08_per_team", "Number of SSG08s per team on FullBuy", 0, 0, 5);
    _ssg08AllowEveryone = core.ConVar.CreateOrFind("retakes_allocation_ssg08_allow_everyone", "Ignore player preference and allow everyone to receive SSG08", false);

    _ssg08HalfEnabled = core.ConVar.CreateOrFind("retakes_allocation_ssg08_half_enabled", "Enable SSG08 preference allocation on HalfBuy", true);
    _ssg08HalfPerTeam = core.ConVar.CreateOrFind("retakes_allocation_ssg08_half_per_team", "Number of SSG08s per team on HalfBuy", 0, 0, 5);
    _ssg08HalfAllowEveryone = core.ConVar.CreateOrFind("retakes_allocation_ssg08_half_allow_everyone", "Ignore player preference and allow everyone to receive SSG08 on HalfBuy", false);

    _awpPriorityFlag = core.ConVar.CreateOrFind("retakes_allocation_awp_priority_flag", "Permission flag eligible for AWP priority (empty=disabled)", "");
    _awpPriorityPct = core.ConVar.CreateOrFind("retakes_allocation_awp_priority_pct", "Chance (0-100) to pick a priority player for each AWP slot", 0, 0, 100);

    _instantSwap = core.ConVar.CreateOrFind("retakes_allocation_instant_swap", "Instantly swap weapons when player changes preference mid-round", true);
    _stripWeapons = core.ConVar.CreateOrFind("retakes_allocation_strip_weapons", "Drop existing weapons before giving loadout (prevents duplicates)", true);
    _givePistolOnRifleRounds = core.ConVar.CreateOrFind("retakes_allocation_give_pistol_on_rifle_rounds", "Give a configured pistol on half/full buy rounds", true);
    _stripRemove = core.ConVar.CreateOrFind("retakes_allocation_strip_remove", "Remove weapons instead of dropping them (recommended; keeps ground clean)", true);
  }

  public RoundType SelectRoundType()
  {
    var mode = (_roundType.Value ?? string.Empty).Trim();
    if (mode.Equals("pistol", StringComparison.OrdinalIgnoreCase) || mode.Equals("p", StringComparison.OrdinalIgnoreCase)) return RoundType.Pistol;
    if (mode.Equals("half", StringComparison.OrdinalIgnoreCase) || mode.Equals("halfbuy", StringComparison.OrdinalIgnoreCase) || mode.Equals("h", StringComparison.OrdinalIgnoreCase)) return RoundType.HalfBuy;
    if (mode.Equals("full", StringComparison.OrdinalIgnoreCase) || mode.Equals("fullbuy", StringComparison.OrdinalIgnoreCase) || mode.Equals("f", StringComparison.OrdinalIgnoreCase)) return RoundType.FullBuy;

    if (mode.Equals("sequence", StringComparison.OrdinalIgnoreCase))
      return SelectRoundTypeFromSequence();

    var pistol = Math.Clamp(_pistolPct.Value, 0, 100);
    var half = Math.Clamp(_halfBuyPct.Value, 0, 100);
    var full = Math.Clamp(_fullBuyPct.Value, 0, 100);

    var total = pistol + half + full;
    if (total <= 0) return RoundType.FullBuy;

    var roll = _random.Next(0, total);
    if (roll < pistol) return RoundType.Pistol;
    if (roll < pistol + half) return RoundType.HalfBuy;
    return RoundType.FullBuy;
  }

  private RoundType SelectRoundTypeFromSequence()
  {
    var sequence = _config.Config.Allocation.RoundTypeSequence;
    if (sequence is not { Count: > 0 }) return RoundType.FullBuy;

    // Use actual game scores instead of internal counter — scores reflect completed rounds,
    // so current round = completed + 1. This stays accurate after mp_restartgame resets.
    var matchData = _core.Game.MatchData;
    var roundNumber = Math.Max(1, matchData.CTScoreTotal + matchData.TerroristScoreTotal + 1);
    var cumulative = 0;
    for (var i = 0; i < sequence.Count; i++)
    {
      cumulative += Math.Max(1, sequence[i].Count);
      if (roundNumber <= cumulative)
        return ParseRoundType(sequence[i].Type);
    }

    // Beyond the total — stay on the last entry's type.
    return ParseRoundType(sequence[^1].Type);
  }

  private static RoundType ParseRoundType(string? type)
  {
    if (type is null) return RoundType.FullBuy;
    if (type.Equals("pistol", StringComparison.OrdinalIgnoreCase) || type.Equals("p", StringComparison.OrdinalIgnoreCase)) return RoundType.Pistol;
    if (type.Equals("half", StringComparison.OrdinalIgnoreCase) || type.Equals("halfbuy", StringComparison.OrdinalIgnoreCase) || type.Equals("h", StringComparison.OrdinalIgnoreCase)) return RoundType.HalfBuy;
    if (type.Equals("full", StringComparison.OrdinalIgnoreCase) || type.Equals("fullbuy", StringComparison.OrdinalIgnoreCase) || type.Equals("f", StringComparison.OrdinalIgnoreCase)) return RoundType.FullBuy;
    return RoundType.FullBuy;
  }

  public void PreSelectRoundType()
  {
    CurrentRoundType = SelectRoundType();
  }

  public void AllocateForCurrentPlayers(IPawnLifecycleService pawnLifecycle)
  {
    if (CurrentRoundType is null)
    {
      PreSelectRoundType();
    }

    var roundType = CurrentRoundType!.Value;

    if (!_enabled.Value) return;

    var players = new List<IPlayer>();
    var ct = new List<IPlayer>();
    var t = new List<IPlayer>();
    var humanCt = new List<IPlayer>();
    var humanT = new List<IPlayer>();

    foreach (var p in _core.PlayerManager.GetAllPlayers())
    {
      if (p is null || !p.IsValid) continue;
      var team = (Team)p.Controller.TeamNum;
      if (team == Team.CT)
      {
        players.Add(p);
        ct.Add(p);
        if (PlayerUtil.IsHuman(p)) humanCt.Add(p);
      }
      else if (team == Team.T)
      {
        players.Add(p);
        t.Add(p);
        if (PlayerUtil.IsHuman(p)) humanT.Add(p);
      }
    }

    var awpReceivers = new HashSet<ulong>();
    var ssg08Receivers = new HashSet<ulong>();
    if (roundType == RoundType.FullBuy && _awpEnabled.Value)
    {
      foreach (var steamId in PickAwpReceivers(humanCt)) awpReceivers.Add(steamId);
      foreach (var steamId in PickAwpReceivers(humanT)) awpReceivers.Add(steamId);
    }

    if (roundType == RoundType.FullBuy && _ssg08Enabled.Value)
    {
      foreach (var steamId in PickSsg08Receivers(humanCt, awpReceivers)) ssg08Receivers.Add(steamId);
      foreach (var steamId in PickSsg08Receivers(humanT, awpReceivers)) ssg08Receivers.Add(steamId);
    }

    if (roundType == RoundType.HalfBuy && _ssg08HalfEnabled.Value)
    {
      foreach (var steamId in PickSsg08HalfBuyReceivers(humanCt)) ssg08Receivers.Add(steamId);
      foreach (var steamId in PickSsg08HalfBuyReceivers(humanT)) ssg08Receivers.Add(steamId);
    }

    var pistolDefuserSlot = -1;
    if (roundType == RoundType.Pistol && humanCt.Count > 0)
    {
      pistolDefuserSlot = humanCt[_random.Next(humanCt.Count)].Slot;
    }

    // Pre-resolve team weapon pools once for this round instead of merging per player.
    var ctPistols = _config.Config.Weapons.GetPistols(isCt: true);
    var tPistols = _config.Config.Weapons.GetPistols(isCt: false);
    var ctPrimary = roundType == RoundType.Pistol ? ctPistols : GetAllowedPrimaryWeapons(roundType, Team.CT, ctPistols);
    var tPrimary = roundType == RoundType.Pistol ? tPistols : GetAllowedPrimaryWeapons(roundType, Team.T, tPistols);

    // Pre-compute dynamic grenade assignments (requires full team lists, so done here)
    // and fixed-mode capped grenade lists once per round.
    var grenadeCfg = _config.Config.Grenades;
    var grenadeAllocType = (grenadeCfg.AllocationType ?? "random").Trim();
    var grenadeAssignments = ComputeDynamicGrenadeAssignments(ct, t, roundType, grenadeAllocType);

    IReadOnlyList<string>? ctFixedGrenades = null;
    IReadOnlyList<string>? tFixedGrenades = null;
    if (grenadeAllocType.Equals("fixed", StringComparison.OrdinalIgnoreCase))
    {
      var roundGrenadeCfg = GetRoundGrenadeConfig(roundType, grenadeCfg);
      ctFixedGrenades = ApplyMaxPerGrenade(roundGrenadeCfg.Ct.Fixed, grenadeCfg.MaxPerGrenade);
      tFixedGrenades = ApplyMaxPerGrenade(roundGrenadeCfg.T.Fixed, grenadeCfg.MaxPerGrenade);
    }

    foreach (var p in players)
    {
      pawnLifecycle.WhenPawnReady(p, _ =>
      {
        // Defer loadout to NextWorldUpdate so it runs AFTER the spawn teleport
        // scheduled by PlayerEventHandlers.OnPlayerSpawnPost (also NextWorldUpdate,
        // queued earlier — FIFO guarantees teleport runs first). Otherwise items
        // like item_defuser are created at the engine's default spawn position and
        // get left behind when the player teleports to the retake spawn.
        _core.Scheduler.NextWorldUpdate(() =>
        {
          if (p is null || !p.IsValid) return;
          try
          {
            GiveLoadout(p, roundType, pistolDefuserSlot, awpReceivers, ssg08Receivers, grenadeAllocType, grenadeAssignments, ctFixedGrenades, tFixedGrenades, ctPrimary, tPrimary, ctPistols, tPistols);

            // After loadout is given, schedule a delayed helmet strip for pistol rounds.
            // The engine may re-apply helmet after our GiveItem calls, so we need to
            // strip it on the next tick to ensure it sticks.
            if (roundType == RoundType.Pistol && !_config.Config.Allocation.PistolHelmet)
            {
              _core.Scheduler.NextTick(() =>
              {
                if (p is null || !p.IsValid) return;
                var pawn = p.Pawn;
                if (pawn is null || !pawn.IsValid) return;
                if (pawn.ItemServices is CCSPlayer_ItemServices svc && svc.HasHelmet)
                {
                  svc.HasHelmet = false;
                  svc.HasHelmetUpdated();
                }
              });
            }
          }
          catch (Exception ex)
          {
            _logger.LogError(ex, "Retakes: allocation failed for slot={Slot}", p.Slot);
          }
        });
      });
    }
  }

  private void GiveLoadout(
    IPlayer player,
    RoundType roundType,
    int pistolDefuserSlot,
    HashSet<ulong> awpReceivers,
    HashSet<ulong> ssg08Receivers,
    string grenadeAllocType,
    IReadOnlyDictionary<ulong, List<string>> grenadeAssignments,
    IReadOnlyList<string>? ctFixedGrenades,
    IReadOnlyList<string>? tFixedGrenades,
    IReadOnlyList<string> ctPrimary,
    IReadOnlyList<string> tPrimary,
    IReadOnlyList<string> ctPistols,
    IReadOnlyList<string> tPistols)
  {
    var perfOn = _perf.IsEnabled;
    var t0 = perfOn ? Stopwatch.GetTimestamp() : 0L;

    var pawn = player.Pawn;
    if (pawn is null || !pawn.IsValid) return;

    var itemServices = pawn.ItemServices;
    if (itemServices is null) return;

    var team = (Team)player.Controller.TeamNum;
    var isCt = team == Team.CT;
    var allowedPrimary = isCt ? ctPrimary : tPrimary;
    var allowedPistols = isCt ? ctPistols : tPistols;
    var isHuman = PlayerUtil.IsHuman(player);

    var tStrip0 = perfOn ? Stopwatch.GetTimestamp() : 0L;
    if (_stripWeapons.Value && !_stripWeaponsDisabled)
    {
      TryStripWeapons(pawn);
    }
    var stripMs = perfOn ? (Stopwatch.GetTimestamp() - tStrip0) * 1000.0 / Stopwatch.Frequency : 0.0;

    var tGiveStart = perfOn ? Stopwatch.GetTimestamp() : 0L;
    if (roundType == RoundType.Pistol && !_config.Config.Allocation.PistolHelmet)
    {
      itemServices.GiveItem("item_kevlar");
      if (itemServices is CCSPlayer_ItemServices csItemServices)
      {
        csItemServices.HasHelmet = false;
        csItemServices.HasHelmetUpdated();
      }
    }
    else
    {
      itemServices.GiveItem("item_assaultsuit");
    }

    if (isCt)
    {
      if (roundType != RoundType.Pistol || player.Slot == pistolDefuserSlot)
      {
        if (!player.Controller.PawnHasDefuser)
        {
          itemServices.GiveItem("item_defuser");
        }
      }
    }

    // Read HalfBuy/FullBuy weapon pack once per human player instead of once for primary and again for secondary.
    var tPrefs0 = perfOn ? Stopwatch.GetTimestamp() : 0L;
    (string? Primary, string? Secondary)? buyPack = null;
    if (isHuman && (roundType == RoundType.HalfBuy || roundType == RoundType.FullBuy))
    {
      buyPack = roundType == RoundType.FullBuy
        ? _prefs.GetFullBuyPack(player.SteamID, isCt)
        : _prefs.GetHalfBuyPack(player.SteamID, isCt);
    }

    string? primary;
    if (roundType == RoundType.FullBuy && awpReceivers.Contains(player.SteamID))
    {
      primary = "weapon_awp";
    }
    else if (roundType == RoundType.FullBuy && ssg08Receivers.Contains(player.SteamID))
    {
      primary = "weapon_ssg08";
    }
    else if (roundType == RoundType.HalfBuy && ssg08Receivers.Contains(player.SteamID))
    {
      primary = "weapon_ssg08";
    }
    else if (isHuman)
    {
      primary = SelectPrimary(team, roundType, player.SteamID, allowedPrimary, buyPack);
    }
    else
    {
      primary = allowedPrimary.Count == 0 ? null : allowedPrimary[_random.Next(allowedPrimary.Count)];
    }
    var prefsMs = perfOn ? (Stopwatch.GetTimestamp() - tPrefs0) * 1000.0 / Stopwatch.Frequency : 0.0;

    if (primary is not null)
    {
      itemServices.GiveItem(primary);
    }

    if (roundType != RoundType.Pistol && _givePistolOnRifleRounds.Value)
    {
      string? secondary;
      if (isHuman)
      {
        secondary = SelectSecondary(team, roundType, allowedPistols, buyPack);
      }
      else
      {
        secondary = allowedPistols.Count == 0 ? null : allowedPistols[_random.Next(allowedPistols.Count)];
      }

      if (secondary is not null)
      {
        itemServices.GiveItem(secondary);
      }
    }

    foreach (var nade in SelectGrenades(team, roundType, player.SteamID, grenadeAllocType, grenadeAssignments, ctFixedGrenades, tFixedGrenades))
    {
      itemServices.GiveItem(nade);
    }

    if (perfOn)
    {
      var now = Stopwatch.GetTimestamp();
      var totalMs = (now - t0) * 1000.0 / Stopwatch.Frequency;
      var giveMs = Math.Max(0.0, (now - tGiveStart) * 1000.0 / Stopwatch.Frequency - prefsMs);
      _perf.RecordLoadout(player.Slot, totalMs, stripMs, prefsMs, giveMs);
    }
  }

  private void TryStripWeapons(CBasePlayerPawn pawn)
  {
    try
    {
      var weaponServices = pawn.WeaponServices;
      if (weaponServices is null) return;

      // Preserve knife (including custom knives) and avoid touching C4.
      // Use slot-based APIs so we don't have to read ref-return MyWeapons directly (binary mismatch risk).
      if (_stripRemove.Value)
      {
        weaponServices.RemoveWeaponBySlot(gear_slot_t.GEAR_SLOT_RIFLE);
        weaponServices.RemoveWeaponBySlot(gear_slot_t.GEAR_SLOT_PISTOL);
        weaponServices.RemoveWeaponBySlot(gear_slot_t.GEAR_SLOT_GRENADES);
      }
      else
      {
        weaponServices.DropWeaponBySlot(gear_slot_t.GEAR_SLOT_RIFLE);
        weaponServices.DropWeaponBySlot(gear_slot_t.GEAR_SLOT_PISTOL);
        weaponServices.DropWeaponBySlot(gear_slot_t.GEAR_SLOT_GRENADES);
      }
    }
    catch (Exception ex)
    {
      _stripWeaponsDisabled = true;
      _logger.LogError(ex, "Retakes: weapon strip failed; disabling stripping for this session (set retakes_allocation_strip_weapons 0 to silence)");
    }
  }

  private static bool IsKnifeDesignerName(string designerName)
  {
    // Covers weapon_knife, weapon_knife_t, and most custom knife names.
    if (designerName.Contains("knife", StringComparison.OrdinalIgnoreCase)) return true;
    if (designerName.Contains("bayonet", StringComparison.OrdinalIgnoreCase)) return true;
    return false;
  }

  private string? SelectPrimary(Team team, RoundType roundType, ulong steamId, IReadOnlyList<string> allowed, (string? Primary, string? Secondary)? buyPack)
  {
    if (roundType == RoundType.Pistol)
    {
      var preferred = _prefs.GetPistolPrimary(steamId, team == Team.CT);
      var configuredDefault = GetConfiguredDefaultPrimary(team, roundType);
      return PreferOrDefaultOrRandom(preferred, configuredDefault, allowed);
    }

    var configuredBuyDefault = GetConfiguredDefaultPrimary(team, roundType);
    return PreferOrDefaultOrRandom(buyPack?.Primary, configuredBuyDefault, allowed);
  }

  private string? SelectSecondary(Team team, RoundType roundType, IReadOnlyList<string> allowed, (string? Primary, string? Secondary)? buyPack)
  {
    if (roundType == RoundType.HalfBuy || roundType == RoundType.FullBuy)
    {
      var configuredDefault = GetConfiguredDefaultSecondary(team, roundType);
      return PreferOrDefaultOrRandom(buyPack?.Secondary, configuredDefault, allowed);
    }

    return null;
  }

  private string? GetConfiguredDefaultPrimary(Team team, RoundType roundType)
  {
    var defaults = roundType switch
    {
      RoundType.Pistol => _config.Config.Weapons.Defaults.Pistol,
      RoundType.HalfBuy => _config.Config.Weapons.Defaults.HalfBuy,
      RoundType.FullBuy => _config.Config.Weapons.Defaults.FullBuy,
      _ => null,
    };

    return defaults is null ? null : ResolveSelection(defaults.Primary, team);
  }

  private string? GetConfiguredDefaultSecondary(Team team, RoundType roundType)
  {
    var defaults = roundType switch
    {
      RoundType.HalfBuy => _config.Config.Weapons.Defaults.HalfBuy,
      RoundType.FullBuy => _config.Config.Weapons.Defaults.FullBuy,
      _ => null,
    };

    return defaults is null ? null : ResolveSelection(defaults.Secondary, team);
  }

  private static string? ResolveSelection(DefaultWeaponSelectionConfig selection, Team team)
  {
    if (team == Team.CT && !string.IsNullOrWhiteSpace(selection.Ct))
      return selection.Ct;

    if (team == Team.T && !string.IsNullOrWhiteSpace(selection.T))
      return selection.T;

    return null;
  }

  private IReadOnlyList<string> GetAllowedPrimaryWeapons(RoundType roundType, Team team, IReadOnlyList<string> fallbackPistols)
  {
    RoundWeaponsConfig? roundCfg = roundType switch
    {
      RoundType.HalfBuy => _config.Config.Weapons.HalfBuy,
      RoundType.FullBuy => _config.Config.Weapons.FullBuy,
      _ => null,
    };

    if (roundCfg is null) return fallbackPistols;

    // All is added to the team's own list rather than only standing in for it, matching
    // how pistols resolve. An empty result falls back to the pistol list, which is what
    // GetPistols already does when every bucket is empty.
    var combined = roundCfg.ForTeam(team == Team.CT);
    return combined.Count > 0 ? combined : fallbackPistols;
  }

  private string? _cachedAwpFlagRaw;
  private string? _cachedQueueFlagRaw;
  private string[] _cachedAwpAccessFlags = Array.Empty<string>();
  private bool _awpAccessFlagsCached;

  public bool IsAuthorisedForAwp(ulong steamId)
  {
    if (_awpAllowEveryone.Value) return true;

    var flags = ResolveAwpAccessFlags();
    if (flags.Length == 0) return true;

    foreach (var flag in flags)
    {
      try
      {
        if (_core.Permission.PlayerHasPermission(steamId, flag)) return true;
      }
      catch
      {
        // A permission backend failure must not silently hand out AWPs, so treat
        // a failed lookup as "not authorised" rather than aborting the loop.
      }
    }

    return false;
  }

  /// <summary>
  /// Permissions that grant AWP access. An explicitly configured flag wins;
  /// otherwise the queue's VIP flag is reused so a server that already set up VIP
  /// for the queue does not have to define a second permission for AWP. An empty
  /// result means no gate — everyone is authorised.
  /// </summary>
  private string[] ResolveAwpAccessFlags()
  {
    var awpRaw = _awpAccessFlag.Value;
    var queueRaw = _config.Config.Queue.QueuePriorityFlags;

    if (_awpAccessFlagsCached &&
        string.Equals(awpRaw, _cachedAwpFlagRaw, StringComparison.Ordinal) &&
        string.Equals(queueRaw, _cachedQueueFlagRaw, StringComparison.Ordinal))
    {
      return _cachedAwpAccessFlags;
    }

    _cachedAwpFlagRaw = awpRaw;
    _cachedQueueFlagRaw = queueRaw;

    var configured = (awpRaw ?? string.Empty).Trim();
    if (configured.Length == 0)
    {
      configured = (queueRaw ?? string.Empty).Trim();
    }

    _cachedAwpAccessFlags = configured.Length == 0
      ? Array.Empty<string>()
      : configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    _awpAccessFlagsCached = true;

    return _cachedAwpAccessFlags;
  }

  private IEnumerable<ulong> PickAwpReceivers(List<IPlayer> players)
  {
    var perTeam = Math.Clamp(_awpPerTeam.Value, 0, 10);
    if (perTeam <= 0 || players.Count == 0) return Array.Empty<ulong>();

    var lowThreshold = Math.Clamp(_awpLowPlayersThreshold.Value, 0, 64);
    var lowChance = Math.Clamp(_awpLowPlayersChance.Value, 0, 100);
    var lowVipChance = Math.Clamp(_awpLowPlayersVipChance.Value, 0, 100);
    var requiredFlag = (_awpPriorityFlag.Value ?? string.Empty).Trim();

    if (players.Count <= lowThreshold)
    {
      var vipEligible = false;
      if (!string.IsNullOrWhiteSpace(requiredFlag))
      {
        foreach (var p in players)
        {
          if (!_prefs.WantsAwpPriority(p.SteamID)) continue;
          try
          {
            if (_core.Permission.PlayerHasPermission(p.SteamID, requiredFlag))
            {
              vipEligible = true;
              break;
            }
          }
          catch
          {
            // ignore
          }
        }
      }

      var chance = vipEligible ? lowVipChance : lowChance;
      if (_random.Next(0, 100) >= chance)
      {
        return Array.Empty<ulong>();
      }
    }

    // Two independent conditions, both required:
    //   1. the player wants an AWP (their own !awp preference), and
    //   2. the player is authorised to have one.
    // AwpAllowEveryone widens *who is allowed* (condition 2); it must never
    // override what an individual player asked for. Previously it replaced the
    // preference filter outright, which made !awp impossible to turn off on any
    // server that had it enabled.
    var pool = new List<IPlayer>(players.Count);
    for (var i = 0; i < players.Count; i++)
    {
      var p = players[i];
      if (_prefs.WantsAwp(p.SteamID) && IsAuthorisedForAwp(p.SteamID))
      {
        pool.Add(p);
      }
    }

    if (pool.Count == 0) return Array.Empty<ulong>();

    if (pool.Count <= perTeam)
    {
      var allIds = new List<ulong>(pool.Count);
      for (var i = 0; i < pool.Count; i++) allIds.Add(pool[i].SteamID);
      return allIds;
    }

    var selected = new List<ulong>(perTeam);
    var pct = Math.Clamp(_awpPriorityPct.Value, 0, 100);

    List<IPlayer>? priorityPool = null;
    if (!string.IsNullOrWhiteSpace(requiredFlag) && pct > 0)
    {
      priorityPool = new List<IPlayer>(pool.Count);
      for (var i = 0; i < pool.Count; i++)
      {
        var p = pool[i];
        if (!_prefs.WantsAwpPriority(p.SteamID)) continue;
        try
        {
          if (_core.Permission.PlayerHasPermission(p.SteamID, requiredFlag))
          {
            priorityPool.Add(p);
          }
        }
        catch
        {
          // ignore
        }
      }
    }

    for (var i = 0; i < perTeam && pool.Count > 0; i++)
    {
      var usePriority = priorityPool is not null && priorityPool.Count > 0 && _random.Next(0, 100) < pct;
      var source = usePriority ? priorityPool! : pool;

      var idx = _random.Next(source.Count);
      var picked = source[idx];
      var pickedId = picked.SteamID;
      selected.Add(pickedId);

      pool.RemoveAll(p => p.SteamID == pickedId);
      priorityPool?.RemoveAll(p => p.SteamID == pickedId);
    }

    return selected;
  }

  private IEnumerable<ulong> PickSsg08Receivers(List<IPlayer> players, HashSet<ulong> excluded)
  {
    var perTeam = Math.Clamp(_ssg08PerTeam.Value, 0, 10);
    if (perTeam <= 0 || players.Count == 0) return Array.Empty<ulong>();

    // KNOWN ISSUE (deliberately left as-is for now): Ssg08AllowEveryone replaces
    // the preference filter instead of widening it, so setting it to 1 makes
    // !scout / !ssg08 impossible to turn off — the same defect that was fixed for
    // AWP above. There is also no access-flag gate here. Fix both the same way as
    // AWP (preference always required + IsAuthorisedForSsg08) if this ever gets
    // enabled in practice; Ssg08PerTeam defaults to 0, which is why it is latent.
    var allowEveryone = _ssg08AllowEveryone.Value;
    var pool = new List<IPlayer>(players.Count);
    for (var i = 0; i < players.Count; i++)
    {
      var p = players[i];
      if (excluded.Contains(p.SteamID)) continue;
      if (allowEveryone || _prefs.WantsSsg08(p.SteamID))
      {
        pool.Add(p);
      }
    }

    if (pool.Count == 0) return Array.Empty<ulong>();
    if (pool.Count <= perTeam)
    {
      var allIds = new List<ulong>(pool.Count);
      for (var i = 0; i < pool.Count; i++) allIds.Add(pool[i].SteamID);
      return allIds;
    }

    var selected = new List<ulong>(perTeam);
    for (var i = 0; i < perTeam && pool.Count > 0; i++)
    {
      var idx = _random.Next(pool.Count);
      selected.Add(pool[idx].SteamID);
      pool.RemoveAt(idx);
    }

    return selected;
  }

  private IEnumerable<ulong> PickSsg08HalfBuyReceivers(List<IPlayer> players)
  {
    var perTeam = Math.Clamp(_ssg08HalfPerTeam.Value, 0, 10);
    if (perTeam <= 0 || players.Count == 0) return Array.Empty<ulong>();

    // KNOWN ISSUE: see the note on PickSsg08Receivers above — same latent defect,
    // same reason for leaving it (Ssg08HalfPerTeam defaults to 0).
    var allowEveryone = _ssg08HalfAllowEveryone.Value;
    var pool = new List<IPlayer>(players.Count);
    for (var i = 0; i < players.Count; i++)
    {
      var p = players[i];
      if (allowEveryone || _prefs.WantsSsg08HalfBuy(p.SteamID))
      {
        pool.Add(p);
      }
    }

    if (pool.Count == 0) return Array.Empty<ulong>();
    if (pool.Count <= perTeam)
    {
      var allIds = new List<ulong>(pool.Count);
      for (var i = 0; i < pool.Count; i++) allIds.Add(pool[i].SteamID);
      return allIds;
    }

    var selected = new List<ulong>(perTeam);
    for (var i = 0; i < perTeam && pool.Count > 0; i++)
    {
      var idx = _random.Next(pool.Count);
      selected.Add(pool[idx].SteamID);
      pool.RemoveAt(idx);
    }

    return selected;
  }

  private string? PreferOrDefaultOrRandom(string? preferred, string? configuredDefault, IReadOnlyList<string> allowed)
  {
    if (!string.IsNullOrWhiteSpace(preferred) && IsAllowed(preferred, allowed))
    {
      return preferred;
    }

    if (!string.IsNullOrWhiteSpace(configuredDefault) && IsAllowed(configuredDefault, allowed))
    {
      return configuredDefault;
    }

    return allowed.Count == 0 ? null : allowed[_random.Next(allowed.Count)];
  }

  private static bool IsAllowed(string weapon, IReadOnlyList<string> allowed)
  {
    for (var i = 0; i < allowed.Count; i++)
    {
      if (string.Equals(allowed[i], weapon, StringComparison.OrdinalIgnoreCase)) return true;
    }

    return false;
  }

  private static readonly IReadOnlyDictionary<ulong, List<string>> EmptyGrenadeAssignments =
    new Dictionary<ulong, List<string>>();

  private IReadOnlyDictionary<ulong, List<string>> ComputeDynamicGrenadeAssignments(
    List<IPlayer> ct, List<IPlayer> t, RoundType roundType, string allocType)
  {
    if (!allocType.Equals("dynamic", StringComparison.OrdinalIgnoreCase))
      return EmptyGrenadeAssignments;

    var cfg = _config.Config.Grenades;
    var assignments = new Dictionary<ulong, List<string>>();
    var roundCfg = GetRoundGrenadeConfig(roundType, cfg);
    var minDmg = Math.Max(0, cfg.DynamicMinDamage);
    var maxPerPlayer = cfg.DynamicMaxPerPlayer;
    var topFraction = Math.Clamp(cfg.DynamicTopFraction, 0f, 1f);
    var maxPerGrenade = cfg.MaxPerGrenade;

    AssignDynamicGrenadesForTeam(t, roundCfg.T.DynamicPool, minDmg, maxPerPlayer, topFraction, cfg.DynamicUseCumulativeScore, maxPerGrenade, assignments);
    AssignDynamicGrenadesForTeam(ct, roundCfg.Ct.DynamicPool, minDmg, maxPerPlayer, topFraction, cfg.DynamicUseCumulativeScore, maxPerGrenade, assignments);

    return assignments;
  }

  private void AssignDynamicGrenadesForTeam(
    List<IPlayer> players,
    List<string> pool,
    int minDmg,
    int maxPerPlayer,
    float topFraction,
    bool useCumulativeScore,
    IReadOnlyDictionary<string, int> maxPerGrenade,
    Dictionary<ulong, List<string>> assignments)
  {
    if (pool.Count == 0) return;

    // Filter to players who dealt at least minDmg last round, then sort by priority descending.
    var eligible = players
      .Select(p => (
        Player: p,
        LastDmg: _damageReport.GetLastRoundDamage(p.SteamID),
        Score: useCumulativeScore ? _damageReport.GetPlayerScore(p.SteamID) : 0f))
      .Where(x => x.LastDmg >= minDmg)
      .OrderByDescending(x => useCumulativeScore ? (double)x.Score : x.LastDmg)
      .Select(x => x.Player)
      .ToList();

    // Apply TopFraction cap: only allow the top fraction of performers to receive grenades.
    // Round up so that e.g. 1 out of 1 eligible is always included.
    if (topFraction < 1f && eligible.Count > 0)
    {
      var cap = Math.Max(1, (int)Math.Ceiling(eligible.Count * topFraction));
      if (eligible.Count > cap)
        eligible.RemoveRange(cap, eligible.Count - cap);
    }

    if (eligible.Count == 0) return;

    // Shuffle a copy of the pool so the prefix doesn't always win when MaxPerPlayer/MaxPerGrenade
    // caps prevent the full pool from being distributed.
    var shuffledPool = new List<string>(pool);
    for (var i = shuffledPool.Count - 1; i > 0; i--)
    {
      var j = _random.Next(i + 1);
      (shuffledPool[i], shuffledPool[j]) = (shuffledPool[j], shuffledPool[i]);
    }

    // Distribute pool items round-robin across eligible players (highest priority first).
    var totalCounts = new Dictionary<ulong, int>(eligible.Count);
    // grenade type -> (steamId -> count)
    var grenadeCounts = new Dictionary<string, Dictionary<ulong, int>>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < shuffledPool.Count; i++)
    {
      var grenade = shuffledPool[i];

      // Find the next eligible player who hasn't hit the per-player cap or the per-grenade cap.
      IPlayer? recipient = null;
      for (var attempt = 0; attempt < eligible.Count; attempt++)
      {
        var candidate = eligible[(i + attempt) % eligible.Count];
        var sid = candidate.SteamID;

        totalCounts.TryGetValue(sid, out var total);
        if (maxPerPlayer > 0 && total >= maxPerPlayer) continue;

        if (maxPerGrenade.TryGetValue(grenade, out var grenadeMax))
        {
          var grenadeCount = grenadeCounts.TryGetValue(grenade, out var byPlayer) && byPlayer.TryGetValue(sid, out var c)
            ? c
            : 0;
          if (grenadeCount >= grenadeMax) continue;
        }

        recipient = candidate;
        break;
      }
      if (recipient is null) continue; // no eligible player can receive this grenade

      var recipientId = recipient.SteamID;
      if (!assignments.TryGetValue(recipientId, out var list))
      {
        list = new List<string>();
        assignments[recipientId] = list;
      }
      list.Add(grenade);
      totalCounts[recipientId] = (totalCounts.TryGetValue(recipientId, out var tc) ? tc : 0) + 1;

      if (!grenadeCounts.TryGetValue(grenade, out var gc))
      {
        gc = new Dictionary<ulong, int>();
        grenadeCounts[grenade] = gc;
      }
      gc[recipientId] = (gc.TryGetValue(recipientId, out var prev) ? prev : 0) + 1;
    }
  }

  private IEnumerable<string> SelectGrenades(
    Team team,
    RoundType roundType,
    ulong steamId,
    string allocType,
    IReadOnlyDictionary<ulong, List<string>> dynamicAssignments,
    IReadOnlyList<string>? ctFixedGrenades,
    IReadOnlyList<string>? tFixedGrenades)
  {
    if (allocType.Equals("fixed", StringComparison.OrdinalIgnoreCase))
    {
      var precomputed = team == Team.CT ? ctFixedGrenades : tFixedGrenades;
      return precomputed ?? (IEnumerable<string>)Array.Empty<string>();
    }

    if (allocType.Equals("dynamic", StringComparison.OrdinalIgnoreCase))
    {
      return dynamicAssignments.TryGetValue(steamId, out var assigned)
        ? assigned
        : Array.Empty<string>();
    }

    var cfg = _config.Config.Grenades;
    var roundCfg = GetRoundGrenadeConfig(roundType, cfg);
    var teamCfg = team == Team.CT ? roundCfg.Ct : roundCfg.T;

    // Default: random — roll each grenade independently.
    var result = new List<string>(teamCfg.RandomChances.Count);
    var rolledCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    foreach (var (grenade, chance) in teamCfg.RandomChances)
    {
      if (_random.Next(0, 100) >= Math.Clamp(chance, 0, 100)) continue;
      if (cfg.MaxPerGrenade.TryGetValue(grenade, out var cap))
      {
        rolledCounts.TryGetValue(grenade, out var already);
        if (already >= cap) continue;
        rolledCounts[grenade] = already + 1;
      }
      result.Add(grenade);
    }
    return result;
  }

  private static IReadOnlyList<string> ApplyMaxPerGrenade(
    IEnumerable<string> grenades,
    IReadOnlyDictionary<string, int> maxPerGrenade)
  {
    var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    var result = new List<string>();
    foreach (var grenade in grenades)
    {
      if (maxPerGrenade.TryGetValue(grenade, out var cap))
      {
        counts.TryGetValue(grenade, out var already);
        if (already >= cap) continue;
        counts[grenade] = already + 1;
      }
      result.Add(grenade);
    }
    return result;
  }

  private static RoundTypeGrenadeConfig GetRoundGrenadeConfig(RoundType roundType, GrenadeConfig cfg)
  {
    return roundType switch
    {
      RoundType.Pistol => cfg.Pistol,
      RoundType.HalfBuy => cfg.HalfBuy,
      _ => cfg.FullBuy,
    };
  }
}
