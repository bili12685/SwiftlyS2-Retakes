using System;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Interfaces;
using System.Globalization;

namespace SwiftlyS2_Retakes.Services;

public sealed class MessageService : IMessageService
{
  private readonly ISwiftlyCore _core;
  private readonly IRetakesConfigService _config;

  private string? _cachedRawPrefix;
  private string? _cachedRawColor;
  private string _cachedPrefix = "Retakes |";
  private string? _cachedColorTag;
  private string? _cachedFormattedPrefix;
  private string? _cachedColorizedPrefix;
  private bool _prefixCacheInitialized;

  public MessageService(ISwiftlyCore core, IRetakesConfigService config)
  {
    _core = core;
    _config = config;
  }

  private void EnsurePrefixCache()
  {
    var rawPrefix = _config?.Config?.Server?.ChatPrefix;
    var rawColor = _config?.Config?.Server?.ChatPrefixColor;

    if (_prefixCacheInitialized &&
        string.Equals(rawPrefix, _cachedRawPrefix, StringComparison.Ordinal) &&
        string.Equals(rawColor, _cachedRawColor, StringComparison.Ordinal))
    {
      return;
    }

    _cachedRawPrefix = rawPrefix;
    _cachedRawColor = rawColor;
    _cachedPrefix = !string.IsNullOrWhiteSpace(rawPrefix) ? rawPrefix.TrimEnd() : "Retakes |";
    _cachedColorTag = ResolvePrefixColorTag(rawColor);
    _cachedFormattedPrefix = GetFormattedPrefix(_cachedPrefix, _cachedColorTag);
    _cachedColorizedPrefix = NeedsColorize(_cachedColorTag) && !string.IsNullOrEmpty(_cachedFormattedPrefix)
      ? _cachedFormattedPrefix.Colored()
      : _cachedFormattedPrefix;
    _prefixCacheInitialized = true;
  }

  public string FormatChat(string message)
  {
    EnsurePrefixCache();
    var prefix = _cachedPrefix;
    var colorTag = _cachedColorTag;
    var formattedPrefix = _cachedFormattedPrefix;

    if (string.IsNullOrWhiteSpace(message)) return formattedPrefix ?? prefix;

    var trimmed = message.TrimStart();

    // Normalize legacy prefixes into the new standardized prefix.
    if (trimmed.StartsWith("Retakes:", StringComparison.OrdinalIgnoreCase))
    {
      trimmed = trimmed["Retakes:".Length..].TrimStart();
    }
    else if (trimmed.StartsWith("[Retake]", StringComparison.OrdinalIgnoreCase))
    {
      trimmed = trimmed["[Retake]".Length..].TrimStart();
    }
    else if (trimmed.StartsWith("[Retakes]", StringComparison.OrdinalIgnoreCase))
    {
      trimmed = trimmed["[Retakes]".Length..].TrimStart();
    }
    else if (trimmed.StartsWith("Retakes |", StringComparison.OrdinalIgnoreCase))
    {
      trimmed = trimmed["Retakes |".Length..].TrimStart();
    }
    else if (!string.IsNullOrEmpty(formattedPrefix) && trimmed.StartsWith(formattedPrefix, StringComparison.OrdinalIgnoreCase))
    {
      // Already formatted.
      return trimmed;
    }
    else if (!string.IsNullOrEmpty(prefix) && trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
    {
      // Already formatted (no color).
      return trimmed;
    }

    if (string.IsNullOrWhiteSpace(trimmed)) return formattedPrefix ?? prefix;

    if (NeedsColorize(colorTag))
    {
      var colorizedPrefix = _cachedColorizedPrefix ?? prefix;
      var body = trimmed.IndexOf('[') >= 0 ? trimmed.Colored() : trimmed;
      return string.IsNullOrEmpty(colorizedPrefix) ? body : $"{colorizedPrefix} {body}";
    }

    var appliedPrefix = formattedPrefix ?? prefix;
    return string.IsNullOrEmpty(appliedPrefix) ? trimmed : $"{appliedPrefix} {trimmed}";
  }

  public void Chat(IPlayer player, string message)
  {
    if (player is null || !player.IsValid || string.IsNullOrEmpty(message)) return;

    if (message.IndexOf('\n') < 0)
    {
      player.SendMessage(MessageType.Chat, string.IsNullOrWhiteSpace(message) ? " " : FormatChat(message));
      return;
    }

    var lines = message.Split('\n');
    foreach (var line in lines)
    {
      if (string.IsNullOrWhiteSpace(line))
      {
        player.SendMessage(MessageType.Chat, " ");
        continue;
      }
      player.SendMessage(MessageType.Chat, FormatChat(line));
    }
  }

  public void BroadcastChat(string message)
  {
    if (string.IsNullOrEmpty(message)) return;

    if (message.IndexOf('\n') < 0)
    {
      _core.PlayerManager.SendChat(string.IsNullOrWhiteSpace(message) ? " " : FormatChat(message));
      return;
    }

    var lines = message.Split('\n');
    foreach (var line in lines)
    {
      if (string.IsNullOrWhiteSpace(line))
      {
        _core.PlayerManager.SendChat(" ");
        continue;
      }
      _core.PlayerManager.SendChat(FormatChat(line));
    }
  }

  private static string? GetFormattedPrefix(string prefix, string? colorTag)
  {
    if (string.IsNullOrWhiteSpace(prefix)) return null;

    if (NeedsColorize(colorTag))
    {
      return $"[{colorTag}]{prefix}[white]";
    }

    return prefix;
  }

  private static bool NeedsColorize(string? colorTag) => !string.IsNullOrWhiteSpace(colorTag);

  private static string? ResolvePrefixColorTag(string? color)
  {
    if (string.IsNullOrWhiteSpace(color)) return "green"; // default green

    var c = color.Trim().ToLowerInvariant();
    return c switch
    {
      "green" => "green",
      "blue" => "blue",
      "red" => "red",
      "lightgreen" => "lightgreen",
      "default" or "none" => null,
      _ => "green",
    };
  }
}
