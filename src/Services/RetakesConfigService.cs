using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using SwiftlyS2.Shared;
using SwiftlyS2_Retakes.Configuration;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Logging;

namespace SwiftlyS2_Retakes.Services;

public sealed class RetakesConfigService : IRetakesConfigService
{
  private readonly ISwiftlyCore _core;
  private readonly ILogger _logger;
  private readonly string _path;
  private readonly ConVarApplicator _conVarApplicator;
  private readonly RetakesCfgGenerator _cfgGenerator;

  public string ConfigPath => _path;

  private const string ConfigFileName = "config.json";
  private const string SectionName = "retakes";

  private static readonly JsonSerializerOptions JsonOptions = new()
  {
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
  };

  public RetakesConfig Config { get; private set; } = new();

  /// <summary>
  /// Schema version the config file declared. A config with no version field reports
  /// <see cref="RetakesConfig.PreVersioningVersion"/> -- that is what such a config is.
  /// Left at that value when the field is present but not a number;
  /// <see cref="IsConfigVersionMalformed"/> distinguishes the two.
  /// </summary>
  public int DeclaredConfigVersion { get; private set; } = RetakesConfig.PreVersioningVersion;

  /// <summary>
  /// True when the config carries a version field that is not a number. Reported
  /// separately from a missing one so the refusal can say which is wrong.
  /// </summary>
  public bool IsConfigVersionMalformed { get; private set; }

  /// <summary>
  /// Whether the config declares an acceptable schema version. Strict by design: the
  /// field must be present, numeric, and at least <see cref="RetakesConfig.MinimumSupportedVersion"/>.
  /// A config predating versioning has no field and is refused along with an
  /// out-of-date or malformed one -- nothing is repaired or stamped, so a config never
  /// quietly passes without declaring what it is.
  /// </summary>
  public bool IsConfigVersionSupported =>
    !IsConfigVersionMalformed &&
    DeclaredConfigVersion >= RetakesConfig.MinimumSupportedVersion;

  public RetakesConfigService(ISwiftlyCore core, ILogger logger)
  {
    _core = core;
    _logger = logger;
    _conVarApplicator = new ConVarApplicator(core);
    _cfgGenerator = new RetakesCfgGenerator(core, logger);

    _path = _core.Configuration.GetConfigPath(ConfigFileName);
    var existedBeforeInit = File.Exists(_path);
    if (existedBeforeInit)
    {
      TrySanitizeConfigJsonFile();
    }

    _core.Configuration.InitializeJsonWithModel<RetakesConfig>(ConfigFileName, SectionName);
    if (!existedBeforeInit)
    {
      TrySanitizeConfigJsonFile();
    }

    _core.Configuration.Configure(builder =>
    {
      builder.AddJsonFile(_path, optional: false, reloadOnChange: false);
    });
  }

  private void TrySanitizeConfigJsonFile()
  {
    try
    {
      if (!File.Exists(_path)) return;

      var text = File.ReadAllText(_path);
      if (string.IsNullOrWhiteSpace(text)) return;

      // Accept comments and trailing commas here, matching what the Swiftly/MEI
      // provider already tolerates when it reads this file. Without this the sanitizers
      // silently no-op on a hand-edited config, and for a legacy Weapons.Pistols array
      // that means the bind fails and the loader's catch-all replaces the whole
      // configuration with defaults.
      var node = JsonNode.Parse(text, nodeOptions: null, documentOptions: new JsonDocumentOptions
      {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
      });
      if (node is not JsonObject rootObj) return;

      // Read the declared version, never repair it: a missing or malformed value is
      // precisely what the startup check exists to catch, so rewriting one here would
      // hide the problem instead of surfacing it.
      switch (ConfigSanitizer.ReadConfigVersion(rootObj, SectionName, out var declared))
      {
        case ConfigSanitizer.ConfigVersionField.Declared:
          DeclaredConfigVersion = declared;
          IsConfigVersionMalformed = false;
          break;

        case ConfigSanitizer.ConfigVersionField.Malformed:
          IsConfigVersionMalformed = true;
          break;

        default:
          DeclaredConfigVersion = RetakesConfig.PreVersioningVersion;
          IsConfigVersionMalformed = false;
          break;
      }

      var changed = ConfigSanitizer.SanitizeAll(rootObj, SectionName);
      if (!changed) return;

      var updated = rootObj.ToJsonString(JsonOptions);
      File.WriteAllText(_path, updated);
      _logger.LogPluginWarning("Retakes: config.json was sanitized (upgraded legacy keys or removed ':' keys)");
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Retakes: failed to sanitize config.json before loading");
    }
  }

  public void LoadOrCreate()
  {
    try
    {
      if (_core.Configuration.Manager is IConfigurationRoot root)
      {
          root.Reload();
      }
      _logger.LogPluginDebug("Retakes: Swiftly config base path: {Base}", _core.Configuration.BasePath);
      _logger.LogPluginDebug("Retakes: config.json path: {Path}", _path);

      if (!_core.Configuration.BasePathExists)
      {
        _logger.LogPluginWarning("Retakes: Swiftly config base path does not exist yet: {Base}", _core.Configuration.BasePath);
      }

      var section = _core.Configuration.Manager.GetSection(SectionName);
      var cfg = section.Get<RetakesConfig>();
      Config = cfg ?? new RetakesConfig();

      if (cfg is null)
      {
        _logger.LogPluginWarning("Retakes: config section '{Section}' was not found or could not be parsed. Config will use defaults.", SectionName);
      }

      if (!File.Exists(_path))
      {
        _logger.LogPluginWarning("Retakes: config.json was not found after initialization. Expected at {Path}", _path);
      }

      EnsureMissingSectionsPresent();
      WarnAboutDuplicateWeaponLists();
      ApplyLoggingToggles(Config.Server);
    }
    catch (Exception ex)
    {
      _logger.LogPluginError(ex, "Retakes: failed to load config.json from {Path}", _path);
      Config = new RetakesConfig();
    }
  }

  /// <summary>
  /// Reports weapons listed in both a shared <c>All</c> list and a team list. Those team
  /// entries are discarded during resolution -- <c>All</c> wins -- so without this a server
  /// owner sees half of what they configured silently do nothing, which is exactly how the
  /// <c>All</c> buckets behaved before they started being merged.
  /// </summary>
  private void WarnAboutDuplicateWeaponLists()
  {
    var weapons = Config.Weapons;
    WarnAboutDuplicates("Weapons.Pistols", weapons.Pistols);
    WarnAboutDuplicates("Weapons.HalfBuy", weapons.HalfBuy);
    WarnAboutDuplicates("Weapons.FullBuy", weapons.FullBuy);
  }

  private void WarnAboutDuplicates(string path, RoundWeaponsConfig list)
  {
    WarnAboutDuplicates(path, "T", list.DuplicatesAgainstAll(list.T));
    WarnAboutDuplicates(path, "Ct", list.DuplicatesAgainstAll(list.Ct));
  }

  private void WarnAboutDuplicates(string path, string team, List<string> duplicates)
  {
    if (duplicates.Count == 0) return;

    _logger.LogPluginWarning(
      "Retakes: {Path}.{Team} repeats {Count} weapon(s) that are already in All: {Weapons}. " +
      "The All entry is the one used, so the {Team} entry has no effect -- remove one of them.",
      path, team, duplicates.Count, string.Join(", ", duplicates), team);
  }

  private static readonly JsonDocumentOptions JsonParseOptions = new()
  {
    CommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
  };

  private void EnsureMissingSectionsPresent()
  {
    try
    {
      if (!File.Exists(_path)) return;

      var text = File.ReadAllText(_path);
      if (string.IsNullOrWhiteSpace(text)) return;

      var rootNode = JsonNode.Parse(text, nodeOptions: null, documentOptions: JsonParseOptions);
      if (rootNode is not JsonObject rootObj) return;

      var changed = false;

      // Ensure we never keep colon-delimited keys alongside nested objects.
      changed |= ConfigSanitizer.SanitizeColonDelimitedKeys(rootObj);
      changed |= ConfigSanitizer.SanitizeCaseInsensitiveDuplicateKeys(rootObj);

      if (rootObj[SectionName] is not JsonObject sectionObj)
      {
        sectionObj = new JsonObject();
        rootObj[SectionName] = sectionObj;
        changed = true;
      }

      // TeamBalance
      var teamBalanceObj = EnsureChildObject(sectionObj, "TeamBalance", "teamBalance", ref changed);
      changed |= EnsureBoolField(teamBalanceObj, "Enabled", "enabled", Config.TeamBalance.Enabled);
      changed |= EnsureFloatField(teamBalanceObj, "TerroristRatio", "terroristRatio", Config.TeamBalance.TerroristRatio);
      changed |= EnsureBoolField(teamBalanceObj, "ForceEvenWhenPlayersMod10", "forceEvenWhenPlayersMod10", Config.TeamBalance.ForceEvenWhenPlayersMod10);
      changed |= EnsureBoolField(teamBalanceObj, "IncludeBots", "includeBots", Config.TeamBalance.IncludeBots);
      changed |= EnsureBoolField(teamBalanceObj, "SkillBasedEnabled", "skillBasedEnabled", Config.TeamBalance.SkillBasedEnabled);
      changed |= EnsureBoolField(teamBalanceObj, "ScrambleEnabled", "scrambleEnabled", Config.TeamBalance.ScrambleEnabled);
      changed |= EnsureIntField(teamBalanceObj, "RoundsToScramble", "roundsToScramble", Config.TeamBalance.RoundsToScramble);

      // SmokeScenarios
      var smokeScenariosObj = EnsureChildObject(sectionObj, "SmokeScenarios", "smokeScenarios", ref changed);
      changed |= EnsureBoolField(smokeScenariosObj, "Enabled", "enabled", Config.SmokeScenarios.Enabled);
      changed |= EnsureBoolField(smokeScenariosObj, "RandomRoundsEnabled", "randomRoundsEnabled", Config.SmokeScenarios.RandomRoundsEnabled);
      changed |= EnsureFloatField(smokeScenariosObj, "RandomRoundChance", "randomRoundChance", Config.SmokeScenarios.RandomRoundChance);

      // SoloBot
      var soloBotObj = EnsureChildObject(sectionObj, "SoloBot", "soloBot", ref changed);
      changed |= EnsureBoolField(soloBotObj, "Enabled", "enabled", Config.SoloBot.Enabled);
      changed |= EnsureIntField(soloBotObj, "Difficulty", "difficulty", Config.SoloBot.Difficulty);

      // AfkManager
      var afkManagerObj = EnsureChildObject(sectionObj, "AfkManager", "afkManager", ref changed);
      changed |= EnsureBoolField(afkManagerObj, "Enabled", "enabled", Config.AfkManager.Enabled);
      changed |= EnsureIntField(afkManagerObj, "IdleSecondsBeforeSpectator", "idleSecondsBeforeSpectator", Config.AfkManager.IdleSecondsBeforeSpectator);
      changed |= EnsureIntField(afkManagerObj, "SpectatorSecondsBeforeKick", "spectatorSecondsBeforeKick", Config.AfkManager.SpectatorSecondsBeforeKick);
      changed |= EnsureFloatField(afkManagerObj, "MovementDistanceThreshold", "movementDistanceThreshold", Config.AfkManager.MovementDistanceThreshold);
      changed |= EnsureIntField(afkManagerObj, "CheckIntervalSeconds", "checkIntervalSeconds", Config.AfkManager.CheckIntervalSeconds);
      changed |= EnsureNullableStringField(afkManagerObj, "KickReason", "kickReason", Config.AfkManager.KickReason);

      // Weapons.Defaults
      var weaponsObj = EnsureChildObject(sectionObj, "Weapons", "weapons", ref changed);
      var defaultsObj = EnsureChildObject(weaponsObj, "Defaults", "defaults", ref changed);
      changed |= EnsureDefaultRoundLoadout(defaultsObj, "Pistol", "pistol", Config.Weapons.Defaults.Pistol);
      changed |= EnsureDefaultRoundLoadout(defaultsObj, "HalfBuy", "halfBuy", Config.Weapons.Defaults.HalfBuy);
      changed |= EnsureDefaultRoundLoadout(defaultsObj, "FullBuy", "fullBuy", Config.Weapons.Defaults.FullBuy);

      if (!changed) return;

      var updated = rootObj.ToJsonString(JsonOptions);
      File.WriteAllText(_path, updated);
    }
    catch (Exception ex)
    {
      _logger.LogPluginWarning(ex, "Retakes: failed to ensure config sections exist in config.json");
    }
  }

  private static JsonObject EnsureChildObject(JsonObject parent, string pascalName, string camelName, ref bool changed)
  {
    var key = parent.ContainsKey(pascalName) ? pascalName
      : parent.ContainsKey(camelName) ? camelName
      : pascalName;

    if (parent[key] is not JsonObject child)
    {
      child = new JsonObject();
      parent[key] = child;
      changed = true;
    }

    return child;
  }

  private static string ResolveFieldKey(JsonObject obj, string pascal, string camel) =>
    obj.ContainsKey(pascal) ? pascal : obj.ContainsKey(camel) ? camel : pascal;

  private static bool EnsureBoolField(JsonObject obj, string pascal, string camel, bool value)
  {
    var key = ResolveFieldKey(obj, pascal, camel);
    if (obj[key] is not null) return false;
    obj[key] = value;
    return true;
  }

  private static bool EnsureIntField(JsonObject obj, string pascal, string camel, int value)
  {
    var key = ResolveFieldKey(obj, pascal, camel);
    if (obj[key] is not null) return false;
    obj[key] = value;
    return true;
  }

  private static bool EnsureFloatField(JsonObject obj, string pascal, string camel, float value)
  {
    var key = ResolveFieldKey(obj, pascal, camel);
    if (obj[key] is not null) return false;
    obj[key] = value;
    return true;
  }

  private static bool EnsureNullableStringField(JsonObject obj, string pascal, string camel, string? value)
  {
    var hasPascal = obj.ContainsKey(pascal);
    var hasCamel = !hasPascal && obj.ContainsKey(camel);
    var key = hasPascal ? pascal : hasCamel ? camel : pascal;

    if (!hasPascal && !hasCamel)
    {
      obj[key] = value;
      return true;
    }

    if (obj[key] is null && value is not null)
    {
      obj[key] = value;
      return true;
    }

    return false;
  }

  private static bool EnsureDefaultRoundLoadout(JsonObject parent, string pascalName, string camelName, DefaultRoundLoadoutConfig defaults)
  {
    var changed = false;
    var roundObj = EnsureChildObject(parent, pascalName, camelName, ref changed);
    changed |= EnsureDefaultWeaponSelection(roundObj, "Primary", "primary", defaults.Primary);
    changed |= EnsureDefaultWeaponSelection(roundObj, "Secondary", "secondary", defaults.Secondary);
    return changed;
  }

  private static bool EnsureDefaultWeaponSelection(JsonObject parent, string pascalName, string camelName, DefaultWeaponSelectionConfig defaults)
  {
    var changed = false;
    var selectionObj = EnsureChildObject(parent, pascalName, camelName, ref changed);
    changed |= EnsureNullableStringField(selectionObj, "T", "t", defaults.T);
    changed |= EnsureNullableStringField(selectionObj, "Ct", "ct", defaults.Ct);
    return changed;
  }

  public void Save()
  {
    try
    {
      var dir = Path.GetDirectoryName(_path);
      if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
      {
        Directory.CreateDirectory(dir);
      }

      var wrapped = new System.Collections.Generic.Dictionary<string, object?>
      {
        [SectionName] = Config
      };

      var json = JsonSerializer.Serialize(wrapped, JsonOptions);
      File.WriteAllText(_path, json);
      _logger.LogPluginInformation("Retakes: config.json saved to {Path}", _path);
    }
    catch (Exception ex)
    {
      _logger.LogPluginError(ex, "Retakes: failed to save config.json to {Path}", _path);
    }
  }

  public void ApplyToConvars(bool restartGame = false)
  {
    _core.Scheduler.NextTick(() =>
    {
      _conVarApplicator.ApplyConfig(Config);
      _cfgGenerator.Apply(Config, restartGame);
      ApplyLoggingToggles(Config.Server);
    });
  }

  private static void ApplyLoggingToggles(ServerConfig server)
  {
    LoggingToggle.DebugEnabled = server.DebugEnabled;
  }
}
