// Copyright (c) 2026 bili12685
// SPDX-License-Identifier: LicenseRef-MITNC-1.0

using SwiftlyS2.Shared.Players;

namespace SwiftlyS2_Retakes.Menu;

/// <summary>
/// Modular menu coordinator for Retakes player, weapon, and admin menus.
/// </summary>
public interface IRetakesMenuService
{
  /// <summary>
  /// Registers the runtime config-reload callback provided by CommandHandlers so the
  /// admin menu can execute the exact same reload flow as <c>!reloadcfg</c>.
  /// </summary>
  void SetReloadConfigHandler(Action<IPlayer> handler);

  void OpenRetakeMenu(IPlayer player);
  void OpenGunsMenu(IPlayer player);
  void OpenAdminMenu(IPlayer player);
}
