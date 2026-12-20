using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Plugins;
using SwiftlyS2.Shared;

using SwiftlyS2_Retakes.Configuration;
using SwiftlyS2_Retakes.DependencyInjection;
using SwiftlyS2_Retakes.Handlers;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Logging;
using SwiftlyS2_Retakes.Menu;
using SwiftlyS2_Retakes.Services;

namespace SwiftlyS2_Retakes;

[PluginMetadata(Id = "Retakes", Version = "1.5.5", Name = "Retakes", Author = "aga", Description = "No description.")]

public partial class SwiftlyS2_Retakes : BasePlugin
{
    /// <summary>
    /// This plugin's id, read from the <c>[PluginMetadata]</c> attribute so it cannot
    /// drift from what the framework registered. Needed to unload the plugin when the
    /// configuration is too old to run. Falls back to the literal if the attribute is
    /// somehow missing.
    /// </summary>
    private static string PluginId =>
      typeof(SwiftlyS2_Retakes).GetCustomAttribute<PluginMetadata>()?.Id ?? "Retakes";

    private IServiceProvider? _serviceProvider;

    // Services resolved from DI container
    private IRetakesConfigService? _config;
    private IWeaponAliasConfigService? _weaponAliasConfig;
    private IMapConfigService? _mapConfig;
    private IPawnLifecycleService? _pawnLifecycle;
    private IRetakesStateService? _state;
    private IPlayerPreferencesService? _prefs;
    private ISpawnManager? _spawnManager;
    private ISpawnVisualizationService? _spawnViz;
    private IAllocationService? _allocation;
    private IAnnouncementService? _announcement;
    private IAutoPlantService? _autoPlant;
    private IClutchAnnounceService? _clutch;
    private IQueueService? _queue;
    private IBuyMenuService? _buyMenu;
    private IBreakerService? _breaker;
    private IInstantBombService? _instantBomb;
    private IAntiTeamFlashService? _antiTeamFlash;
    private IDamageReportService? _damageReport;
    private ISmokeScenarioService? _smokeScenario;
    private IMessageService? _messages;
    private ISoloBotService? _soloBot;
    private IAfkManagerService? _afkManager;
    private IGameMessageSuppressionService? _gameMsgSuppression;
    private IPerformanceMonitorService? _perfMonitor;
    private WeaponCatalogHelper? _weaponCatalog;
    private IRetakesMenuService? _menuService;

    // Handlers
    private MapEventHandlers? _mapEventHandlers;
    private RoundEventHandlers? _roundEventHandlers;
    private PlayerEventHandlers? _playerEventHandlers;
    private CommandHandlers? _commandHandlers;

    private CancellationTokenSource? _mapLoadConvarCts;
    private CancellationTokenSource? _loadConvarCts;

    public SwiftlyS2_Retakes(ISwiftlyCore core) : base(core)
    {
        InitializeServices();
    }

    public override void ConfigureSharedInterface(IInterfaceManager interfaceManager)
    {
    }

    public override void UseSharedInterface(IInterfaceManager interfaceManager)
    {
        CookiesBridge? cookies = null;
        try
        {
            cookies = CookiesBridge.TryCreate(interfaceManager);
        }
        catch (Exception ex)
        {
            Core.Logger.LogPluginError(ex, "Retakes: failed to bind to the Cookies API.");
        }

        if (cookies is null)
            Core.Logger.LogPluginWarning("Retakes: Cookies plugin is not loaded. Player preferences will not be persisted.");

        var prefs = _serviceProvider?.GetService(typeof(IPlayerPreferencesService)) as IPlayerPreferencesService;
        prefs?.SetCookiesApi(cookies);
    }

    public override void Load(bool hotReload)
    {
        if (_serviceProvider == null)
        {
            Core.Logger.LogPluginError("Retakes: services not initialized.");
            return;
        }

        // Resolve config first so a version mismatch unloads before constructing
        // the remaining singletons or registering any ConVars / file I/O.
        _config = _serviceProvider.GetRequiredService<IRetakesConfigService>();
        _config.LoadOrCreate();

        // Refuse to run against a config older than this build supports. Checked before
        // anything is registered, so an early return leaves the plugin completely inert
        // even if the self-unload below does not complete.
        if (!_config.IsConfigVersionSupported)
        {
            var problem = _config.IsConfigVersionMalformed
              ? "its ConfigVersion is present but is not a number"
              : _config.DeclaredConfigVersion <= RetakesConfig.PreVersioningVersion
                ? "it has no ConfigVersion, so it predates config versioning"
                : $"it declares ConfigVersion {_config.DeclaredConfigVersion}";

            Core.Logger.LogPluginError(
              "Retakes: refusing to start -- {Path} cannot be used because {Problem}. " +
              "This build requires ConfigVersion {Current} and will not run against a configuration it cannot rely on, so it is unloading itself. " +
              "Back the file up, delete it to have a fresh one generated, then re-apply your settings; " +
              "or set \"ConfigVersion\": {Current} in the existing file yourself once you have reviewed the schema changes.",
              _config.ConfigPath,
              problem,
              RetakesConfig.CurrentVersion);

            // Unload on the next tick: calling back into the plugin manager while this
            // Load() is still on the stack would tear the plugin down mid-initialisation.
            // Both the scheduling and the unload are guarded -- this path must not throw,
            // because letting Load() throw leaves the framework to react however it will,
            // whereas returning leaves the plugin provably inert.
            try
            {
                Core.Scheduler.NextTick(() =>
                {
                    try
                    {
                        Core.PluginManager.UnloadPlugin(PluginId, silent: false);
                    }
                    catch (Exception ex)
                    {
                        Core.Logger.LogPluginError(ex, "Retakes: failed to unload itself after a config version mismatch. The plugin is inert: nothing was registered.");
                    }
                });
            }
            catch (Exception ex)
            {
                Core.Logger.LogPluginError(ex, "Retakes: could not schedule its own unload after a config version mismatch. The plugin is inert: nothing was registered.");
            }

            return;
        }

        // Resolve remaining services from DI container
        _weaponAliasConfig = _serviceProvider.GetRequiredService<IWeaponAliasConfigService>();
        _mapConfig = _serviceProvider.GetRequiredService<IMapConfigService>();
        _pawnLifecycle = _serviceProvider.GetRequiredService<IPawnLifecycleService>();
        _state = _serviceProvider.GetRequiredService<IRetakesStateService>();
        _prefs = _serviceProvider.GetRequiredService<IPlayerPreferencesService>();
        _spawnManager = _serviceProvider.GetRequiredService<ISpawnManager>();
        _spawnViz = _serviceProvider.GetRequiredService<ISpawnVisualizationService>();
        _allocation = _serviceProvider.GetRequiredService<IAllocationService>();
        _announcement = _serviceProvider.GetRequiredService<IAnnouncementService>();
        _autoPlant = _serviceProvider.GetRequiredService<IAutoPlantService>();
        _clutch = _serviceProvider.GetRequiredService<IClutchAnnounceService>();
        _queue = _serviceProvider.GetRequiredService<IQueueService>();
        _buyMenu = _serviceProvider.GetRequiredService<IBuyMenuService>();
        _breaker = _serviceProvider.GetRequiredService<IBreakerService>();
        _instantBomb = _serviceProvider.GetRequiredService<IInstantBombService>();
        _antiTeamFlash = _serviceProvider.GetRequiredService<IAntiTeamFlashService>();
        _damageReport = _serviceProvider.GetRequiredService<IDamageReportService>();
        _smokeScenario = _serviceProvider.GetRequiredService<ISmokeScenarioService>();
        _messages = _serviceProvider.GetRequiredService<IMessageService>();
        _soloBot = _serviceProvider.GetRequiredService<ISoloBotService>();
        _afkManager = _serviceProvider.GetRequiredService<IAfkManagerService>();
        _gameMsgSuppression = _serviceProvider.GetRequiredService<IGameMessageSuppressionService>();
        _perfMonitor = _serviceProvider.GetRequiredService<IPerformanceMonitorService>();
        _weaponCatalog = _serviceProvider.GetRequiredService<WeaponCatalogHelper>();
        _menuService = _serviceProvider.GetRequiredService<IRetakesMenuService>();

        _weaponAliasConfig.LoadOrCreate();
        _prefs.Initialize();

        // Create handlers with resolved services
        var random = _serviceProvider.GetRequiredService<Random>();

        _roundEventHandlers = new RoundEventHandlers(
          _pawnLifecycle, _spawnManager, _state, _config, _soloBot, _announcement,
          _messages, _allocation, _autoPlant, _clutch, _damageReport, _breaker, random, _queue, _buyMenu, _smokeScenario, _perfMonitor);

        _playerEventHandlers = new PlayerEventHandlers(
          _pawnLifecycle, _clutch, _prefs, _state, _config, _queue, _damageReport, _soloBot, _allocation, _spawnManager);

        _commandHandlers = new CommandHandlers(
                    _mapConfig, _spawnManager, _pawnLifecycle, _spawnViz, _state, _prefs, _config, _weaponAliasConfig, _smokeScenario, _allocation, _messages, _afkManager, _weaponCatalog, _menuService, _perfMonitor);

        _mapEventHandlers = new MapEventHandlers(mapName =>
        {
            _spawnViz!.HideSpawns();
            _pawnLifecycle!.Reset();
            _state!.ResetMatchState();
            _queue!.Reset();
            _mapConfig!.Load(mapName);
            _spawnManager!.SetSpawns(_mapConfig.Spawns);

            // Apply immediately and then with a short delay for reliability
            _config!.ApplyToConvars(false);
            _mapLoadConvarCts?.Cancel();
            _mapLoadConvarCts?.Dispose();
            _mapLoadConvarCts = Core.Scheduler.DelayBySeconds(0.5f, () =>
            {
                _config?.ApplyToConvars(false);
            });
        });

        // Register handlers
        _mapEventHandlers.Register(Core);
        _instantBomb.Register();
        _antiTeamFlash.Register();
        _afkManager.Register();
        _gameMsgSuppression.Register();
        _perfMonitor.Register();
        _roundEventHandlers.Register(Core);
        _playerEventHandlers.Register(Core);
        _commandHandlers.Register(Core);
        _config.ApplyToConvars(false);
        _buyMenu.Initialize();

        _loadConvarCts?.Cancel();
        _loadConvarCts?.Dispose();
        _loadConvarCts = Core.Scheduler.DelayBySeconds(1.0f, () =>
        {
            _config?.ApplyToConvars(false);
        });

        // On hot reload, OnMapLoad won't fire (the map is already running), so
        // SpawnManager._spawns would stay empty and players would get default
        // map spawns. Load the current map's config now to populate spawns.
        if (hotReload)
        {
            try
            {
                var mapName = Core.Engine.GlobalVars.MapName.Value;
                if (!string.IsNullOrWhiteSpace(mapName))
                {
                    _mapConfig.Load(mapName);
                    _spawnManager.SetSpawns(_mapConfig.Spawns);
                }
            }
            catch (Exception ex)
            {
                Core.Logger.LogPluginError(ex, "Retakes: failed to load map config on hot reload.");
            }
        }

        Core.Logger.LogPluginInformation("Retakes: plugin loaded successfully via DI.");
    }

    public override void Unload()
    {
        _mapLoadConvarCts?.Cancel();
        _mapLoadConvarCts?.Dispose();
        _mapLoadConvarCts = null;

        _loadConvarCts?.Cancel();
        _loadConvarCts?.Dispose();
        _loadConvarCts = null;

        if (_mapEventHandlers is not null) _mapEventHandlers.Unregister(Core);
        if (_instantBomb is not null) _instantBomb.Unregister();
        if (_antiTeamFlash is not null) _antiTeamFlash.Unregister();
        if (_gameMsgSuppression is not null) _gameMsgSuppression.Unregister();
        if (_roundEventHandlers is not null) _roundEventHandlers.Unregister(Core);
        if (_playerEventHandlers is not null) _playerEventHandlers.Unregister(Core);
        if (_commandHandlers is not null) _commandHandlers.Unregister(Core);
        if (_buyMenu is not null) _buyMenu.Unregister();
        if (_afkManager is not null) _afkManager.Unregister();
        if (_perfMonitor is not null) _perfMonitor.Unregister();

        // Clear handler references
        _mapEventHandlers = null;
        _roundEventHandlers = null;
        _playerEventHandlers = null;
        _commandHandlers = null;

        // Clear service references
        _config = null;
        _weaponAliasConfig = null;
        _mapConfig = null;
        _pawnLifecycle = null;
        _state = null;
        _prefs = null;
        _spawnManager = null;
        _spawnViz = null;
        _allocation = null;
        _announcement = null;
        _autoPlant = null;
        _clutch = null;
        _queue = null;
        _buyMenu = null;
        _breaker = null;
        _instantBomb = null;
        _antiTeamFlash = null;
        _damageReport = null;
        _smokeScenario = null;
        _messages = null;
        _soloBot = null;
        _afkManager = null;
        _gameMsgSuppression = null;
        _perfMonitor = null;
        _weaponCatalog = null;
        _menuService = null;

        // Dispose service provider and all registered services
        ServiceProviderFactory.DisposeServiceProvider(_serviceProvider);
        _serviceProvider = null;
    }

    /// <summary>
    /// Initializes the dependency injection container and resolves services.
    /// </summary>
    private void InitializeServices()
    {
        try
        {
            _serviceProvider = ServiceProviderFactory.CreateServiceProvider(Core, Core.Logger);
            Core.Logger.LogPluginInformation("Retakes: services initialized successfully via DI.");
        }
        catch (Exception ex)
        {
            Core.Logger.LogPluginError(ex, "Retakes: failed to initialize services.");
            throw;
        }
    }
}
