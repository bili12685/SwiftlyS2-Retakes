// Copyright (c) 2026 bili12685
// SPDX-License-Identifier: LicenseRef-MITNC-1.0

using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Menu;
using SwiftlyS2.Shared.Menu.Components;
using SwiftlyS2.Shared.Players;

namespace SwiftlyS2_Retakes.Menu;

/// <summary>
/// Centralized visual styling and component helpers for Retakes menus.
/// </summary>
public static class RetakesMenuTheme
{
  public const string AccentColor = "#38BDF8";
  public const string AdminAccentColor = "#F59E0B";
  public const string OnColor = "#4ADE80";
  public const string OffColor = "#F87171";
  public const string MutedColor = "#94A3B8";
  public const string CtColor = "#60A5FA";
  public const string TColor = "#FBBF24";

  public static DividerComponent Divider(string color = AccentColor) =>
    new(26, color);

  public static TextComponent SectionHeader(string text, string color = AccentColor) =>
    new(text)
    {
      Style = new MenuTextStyle
      {
        Color = color,
        Size = MenuTextSize.Medium,
        Bold = true
      }
    };

  public static TextComponent TeamHeader(bool isCt, string suffix = "Loadout")
  {
    var label = isCt ? $"CT {suffix}" : $"T {suffix}";
    var color = isCt ? CtColor : TColor;
    return SectionHeader(label, color);
  }

  public static SubmenuComponent Submenu(
    string text,
    Func<IMenuSession, IMenu> factory,
    string? comment = null,
    string focusColor = AccentColor) =>
    new(text, factory)
    {
      FocusedColor = focusColor,
      Comment = comment
    };

  public static ButtonComponent Button(
    string text,
    Func<MenuActionContext, ValueTask> onSelect,
    bool closeOnSelect = false,
    string? comment = null,
    string focusColor = AccentColor,
    string? textColor = null)
  {
    var button = new ButtonComponent(text, onSelect)
    {
      CloseOnSelect = closeOnSelect,
      FocusedColor = focusColor,
      Comment = comment
    };

    if (!string.IsNullOrEmpty(textColor))
    {
      button.Style = new MenuTextStyle
      {
        Color = textColor,
        Size = MenuTextSize.Medium
      };
    }

    return button;
  }

  public static ToggleComponent Toggle(
    string text,
    bool defaultValue,
    Action<MenuValueChangedContext<bool>> onChanged,
    string? comment = null,
    string onSymbol = "ON",
    string offSymbol = "OFF") =>
    new(text, defaultValue, onChanged)
    {
      OnSymbol = onSymbol,
      OffSymbol = offSymbol,
      OnColor = OnColor,
      OffColor = OffColor,
      Comment = comment
    };

  public static bool HasPermissionSafe(ISwiftlyCore core, IPlayer player, string permission)
  {
    if (string.IsNullOrWhiteSpace(permission)) return false;
    try
    {
      return core.Permission.PlayerHasPermission(player.SteamID, permission);
    }
    catch
    {
      return false;
    }
  }
}
