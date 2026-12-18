using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;

namespace SwiftlyS2_Retakes.Services;

public sealed class ClutchAnnounceService : IClutchAnnounceService
{
  private const int MinOpponents = 3;

  private readonly ISwiftlyCore _core;
  private readonly IMessageService _messages;

  private Team? _clutchTeam;
  private ulong? _clutchSteamId;
  private int _opponents;

  public ClutchAnnounceService(ISwiftlyCore core, IMessageService messages)
  {
    _core = core;
    _messages = messages;
  }

  public void OnRoundStart()
  {
    Reset();
  }

  public void OnPlayerCountMayHaveChanged()
  {
    if (_clutchSteamId is not null) return;

    var aliveTCount = 0;
    var aliveCtCount = 0;
    ulong lastTSteamId = 0;
    ulong lastCtSteamId = 0;

    foreach (var p in _core.PlayerManager.GetAllPlayers())
    {
      if (p is null || !p.IsValid || !p.Controller.PawnIsAlive) continue;

      var team = (Team)p.Controller.TeamNum;
      if (team == Team.T)
      {
        aliveTCount++;
        lastTSteamId = p.SteamID;
      }
      else if (team == Team.CT)
      {
        aliveCtCount++;
        lastCtSteamId = p.SteamID;
      }
    }

    if (aliveTCount == 1 && aliveCtCount >= MinOpponents)
    {
      _clutchTeam = Team.T;
      _clutchSteamId = lastTSteamId;
      _opponents = aliveCtCount;
    }
    else if (aliveCtCount == 1 && aliveTCount >= MinOpponents)
    {
      _clutchTeam = Team.CT;
      _clutchSteamId = lastCtSteamId;
      _opponents = aliveTCount;
    }
  }

  public void OnRoundEnd(Team winner)
  {
    if (_clutchTeam is null || _clutchSteamId is null) { Reset(); return; }

    if (winner == _clutchTeam)
    {
      var player = _core.PlayerManager.GetPlayerFromSteamId(_clutchSteamId.Value);
      var name = player is not null && player.IsValid ? (player.Controller?.PlayerName ?? "unknown") : "unknown";
      _messages.BroadcastChat($"{name} clutched 1v{_opponents}");
    }

    Reset();
  }

  private void Reset()
  {
    _clutchTeam = null;
    _clutchSteamId = null;
    _opponents = 0;
  }
}
