using System.Text.Json.Serialization;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2_Retakes.Utils;

namespace SwiftlyS2_Retakes.Models;

public sealed class Spawn
{
  private string _vector = string.Empty;
  private string _qAngle = string.Empty;
  private Vector _cachedPosition;
  private bool _hasCachedPosition;
  private QAngle _cachedAngle;
  private bool _hasCachedAngle;

  public string Vector
  {
    get => _vector;
    set
    {
      _vector = value;
      _hasCachedPosition = false;
    }
  }

  public string QAngle
  {
    get => _qAngle;
    set
    {
      _qAngle = value;
      _hasCachedAngle = false;
    }
  }

  public Team Team { get; set; }
  public Bombsite Bombsite { get; set; }
  public bool CanBePlanter { get; set; }
  public int Id { get; set; }
  public string? Name { get; set; }

  [JsonIgnore]
  public Vector Position
  {
    get
    {
      if (!_hasCachedPosition)
      {
        _cachedPosition = ParseUtil.ParseVector(_vector);
        _hasCachedPosition = true;
      }

      return _cachedPosition;
    }
  }

  [JsonIgnore]
  public QAngle Angle
  {
    get
    {
      if (!_hasCachedAngle)
      {
        _cachedAngle = ParseUtil.ParseQAngle(_qAngle);
        _hasCachedAngle = true;
      }

      return _cachedAngle;
    }
  }
}
