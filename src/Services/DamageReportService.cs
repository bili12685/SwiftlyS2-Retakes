using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;
using System.Collections.Generic;
using System.Linq;

namespace SwiftlyS2_Retakes.Services;

public sealed class DamageReportService : IDamageReportService
{
  private readonly ISwiftlyCore _core;
  private readonly IMessageService _messages;
  private readonly IConVar<bool> _enabled;

  private readonly Dictionary<ulong, float> _scoreByPlayer = new();
  private readonly Dictionary<ulong, int> _roundKills = new();
  private readonly Dictionary<ulong, int> _lastRoundDamage = new();
  private ulong _lastDefuser;
  private const float ScoreDecay = 0.80f;

  private static ulong GetScoreKey(IPlayer player)
  {
    if (player is null || !player.IsValid) return 0;

    var steamId = player.SteamID;
    if (steamId != 0) return steamId;

    // Bots can have SteamID=0; use a stable key based on slot.
    // Prefix with a high bit range so it doesn't overlap plausible SteamIDs.
    return 0xF000000000000000UL | (uint)player.Slot;
  }

  private sealed class PairStats
  {
    public int Damage;
    public int Hits;
  }

  private readonly record struct ReportParticipant(IPlayer Player, ulong SteamId, string Name, int Health);

  // attacker -> victim -> stats
  private readonly Dictionary<ulong, Dictionary<ulong, PairStats>> _byAttacker = new();
  private readonly HashSet<ulong> _activeKeysScratch = new();
  private readonly List<ulong> _keysScratch = new();
  private readonly List<ReportParticipant> _tParticipantsScratch = new();
  private readonly List<ReportParticipant> _ctParticipantsScratch = new();

  public DamageReportService(ISwiftlyCore core, IMessageService messages)
  {
    _core = core;
    _messages = messages;
    _enabled = core.ConVar.CreateOrFind("retakes_damage_report_enabled", "Show per-opponent damage report in chat at round end", true);
  }

  public void OnRoundStart(bool isWarmup)
  {
    _byAttacker.Clear();
    _roundKills.Clear();
    _lastDefuser = 0;
    if (isWarmup)
    {
      _scoreByPlayer.Clear();
      return;
    }

    // Prune stale scores (e.g. bots disconnecting/rejoining and reusing slots).
    if (_scoreByPlayer.Count > 0)
    {
      _activeKeysScratch.Clear();
      foreach (var p in _core.PlayerManager.GetAllPlayers())
      {
        if (p is null || !p.IsValid) continue;
        var team = (Team)p.Controller.TeamNum;
        if (team != Team.T && team != Team.CT) continue;
        var key = GetScoreKey(p);
        if (key != 0) _activeKeysScratch.Add(key);
      }

      _keysScratch.Clear();
      foreach (var k in _scoreByPlayer.Keys)
      {
        if (!_activeKeysScratch.Contains(k)) _keysScratch.Add(k);
      }

      foreach (var k in _keysScratch)
      {
        _scoreByPlayer.Remove(k);
      }
    }
  }

  public void OnRoundEnd()
  {
    // Snapshot this round's raw damage so the next round's grenade allocation can use it.
    _lastRoundDamage.Clear();
    foreach (var (attackerSteamId, byVictim) in _byAttacker)
    {
      var dmg = 0;
      foreach (var (_, stats) in byVictim) dmg += stats.Damage;
      if (dmg > 0) _lastRoundDamage[attackerSteamId] = dmg;
    }

    if (_scoreByPlayer.Count > 0)
    {
      _keysScratch.Clear();
      _keysScratch.AddRange(_scoreByPlayer.Keys);
      foreach (var key in _keysScratch)
      {
        _scoreByPlayer[key] *= ScoreDecay;
      }
    }

    foreach (var (attackerSteamId, dmg) in _lastRoundDamage)
    {
      if (_scoreByPlayer.TryGetValue(attackerSteamId, out var prev))
      {
        _scoreByPlayer[attackerSteamId] = prev + dmg;
      }
      else
      {
        _scoreByPlayer[attackerSteamId] = dmg;
      }
    }
  }

  public float GetPlayerScore(ulong steamId)
  {
    return _scoreByPlayer.TryGetValue(steamId, out var score) ? score : 0f;
  }

  public float GetPlayerScore(IPlayer player)
  {
    var key = GetScoreKey(player);
    if (key == 0) return 0f;
    return _scoreByPlayer.TryGetValue(key, out var score) ? score : 0f;
  }

  public void OnPlayerKill(IPlayer attacker)
  {
    if (attacker is null || !attacker.IsValid) return;
    var key = GetScoreKey(attacker);
    if (key == 0) return;
    _roundKills.TryGetValue(key, out var count);
    _roundKills[key] = count + 1;
  }

  public int GetRoundKills(ulong steamId)
  {
    return _roundKills.TryGetValue(steamId, out var count) ? count : 0;
  }

  public int GetRoundDamage(ulong steamId)
  {
    if (steamId == 0) return 0;
    if (!_byAttacker.TryGetValue(steamId, out var byVictim)) return 0;
    var total = 0;
    foreach (var (_, stats) in byVictim)
    {
      total += stats.Damage;
    }
    return total;
  }

  public int GetLastRoundDamage(ulong steamId)
  {
    return _lastRoundDamage.TryGetValue(steamId, out var dmg) ? dmg : 0;
  }

  public void SetLastDefuser(ulong steamId)
  {
    _lastDefuser = steamId;
  }

  public ulong GetLastDefuser()
  {
    return _lastDefuser;
  }

  public void OnPlayerHurt(IPlayer attacker, IPlayer victim, int dmgHealth)
  {
    if (attacker is null || victim is null) return;
    if (!attacker.IsValid || !victim.IsValid) return;

    var attackerKey = GetScoreKey(attacker);
    var victimKey = GetScoreKey(victim);
    if (attackerKey == 0 || victimKey == 0) return;
    if (attackerKey == victimKey) return;

    // Only count T/CT interactions
    var attackerTeam = (Team)attacker.Controller.TeamNum;
    var victimTeam = (Team)victim.Controller.TeamNum;
    if ((attackerTeam != Team.T && attackerTeam != Team.CT) || (victimTeam != Team.T && victimTeam != Team.CT)) return;

    // Ignore team damage
    if (attackerTeam == victimTeam) return;

    if (dmgHealth <= 0) return;

    if (!_byAttacker.TryGetValue(attackerKey, out var byVictim))
    {
      byVictim = new Dictionary<ulong, PairStats>();
      _byAttacker[attackerKey] = byVictim;
    }

    if (!byVictim.TryGetValue(victimKey, out var stats))
    {
      stats = new PairStats();
      byVictim[victimKey] = stats;
    }

    stats.Damage += dmgHealth;
    stats.Hits += 1;
  }

  public void PrintRoundReport()
  {
    if (!_enabled.Value) return;

    _tParticipantsScratch.Clear();
    _ctParticipantsScratch.Clear();

    foreach (var p in _core.PlayerManager.GetAllPlayers())
    {
      if (p is null || !p.IsValid) continue;
      var team = (Team)p.Controller.TeamNum;
      if (team != Team.T && team != Team.CT) continue;

      var hp = 0;
      if (p.Pawn is not null && p.Pawn.IsValid)
      {
        try
        {
          hp = p.Pawn.Health;
        }
        catch
        {
          hp = 0;
        }
      }

      var participant = new ReportParticipant(p, p.SteamID, p.Controller.PlayerName, hp);
      if (team == Team.T) _tParticipantsScratch.Add(participant);
      else _ctParticipantsScratch.Add(participant);
    }

    if (_tParticipantsScratch.Count == 0 || _ctParticipantsScratch.Count == 0) return;

    PrintTeamReport(_tParticipantsScratch, _ctParticipantsScratch);
    PrintTeamReport(_ctParticipantsScratch, _tParticipantsScratch);
  }

  private void PrintTeamReport(List<ReportParticipant> viewers, List<ReportParticipant> opponents)
  {
    foreach (var viewer in viewers)
    {
      if (viewer.Player.IsFakeClient) continue;

      var loc = _core.Translation.GetPlayerLocalizer(viewer.Player);
      _messages.Chat(viewer.Player, "\n" + loc["damage.report.header"].Colored());

      foreach (var opp in opponents)
      {
        if (opp.SteamId == viewer.SteamId) continue;

        GetStats(viewer.SteamId, opp.SteamId, out var dealtDmg, out var dealtHits);
        GetStats(opp.SteamId, viewer.SteamId, out var takenDmg, out var takenHits);

        _messages.Chat(viewer.Player, loc["damage.report.line", dealtDmg, dealtHits, takenDmg, takenHits, opp.Name, opp.Health].Colored());
      }
    }
  }

  private void GetStats(ulong attackerSteamId, ulong victimSteamId, out int dmg, out int hits)
  {
    dmg = 0;
    hits = 0;

    if (!_byAttacker.TryGetValue(attackerSteamId, out var byVictim)) return;
    if (!byVictim.TryGetValue(victimSteamId, out var stats)) return;

    dmg = stats.Damage;
    hits = stats.Hits;
  }
}
