using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.GameHooks;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.ProtobufDefinitions;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Logging;
using SwiftlyS2_Retakes.Utils;

namespace SwiftlyS2_Retakes.Services;

public sealed class AfkManagerService : IAfkManagerService
{
  private const float MovementInputThreshold = 0.001f;
  private const long MillisecondsPerSecond = 1000L;
  private const long ActivityThrottleMs = 500L;
  private const int MinimumConfigValue = 1;

  private sealed class AfkState
  {
    public long LastActivityTickMs;

    public long? MovedToSpectatorTickMs;

    public bool WasMovedToSpectatorByPlugin;
  }

  private readonly ISwiftlyCore _core;
  private readonly ILogger _logger;
  private readonly IRetakesConfigService _config;

  private readonly Dictionary<ulong, AfkState> _states = new();

  private bool _handlersRegistered;
  private CancellationTokenSource? _scanTimerCts;
  private int _scanIntervalSeconds;

  public AfkManagerService(ISwiftlyCore core, ILogger logger, IRetakesConfigService config)
  {
    _core = core;
    _logger = logger;
    _config = config;
  }

  public void Register()
  {
    if (!_config.Config.AfkManager.Enabled) return;

    var intervalSec = Math.Max(MinimumConfigValue, _config.Config.AfkManager.CheckIntervalSeconds);

    if (!_handlersRegistered)
    {
      _core.Event.OnClientDisconnected += OnClientDisconnected;
      _core.GameHooks.Controller.ProcessUsercmds.Pre += OnClientProcessUsercmds;
      _handlersRegistered = true;
    }

    if (_scanTimerCts is null || _scanTimerCts.IsCancellationRequested || _scanIntervalSeconds != intervalSec)
    {
      _scanTimerCts?.Cancel();
      _scanTimerCts?.Dispose();
      _scanIntervalSeconds = intervalSec;
      _scanTimerCts = _core.Scheduler.DelayAndRepeatBySeconds(intervalSec, intervalSec, OnAfkScanTick);
    }
  }

  public void Unregister()
  {
    _scanTimerCts?.Cancel();
    _scanTimerCts?.Dispose();
    _scanTimerCts = null;
    _scanIntervalSeconds = 0;

    if (!_handlersRegistered) return;
    _core.Event.OnClientDisconnected -= OnClientDisconnected;
    _core.GameHooks.Controller.ProcessUsercmds.Pre -= OnClientProcessUsercmds;
    _handlersRegistered = false;
    _states.Clear();
  }

  public void RefreshRegistration()
  {
    if (_config.Config.AfkManager.Enabled)
    {
      Register();
    }
    else
    {
      Unregister();
    }
  }

  private void OnClientProcessUsercmds(ref ProcessUsercmdsPreContext ctx)
  {
    try
    {
      var cfg = _config.Config.AfkManager;
      if (!cfg.Enabled) return;
      if (ctx.Params.Paused) return;

      var player = ctx.Params.Player;
      if (player is null || !player.IsValid) return;
      if (!PlayerUtil.IsHuman(player)) return;

      var nowMs = Environment.TickCount64;
      if (_states.TryGetValue(player.SteamID, out var existing) &&
          !existing.WasMovedToSpectatorByPlugin &&
          nowMs - existing.LastActivityTickMs < ActivityThrottleMs)
      {
        return;
      }

      var rules = _core.EntitySystem.GetGameRules();
      if (rules is not null && (rules.WarmupPeriod || rules.FreezePeriod)) return;

      var state = existing ?? GetOrCreateAfkState(player.SteamID, nowMs);

      if (!HasPlayerInput(ctx.Params.Usercmds)) return;

      ResetAfkState(state, nowMs);
    }
    catch (Exception ex)
    {
      _logger.LogPluginWarning(ex, "Retakes: AFK manager failed to process user commands");
    }
  }

  private void OnClientDisconnected(IOnClientDisconnectedEvent @event)
  {
    try
    {
      var player = _core.PlayerManager.GetPlayer(@event.PlayerId);
      if (player is null) return;
      _states.Remove(player.SteamID);
    }
    catch (Exception ex)
    {
      _logger.LogPluginWarning(ex, "Retakes: AFK manager failed to handle client disconnect");
    }
  }

  private void OnAfkScanTick()
  {
    try
    {
      var cfg = _config.Config.AfkManager;
      if (!cfg.Enabled)
      {
        _states.Clear();
        return;
      }

      var nowMs = Environment.TickCount64;
      var idleBeforeSpecMs = Math.Max(MinimumConfigValue, cfg.IdleSecondsBeforeSpectator) * MillisecondsPerSecond;
      var specBeforeKickMs = Math.Max(MinimumConfigValue, cfg.SpectatorSecondsBeforeKick) * MillisecondsPerSecond;
      var kickReason = string.IsNullOrWhiteSpace(cfg.KickReason) ? "Kicked for being AFK" : cfg.KickReason.Trim();

      var rules = _core.EntitySystem.GetGameRules();
      var isWarmup = rules is not null && rules.WarmupPeriod;
      var isFreeze = rules is not null && rules.FreezePeriod;

      foreach (var player in _core.PlayerManager.GetAllPlayers())
      {
        if (player is null || !PlayerUtil.IsHuman(player)) continue;
        ProcessPlayerAfkStatus(player, nowMs, isWarmup, isFreeze, idleBeforeSpecMs, specBeforeKickMs, kickReason);
      }
    }
    catch (Exception ex)
    {
      _logger.LogPluginError(ex, "Retakes: AFK manager exception");
    }
  }

  private void ProcessPlayerAfkStatus(IPlayer player, long nowMs, bool isWarmup, bool isFreeze, 
    long idleBeforeSpecMs, long specBeforeKickMs, string kickReason)
  {
    var team = (Team)player.Controller.TeamNum;
    var state = GetOrCreateAfkState(player.SteamID, nowMs);

    if (IsSpectatorTeam(team))
    {
      HandleSpectatorPlayer(player, state, nowMs, specBeforeKickMs, kickReason);
      return;
    }

    if (isWarmup)
    {
      ResetAfkState(state, nowMs);
      return;
    }

    if (isFreeze)
    {
      return;
    }

    if (state.WasMovedToSpectatorByPlugin && state.MovedToSpectatorTickMs is not null)
    {
      if (nowMs - state.MovedToSpectatorTickMs.Value >= specBeforeKickMs)
      {
        TryKick(player, kickReason, force: true);
        return;
      }
    }

    if (nowMs - state.LastActivityTickMs >= idleBeforeSpecMs)
    {
      MoveToSpectator(player, nowMs);
    }
  }

  private void HandleSpectatorPlayer(IPlayer player, AfkState state, long nowMs, long specBeforeKickMs, string kickReason)
  {
    if (!state.WasMovedToSpectatorByPlugin) return;

    if (state.MovedToSpectatorTickMs is null)
    {
      state.MovedToSpectatorTickMs = nowMs;
    }

    if (nowMs - state.MovedToSpectatorTickMs.Value >= specBeforeKickMs)
    {
      TryKick(player, kickReason, force: true);
    }
  }

  private static bool HasPlayerInput(List<IUserCmd> usercmds)
  {
    for (var i = 0; i < usercmds.Count; i++)
    {
      var ucmd = usercmds[i];
      if (ucmd is null) continue;
      var cmd = ucmd.CSGOUserCmd;
      if (cmd is null) continue;

      var baseCmd = cmd.Base;
      if (baseCmd is null) continue;

      if (baseCmd.Mousedx != 0 || baseCmd.Mousedy != 0)
      {
        return true;
      }

      if (MathF.Abs(baseCmd.Forwardmove) > MovementInputThreshold ||
          MathF.Abs(baseCmd.Leftmove) > MovementInputThreshold ||
          MathF.Abs(baseCmd.Upmove) > MovementInputThreshold)
      {
        return true;
      }

      if (baseCmd.Impulse != 0)
      {
        return true;
      }

      var buttons = baseCmd.ButtonsPb;
      if (buttons.Buttonstate1 != 0 || buttons.Buttonstate2 != 0 || buttons.Buttonstate3 != 0)
      {
        return true;
      }
    }

    return false;
  }

  private AfkState GetOrCreateAfkState(ulong steamId, long nowMs)
  {
    if (!_states.TryGetValue(steamId, out var state))
    {
      state = new AfkState
      {
        LastActivityTickMs = nowMs,
      };
      _states[steamId] = state;
    }

    return state;
  }

  private void ResetAfkState(AfkState state, long nowMs)
  {
    state.LastActivityTickMs = nowMs;
    state.MovedToSpectatorTickMs = null;
    state.WasMovedToSpectatorByPlugin = false;
  }

  private static bool IsSpectatorTeam(Team team)
  {
    return team == Team.Spectator || team == Team.None;
  }

  private void MoveToSpectator(IPlayer player, long nowMs)
  {
    try
    {
      if (player is null || !player.IsValid) return;

      var team = (Team)player.Controller.TeamNum;
      if (IsSpectatorTeam(team)) return;

      if (player.Controller.PawnIsAlive && player.Pawn is not null)
      {
        player.Pawn.CommitSuicide(false, true);
      }

      player.ChangeTeam(Team.Spectator);

      if (_states.TryGetValue(player.SteamID, out var state))
      {
        state.MovedToSpectatorTickMs = nowMs;
        state.WasMovedToSpectatorByPlugin = true;
      }

      _logger.LogPluginDebug("Retakes: AFK manager moved {Name} to spectator", player.Controller.PlayerName);
    }
    catch (Exception ex)
    {
      _logger.LogPluginWarning(ex, "Retakes: AFK manager failed to move player to spectator");
    }
  }

  private void TryKick(IPlayer player, string reason, bool force)
  {
    try
    {
      if (player is null || !player.IsValid) return;

      if (!force)
      {
        var team = (Team)player.Controller.TeamNum;
        if (team != Team.Spectator && team != Team.None)
        {
          return;
        }
      }

      player.Kick(reason, ENetworkDisconnectionReason.NETWORK_DISCONNECT_KICKED_IDLE);
      _logger.LogPluginInformation("Retakes: AFK manager kicked {Name} ({SteamId})", player.Controller.PlayerName, player.SteamID);
    }
    catch (Exception ex)
    {
      _logger.LogPluginWarning(ex, "Retakes: AFK manager failed to kick player");
    }
  }
}
