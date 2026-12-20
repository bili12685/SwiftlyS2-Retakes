using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using SwiftlyS2_Retakes.Interfaces;
using SwiftlyS2_Retakes.Logging;
using SwiftlyS2_Retakes.Models;

namespace SwiftlyS2_Retakes.Services;

public sealed class SmokeScenarioService : ISmokeScenarioService
{
  private readonly ISwiftlyCore _core;
  private readonly ILogger _logger;
  private readonly IMapConfigService _mapConfig;
  private readonly IPerformanceMonitorService _perf;
  private readonly IConVar<string> _smokeFallbackParticle;

  private static bool TryEmitSmokeGrenade(Vector pos, QAngle angle, Vector velocity, Team team, CBasePlayerPawn? owner,
    out CSmokeGrenadeProjectile? projectile)
  {
    projectile = null;
    try
    {
      projectile = CSmokeGrenadeProjectile.EmitGrenade(pos, angle, velocity, team, owner);
      return projectile is not null && projectile.IsValid;
    }
    catch
    {
      projectile = null;
      return false;
    }
  }

  public SmokeScenarioService(ISwiftlyCore core, ILogger logger, IMapConfigService mapConfig, IPerformanceMonitorService perf)
  {
    _core = core;
    _logger = logger;
    _mapConfig = mapConfig;
    _perf = perf;

    _smokeFallbackParticle = core.ConVar.CreateOrFind(
      "retakes_smoke_fallback_particle",
      "Particle name used when smoke scenarios fail to detonate (Engine.DispatchParticleEffect fallback)",
      "");
  }

  public IReadOnlyList<SmokeScenario> GetSmokeScenariosForBombsite(Bombsite bombsite)
  {
    return _mapConfig.SmokeScenarios
      .Where(s => s.Bombsite == bombsite)
      .ToList();
  }

  public SmokeScenario? SpawnSmokeById(int smokeId)
  {
    var scenario = _mapConfig.SmokeScenarios.FirstOrDefault(s => s.Id == smokeId);
    if (scenario is null)
    {
      return null;
    }

    _core.Scheduler.DelayBySeconds(0.1f, () =>
    {
      try
      {
        _logger.LogPluginDebug(
          "Retakes: Spawning smoke scenario by ID {Id} at {Position} for bombsite {Bombsite}",
          scenario.Id,
          scenario.Vector,
          scenario.Bombsite);

        SpawnSmoke(scenario);
      }
      catch (Exception ex)
      {
        _logger.LogPluginError(ex, "Retakes: Failed to spawn smoke scenario by ID {Id} at {Position}", scenario.Id, scenario.Vector);
      }
    });

    return scenario;
  }

  public SmokeScenario? SpawnSmokesForBombsite(Bombsite bombsite)
  {
    _logger.LogPluginDebug("Retakes: SpawnSmokesForBombsite called for bombsite {Bombsite}", bombsite);
    _logger.LogPluginDebug("Retakes: Total smoke scenarios in config: {Total}", _mapConfig.SmokeScenarios.Count);

    var scenarios = GetSmokeScenariosForBombsite(bombsite);

    _logger.LogPluginDebug("Retakes: Found {Count} smoke scenarios for bombsite {Bombsite}", scenarios.Count, bombsite);

    if (scenarios.Count == 0)
    {
      return null;
    }

    var chosen = scenarios[Random.Shared.Next(0, scenarios.Count)];

    _core.Scheduler.DelayBySeconds(0.5f, () =>
    {
      try
      {
        _logger.LogPluginDebug(
          "Retakes: Spawning smoke scenario ID {Id} at {Position} for bombsite {Bombsite}",
          chosen.Id,
          chosen.Vector,
          chosen.Bombsite);

        SpawnSmoke(chosen);

        _logger.LogPluginDebug("Retakes: Finished spawning smoke scenario ID {Id} for bombsite {Bombsite}", chosen.Id, bombsite);
      }
      catch (Exception ex)
      {
        _logger.LogPluginError(ex, "Retakes: Failed to spawn smoke scenario ID {Id} at {Position}", chosen.Id, chosen.Vector);
      }
    });

    return chosen;
  }

  private void SpawnSmoke(SmokeScenario scenario)
  {
    try
    {
      var st0 = _perf.IsEnabled ? Stopwatch.GetTimestamp() : 0L;
      var detonationPos = scenario.Position;

      IPlayer? thrower = null;
      foreach (var p in _core.PlayerManager.GetAlive())
      {
        if (p is not null && p.IsValid && p.PlayerPawn is not null && p.PlayerPawn.IsValid)
        {
          var pTeam = (Team)p.Controller.TeamNum;
          if (pTeam == Team.T || pTeam == Team.CT)
          {
            thrower = p;
            break;
          }
        }
      }

      var ownerPawn = thrower?.PlayerPawn;
      var team = thrower is null ? Team.CT : (Team)thrower.Controller.TeamNum;

      var spawnPos = new Vector(detonationPos.X, detonationPos.Y, detonationPos.Z + 8);
      var didEmit = TryEmitSmokeGrenade(
        spawnPos,
        new QAngle(0, 0, 0),
        new Vector(0, 0, -50),
        team,
        ownerPawn,
        out var smokeProjectile);

      _logger.LogPluginDebug(
        "Retakes: Smoke projectile spawn path: {SpawnPath}",
        didEmit ? "core_emitgrenade" : "create_entity_fallback");

      smokeProjectile ??= _core.EntitySystem.CreateEntityByDesignerName<CSmokeGrenadeProjectile>("smokegrenade_projectile");
      if (smokeProjectile is null || !smokeProjectile.IsValid)
      {
        _logger.LogPluginWarning("Retakes: Failed to create smoke projectile entity");
        return;
      }

      if (!didEmit)
      {
        smokeProjectile.Teleport(spawnPos, new QAngle(0, 0, 0), new Vector(0, 0, -50));
        smokeProjectile.DispatchSpawn();
      }

      smokeProjectile.ItemIndex = (ushort)45;

      if (ownerPawn is not null && ownerPawn.IsValid)
      {
        smokeProjectile.Thrower.Value = ownerPawn;
        smokeProjectile.OriginalThrower.Value = ownerPawn;
        smokeProjectile.ThrowerUpdated();
      }

      smokeProjectile.SmokeDetonationPos = detonationPos;
      smokeProjectile.SmokeDetonationPosUpdated();

      smokeProjectile.IsSmokeGrenade = true;
      smokeProjectile.IsLive = true;
      smokeProjectile.IsLiveUpdated();

      smokeProjectile.DetonateTime.Value = _core.Engine.GlobalVars.CurrentTime + 0.10f;
      smokeProjectile.DetonateTimeUpdated();

      var fallbackParticle = (_smokeFallbackParticle.Value ?? string.Empty).Trim();
      if (!string.IsNullOrEmpty(fallbackParticle) || LoggingToggle.DebugEnabled)
      {
        _core.Scheduler.DelayBySeconds(2.0f, () =>
        {
          if (!smokeProjectile.IsValid) return;

          _logger.LogPluginDebug(
            "Retakes: Smoke post-check at {Position}: DidSmokeEffect={DidSmokeEffect}, IsLive={IsLive}",
            scenario.Vector,
            smokeProjectile.DidSmokeEffect,
            smokeProjectile.IsLive);

          if (!smokeProjectile.DidSmokeEffect && !string.IsNullOrEmpty(fallbackParticle))
          {
            var filter = new CRecipientFilter(NetChannelBufType_t.BUF_RELIABLE);
            filter.AddAllPlayers();

            _core.Engine.DispatchParticleEffect(
              fallbackParticle,
              ParticleAttachment_t.PATTACH_ABSORIGIN,
              0,
              string.Empty,
              filter,
              resetAllParticlesOnEntity: false,
              splitScreenSlot: 0,
              entity: smokeProjectile);

            _logger.LogPluginDebug(
              "Retakes: Smoke particle fallback dispatched at {Position} (particle: {Particle})",
              scenario.Vector,
              fallbackParticle);
          }
        });
      }

      if (st0 != 0L)
      {
        _perf.MarkPhase(
          "SmokeScenario.SpawnSmoke",
          (Stopwatch.GetTimestamp() - st0) * 1000.0 / Stopwatch.Frequency,
          $"id={scenario.Id}, site={scenario.Bombsite}, path={(didEmit ? "emit" : "create")}");
      }

      _logger.LogPluginDebug("Retakes: Smoke grenade spawned at {Position} (forced detonation)", scenario.Vector);
    }
    catch (Exception ex)
    {
      _logger.LogPluginError(ex, "Retakes: Failed to spawn smoke at {Position}", scenario.Vector);
    }
  }
}
