using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2_Retakes.Configuration;

namespace SwiftlyS2_Retakes.Services;

/// <summary>
/// Applies configuration values to game convars.
/// </summary>
public sealed class ConVarApplicator
{
  private readonly ISwiftlyCore _core;
  private readonly Dictionary<string, IConVar<bool>> _boolConVars = new(StringComparer.Ordinal);
  private readonly Dictionary<string, IConVar<int>> _intConVars = new(StringComparer.Ordinal);
  private readonly Dictionary<string, IConVar<float>> _floatConVars = new(StringComparer.Ordinal);
  private readonly Dictionary<string, IConVar<string>> _stringConVars = new(StringComparer.Ordinal);

  public ConVarApplicator(ISwiftlyCore core)
  {
    _core = core;
  }

  /// <summary>
  /// Applies all configuration values to their corresponding convars.
  /// </summary>
  public void ApplyConfig(RetakesConfig config)
  {
    // Allocation settings
    ApplyBool("retakes_allocation_enabled", config.Allocation.Enabled);
    ApplyString("retakes_round_type", config.Allocation.RoundType);
    ApplyInt("retakes_round_type_pct_pistol", config.Allocation.RoundTypePctPistol);
    ApplyInt("retakes_round_type_pct_half", config.Allocation.RoundTypePctHalf);
    ApplyInt("retakes_round_type_pct_full", config.Allocation.RoundTypePctFull);

    // AWP settings
    ApplyBool("retakes_allocation_awp_enabled", config.Allocation.AwpEnabled);
    ApplyInt("retakes_allocation_awp_per_team", config.Allocation.AwpPerTeam);
    ApplyBool("retakes_allocation_awp_allow_everyone", config.Allocation.AwpAllowEveryone);
    ApplyString("retakes_allocation_awp_access_flag", config.Allocation.AwpAccessFlag);
    ApplyInt("retakes_allocation_awp_low_players_threshold", config.Allocation.AwpLowPlayersThreshold);
    ApplyInt("retakes_allocation_awp_low_players_chance", config.Allocation.AwpLowPlayersChance);
    ApplyInt("retakes_allocation_awp_low_players_vip_chance", config.Allocation.AwpLowPlayersVipChance);

    // SSG08 settings
    ApplyBool("retakes_allocation_ssg08_enabled", config.Allocation.Ssg08Enabled);
    ApplyInt("retakes_allocation_ssg08_per_team", config.Allocation.Ssg08PerTeam);
    ApplyBool("retakes_allocation_ssg08_allow_everyone", config.Allocation.Ssg08AllowEveryone);

    // SSG08 (half-buy) settings
    ApplyBool("retakes_allocation_ssg08_half_enabled", config.Allocation.Ssg08HalfEnabled);
    ApplyInt("retakes_allocation_ssg08_half_per_team", config.Allocation.Ssg08HalfPerTeam);
    ApplyBool("retakes_allocation_ssg08_half_allow_everyone", config.Allocation.Ssg08HalfAllowEveryone);

    // AWP priority settings
    ApplyString("retakes_allocation_awp_priority_flag", config.Allocation.AwpPriorityFlag);
    ApplyInt("retakes_allocation_awp_priority_pct", config.Allocation.AwpPriorityPct);

    ApplyBool("retakes_allocation_instant_swap", config.Allocation.InstantSwap);

    // Bomb settings
    ApplyBool("retakes_auto_plant", config.Bomb.AutoPlant);
    ApplyBool("retakes_enforce_no_c4", config.Bomb.EnforceNoC4);

    ApplyBool("retakes_smoke_scenarios_enabled", config.SmokeScenarios.Enabled);
    ApplyBool("retakes_smoke_scenarios_random_rounds_enabled", config.SmokeScenarios.RandomRoundsEnabled);
    ApplyFloat("retakes_smoke_scenarios_random_round_chance", config.SmokeScenarios.RandomRoundChance);

    // Team balance settings
    ApplyBool("retakes_team_balance_enabled", config.TeamBalance.Enabled);
    ApplyFloat("retakes_team_balance_terrorist_ratio", config.TeamBalance.TerroristRatio);
    ApplyBool("retakes_team_balance_force_even_when_players_mod_10", config.TeamBalance.ForceEvenWhenPlayersMod10);
    ApplyBool("retakes_team_balance_skill_enabled", config.TeamBalance.SkillBasedEnabled);
    ApplyBool("retakes_team_balance_include_bots", config.TeamBalance.IncludeBots);

    // Instant bomb settings
    ApplyBool("retakes_insta_plant", config.InstantBomb.InstaPlant);
    ApplyBool("retakes_insta_defuse", config.InstantBomb.InstaDefuse);
    ApplyBool("retakes_insta_defuse_block_t_alive", config.InstantBomb.BlockDefuseIfTAlive);
    ApplyBool("retakes_insta_defuse_block_molly", config.InstantBomb.BlockDefuseIfMollyNear);
    ApplyFloat("retakes_insta_defuse_molly_radius", config.InstantBomb.MollyRadius);

    // Anti team flash settings
    ApplyBool("retakes_antiteamflash_enabled", config.AntiTeamFlash.Enabled);
    ApplyBool("retakes_antiteamflash_flash_owner", config.AntiTeamFlash.FlashOwner);
    ApplyString("retakes_antiteamflash_access_flag", config.AntiTeamFlash.AccessFlag);

    // Breaker settings
    ApplyBool("retakes_break_breakables", config.Breaker.BreakBreakables);
    ApplyBool("retakes_open_doors", config.Breaker.OpenDoors);

    // Buy menu settings
    ApplyBool("retakes_buymenu_enabled", config.Weapons.BuyMenuEnabled);

    ApplyBool("retakes_solo_bot_enabled", config.SoloBot.Enabled);
    ApplyInt("retakes_solo_bot_difficulty", config.SoloBot.Difficulty);

    // Damage report settings
    ApplyBool("retakes_damage_report_enabled", config.DamageReport.Enabled);

    // Apply C4 enforcement
    if (config.Bomb.AutoPlant && config.Bomb.EnforceNoC4)
    {
      _core.Engine.ExecuteCommand("mp_give_player_c4 0");
    }
    else
    {
      _core.Engine.ExecuteCommand("mp_give_player_c4 1");
    }
  }

  public void ApplyBool(string name, bool value)
  {
    if (!_boolConVars.TryGetValue(name, out var cv))
    {
      cv = _core.ConVar.Find<bool>(name);
      if (cv is null) return;
      _boolConVars[name] = cv;
    }
    cv.Value = value;
  }

  public void ApplyInt(string name, int value)
  {
    if (!_intConVars.TryGetValue(name, out var cv))
    {
      cv = _core.ConVar.Find<int>(name);
      if (cv is null) return;
      _intConVars[name] = cv;
    }
    cv.Value = value;
  }

  public void ApplyFloat(string name, float value)
  {
    if (!_floatConVars.TryGetValue(name, out var cv))
    {
      cv = _core.ConVar.Find<float>(name);
      if (cv is null) return;
      _floatConVars[name] = cv;
    }
    cv.Value = value;
  }

  public void ApplyString(string name, string value)
  {
    if (!_stringConVars.TryGetValue(name, out var cv))
    {
      cv = _core.ConVar.Find<string>(name);
      if (cv is null) return;
      _stringConVars[name] = cv;
    }
    cv.Value = value;
  }
}
