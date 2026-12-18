using System.Text.Json.Serialization;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2_Retakes.Utils;

namespace SwiftlyS2_Retakes.Models;

public sealed class SmokeScenario
{
  private string _vector = string.Empty;
  private Vector _cachedPosition;
  private bool _hasCachedPosition;

  public int Id { get; set; }

  public string Vector
  {
    get => _vector;
    set
    {
      _vector = value;
      _hasCachedPosition = false;
    }
  }

  public Bombsite Bombsite { get; set; }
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
}
