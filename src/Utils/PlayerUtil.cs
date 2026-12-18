using SwiftlyS2.Shared.Players;

namespace SwiftlyS2_Retakes.Utils;

public static class PlayerUtil
{
  private const ulong MinPlausibleSteamId64 = 76561197960265728UL;

  public static bool IsBot(IPlayer player)
  {
    if (player is null || !player.IsValid) return false;

    if (player.IsFakeClient) return true;

    var steamId = player.SteamID;
    if (steamId == 0 || steamId < MinPlausibleSteamId64) return true;

    return false;
  }

  public static bool IsHuman(IPlayer player)
  {
    if (player is null || !player.IsValid) return false;
    return !IsBot(player);
  }
}
