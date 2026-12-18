using System.Globalization;
using SwiftlyS2.Shared.Natives;

namespace SwiftlyS2_Retakes.Utils;

public static class ParseUtil
{
  private const NumberStyles FloatStyle = NumberStyles.Float | NumberStyles.AllowLeadingSign;

  public static Vector ParseVector(string value)
  {
    ParseTriple(value, out var x, out var y, out var z);
    return new Vector(x, y, z);
  }

  public static QAngle ParseQAngle(string value)
  {
    ParseTriple(value, out var pitch, out var yaw, out var roll);
    return new QAngle(pitch, yaw, roll);
  }

  private static void ParseTriple(string value, out float a, out float b, out float c)
  {
    if (string.IsNullOrWhiteSpace(value))
    {
      throw new FormatException("Value is empty");
    }

    var span = value.AsSpan();
    Span<char> scratch = stackalloc char[64];
    var count = 0;
    a = 0f;
    b = 0f;
    c = 0f;

    var i = 0;
    while (i < span.Length)
    {
      while (i < span.Length && span[i] == ' ') i++;
      if (i >= span.Length) break;

      var start = i;
      while (i < span.Length && span[i] != ' ') i++;

      var token = span[start..i].Trim();
      if (!TryParseToken(token, scratch, out var parsed)) continue;

      if (count == 0) a = parsed;
      else if (count == 1) b = parsed;
      else if (count == 2) c = parsed;

      count++;
    }

    if (count != 3)
    {
      throw new FormatException($"Expected 3 components, got {count}");
    }
  }

  private static bool TryParseToken(ReadOnlySpan<char> token, Span<char> scratch, out float parsed)
  {
    if (token.IsEmpty)
    {
      parsed = 0f;
      return false;
    }

    if (token.IndexOf(',') < 0)
    {
      parsed = ParseFloat(token);
      return true;
    }

    var len = 0;
    if (token.Length <= scratch.Length)
    {
      for (var k = 0; k < token.Length; k++)
      {
        if (token[k] != ',') scratch[len++] = token[k];
      }

      var cleaned = ((ReadOnlySpan<char>)scratch[..len]).Trim();
      if (cleaned.IsEmpty)
      {
        parsed = 0f;
        return false;
      }

      parsed = ParseFloat(cleaned);
      return true;
    }

    var heapBuf = new char[token.Length];
    for (var k = 0; k < token.Length; k++)
    {
      if (token[k] != ',') heapBuf[len++] = token[k];
    }

    var heapCleaned = heapBuf.AsSpan(0, len).Trim();
    if (heapCleaned.IsEmpty)
    {
      parsed = 0f;
      return false;
    }

    parsed = ParseFloat(heapCleaned);
    return true;
  }

  private static float ParseFloat(ReadOnlySpan<char> value)
  {
    return float.Parse(value, FloatStyle, CultureInfo.InvariantCulture);
  }
}
