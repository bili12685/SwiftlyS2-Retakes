using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Models;

namespace SwiftlyS2_Retakes.Services;

public sealed class AnnouncementService : IAnnouncementService
{
  private readonly ISwiftlyCore _core;
  private readonly IRetakesConfigService _config;
  private readonly IMessageService _messages;
  private readonly IRetakesStateService _state;
  private IConVar<bool>? _buyMenuEnabledConVar;

  public AnnouncementService(ISwiftlyCore core, IRetakesConfigService config, IMessageService messages, IRetakesStateService state)
  {
    _core = core;
    _config = config;
    _messages = messages;
    _state = state;
  }

  public void ClearAnnouncement()
  {
    _core.PlayerManager.SendCenterHTML(string.Empty, 1);
  }

  public void AnnounceBombsite(Bombsite bombsite, RoundType roundType, Team lastWinner)
  {
    var site = bombsite == Bombsite.A ? "A" : "B";

    _buyMenuEnabledConVar ??= _core.ConVar.Find<bool>("retakes_buymenu_enabled");
    var buyMenuEnabled = _buyMenuEnabledConVar?.Value ?? false;

    var allPlayers = _core.PlayerManager.GetAllPlayers();
    var ctAlive = 0;
    var tAlive = 0;

    foreach (var p in allPlayers)
    {
      if (p is null || !p.IsValid || !p.Controller.PawnIsAlive) continue;
      var team = (Team)p.Controller.TeamNum;
      if (team == Team.CT) ctAlive++;
      else if (team == Team.T) tAlive++;
    }

    var roundTypeKey = roundType switch
    {
      RoundType.Pistol => "round.type.pistol",
      RoundType.HalfBuy => "round.type.half_buy",
      _ => "round.type.full_buy"
    };

    var img = bombsite == Bombsite.A
      ? _config.Config.Announcement.BombsiteAimg
      : _config.Config.Announcement.BombsiteBimg;

    foreach (var player in allPlayers)
    {
      if (player is null || !player.IsValid) continue;
      var loc = _core.Translation.GetPlayerLocalizer(player);
      var localizedRoundType = loc[roundTypeKey];

      // Round info: send "Now" and retake/defend as separate chat messages
      _messages.Chat(player, "\n" + loc["round.now", localizedRoundType].Colored());

      var playerTeam = (Team)player.Controller.TeamNum;
      if (playerTeam == Team.CT)
      {
        _messages.Chat(player, loc["round.retake", site, ctAlive, tAlive].Colored());
      }
      else if (playerTeam == Team.T)
      {
        _messages.Chat(player, loc["round.defend", site, tAlive, ctAlive].Colored());
      }

      var htmlMessage =
        $"<div style='text-align:center;'>" +
        $"<img src='{img}' width='320' height='40' style='margin-bottom: 10px;'></img>" +
        $"<br>" +
        $"<font class='fontSize-m' color='white'>{loc["announcement.mode_label"]}: </font><b><font class='fontSize-m' color='#ff4d4d'>{localizedRoundType}</font></b><br>" +
        $"<font class='fontSize-m' color='white'>" +
        $"<font color='#4da3ff'>{ctAlive}</font> vs " +
        $"<font color='#ff4d4d'>{tAlive}</font>" +
        $"</font>" +
        $"</div>";

      player.SendCenterHTML(htmlMessage);

      if (buyMenuEnabled)
      {
        player.SendCenter(loc["announcement.press_b_hint"]);
      }
    }
  }

  public void AnnouncePlantSite(string siteName)
  {
    foreach (var player in _core.PlayerManager.GetAllPlayers())
    {
      if (player is null || !player.IsValid) continue;
      if ((Team)player.Controller.TeamNum == Team.T)
      {
        var loc = _core.Translation.GetPlayerLocalizer(player);
        _messages.Chat(player, loc["announcement.planting_at", siteName].Colored());
      }
    }
  }

  public void AnnounceTeamWin(Team winner, int consecutiveWins)
  {
    var winnerKey = winner switch
    {
      Team.CT => "team.ct",
      Team.T => "team.t",
      _ => null
    };
    if (winnerKey is null) return;

    foreach (var player in _core.PlayerManager.GetAllPlayers())
    {
      if (player is null || !player.IsValid) continue;
      var loc = _core.Translation.GetPlayerLocalizer(player);
      var winnerName = loc[winnerKey];

      _messages.Chat(player, "\n" + loc["round.win_message", winnerName].Colored());

      if (consecutiveWins > 1)
      {
        _messages.Chat(player, loc["round.win_streak", consecutiveWins, winnerName].Colored());
      }
    }
  }
}
