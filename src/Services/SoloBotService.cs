using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Logging;
using SwiftlyS2_Retakes.Utils;

namespace SwiftlyS2_Retakes.Services;

public sealed class SoloBotService : ISoloBotService
{
  private readonly ISwiftlyCore _core;
  private readonly ILogger _logger;

  private readonly IConVar<bool> _enabled;
  private readonly IConVar<int> _difficulty;
  private IConVar<int>? _botQuotaConVar;

  private long _lastActionTick;
  private const int ActionCooldownMs = 2000;

  private bool _wasEnabled;
  private bool _updateScheduled;

  public SoloBotService(ISwiftlyCore core, ILogger logger)
  {
    _core = core;
    _logger = logger;

    _enabled = core.ConVar.CreateOrFind("retakes_solo_bot_enabled", "Spawn 1 bot when there is exactly 1 human player", false);
    _difficulty = core.ConVar.CreateOrFind("retakes_solo_bot_difficulty", "Solo bot difficulty", 2, 0, 5);
  }

  public void UpdateSoloBot()
  {
    // Coalesce burst calls within the same tick (e.g. OnRoundPrestart + N OnPlayerSpawnPost)
    // into a single evaluation on the next tick.
    if (_updateScheduled) return;
    _updateScheduled = true;

    _core.Scheduler.NextTick(() =>
    {
      _updateScheduled = false;
      UpdateSoloBotCore();
    });
  }

  private void UpdateSoloBotCore()
  {
    try
    {
      var nowTick = Environment.TickCount64;
      _botQuotaConVar ??= _core.ConVar.Find<int>("bot_quota");
      var botQuota = _botQuotaConVar?.Value ?? 0;

      if (!_enabled.Value)
      {
        var botsPresent = false;
        foreach (var p in _core.PlayerManager.GetAllPlayers())
        {
          if (p is not null && p.IsValid && PlayerUtil.IsBot(p))
          {
            botsPresent = true;
            break;
          }
        }

        if ((_wasEnabled || botQuota > 0 || botsPresent) && nowTick - _lastActionTick >= ActionCooldownMs)
        {
          _lastActionTick = nowTick;
          _logger.LogPluginDebug("Retakes: solo-bot: disabling bots (feature disabled)");
          DisableBots();
        }

        _wasEnabled = false;
        return;
      }

      _wasEnabled = true;

      var humansPlayingCount = 0;
      IPlayer? firstHuman = null;
      var botsPresentAny = false;
      IPlayer? firstPlayingBot = null;

      foreach (var p in _core.PlayerManager.GetAllPlayers())
      {
        if (p is null || !p.IsValid) continue;

        var team = (Team)p.Controller.TeamNum;
        var isPlaying = team == Team.T || team == Team.CT;

        if (PlayerUtil.IsHuman(p))
        {
          if (isPlaying)
          {
            humansPlayingCount++;
            firstHuman ??= p;
          }
        }
        else
        {
          botsPresentAny = true;
          if (isPlaying && firstPlayingBot is null)
          {
            firstPlayingBot = p;
          }
        }
      }

      if (humansPlayingCount >= 2)
      {
        if ((botsPresentAny || botQuota > 0) && nowTick - _lastActionTick >= ActionCooldownMs)
        {
          _lastActionTick = nowTick;
          _logger.LogPluginDebug("Retakes: solo-bot: disabling bots (humansPlaying={Humans})", humansPlayingCount);
          DisableBots();
        }
        return;
      }

      if (humansPlayingCount == 0 || firstHuman is null)
      {
        return;
      }

      var humanTeam = (Team)firstHuman.Controller.TeamNum;
      var desiredBotTeam = humanTeam == Team.T ? Team.CT : Team.T;

      if (firstPlayingBot is not null)
      {
        var botTeam = (Team)firstPlayingBot.Controller.TeamNum;
        if (botTeam == humanTeam)
        {
          _logger.LogPluginDebug("Retakes: solo-bot: moving existing bot to opposite team (botTeam={BotTeam}, humanTeam={HumanTeam})", botTeam, humanTeam);
          firstPlayingBot.SwitchTeam(desiredBotTeam);
          _lastActionTick = nowTick;
        }
        return;
      }

      if (nowTick - _lastActionTick < ActionCooldownMs)
      {
        return;
      }

      _lastActionTick = nowTick;

      var diff = Math.Clamp(_difficulty.Value, 0, 5);
      _core.Engine.ExecuteCommand($"bot_difficulty {diff}");
      _core.Engine.ExecuteCommand("bot_quota_mode normal");

      EnsureBotsCanMove();

      var joinTeam = desiredBotTeam == Team.CT ? "CT" : "T";
      _core.Engine.ExecuteCommand($"bot_join_team {joinTeam}");
      _core.Engine.ExecuteCommand("bot_quota 1");

      if (_botQuotaConVar is not null)
      {
        _logger.LogPluginDebug(
          "Retakes: solo-bot: enforced quota (humansPlaying={Humans}) desiredTeam={Team} bot_quota={Quota}",
          humansPlayingCount,
          joinTeam,
          _botQuotaConVar.Value);
      }
    }
    catch (Exception ex)
    {
      _logger.LogPluginError(ex, "Retakes: solo-bot exception");
    }
  }

  private void DisableBots()
  {
    _core.Engine.ExecuteCommand("bot_join_team any");
    _core.Engine.ExecuteCommand("bot_quota_mode normal");
    _core.Engine.ExecuteCommand("bot_quota 0");
    _core.Engine.ExecuteCommand("bot_kick");
  }

  private void EnsureBotsCanMove()
  {
    _core.Engine.ExecuteCommand("bot_stop 0");
    _core.Engine.ExecuteCommand("bot_freeze 0");
    _core.Engine.ExecuteCommand("bot_zombie 0");
    _core.Engine.ExecuteCommand("bot_mimic 0");
    _core.Engine.ExecuteCommand("bot_mimic_yaw_offset 0");
    _core.Engine.ExecuteCommand("bot_dont_shoot 0");
  }
}
