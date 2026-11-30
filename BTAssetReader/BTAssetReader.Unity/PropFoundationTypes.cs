using System;
using UnityEngine;

namespace BTAssetReader.Unity {
  public enum PropSnapToFloorMode {
    Centre,
    LowestCorner,
    HighestCorner
  }

  public enum PropFoundationStyle {
    None,
    Concrete,
    DarkMetal,
    Industrial
  }

  public enum PropFoundationShape {
    Box,
    Octagon
  }

  public sealed class PropFoundationSpec {
    public const float DefaultMargin = 1.5f;
    public const float MinMargin = 0f;
    public const float MaxMargin = 15f;

    public PropFoundationStyle Style { get; set; } = PropFoundationStyle.None;
    public PropFoundationShape Shape { get; set; } = PropFoundationShape.Box;
    public float Margin { get; set; } = DefaultMargin;

    public bool IsActive => Style != PropFoundationStyle.None;

    public PropFoundationSpec() { }

    public PropFoundationSpec(PropFoundationStyle style, PropFoundationShape shape, float margin) {
      Style = style;
      Shape = shape;
      Margin = ClampMargin(margin);
    }

    public static float ClampMargin(float margin) {
      if (float.IsNaN(margin) || float.IsInfinity(margin)) return DefaultMargin;
      return Mathf.Clamp(margin, MinMargin, MaxMargin);
    }

    public static PropSnapToFloorMode ParseSnapMode(string raw, PropSnapToFloorMode fallback = PropSnapToFloorMode.Centre) {
      if (string.IsNullOrWhiteSpace(raw)) return fallback;
      string cleaned = raw.Replace(" ", "").Trim();
      if (string.Equals(cleaned, "Center", StringComparison.OrdinalIgnoreCase)) return PropSnapToFloorMode.Centre;
      if (Enum.TryParse(cleaned, true, out PropSnapToFloorMode parsed) && Enum.IsDefined(typeof(PropSnapToFloorMode), parsed)) return parsed;
      return fallback;
    }

    public static PropFoundationStyle ParseStyle(string raw, PropFoundationStyle fallback = PropFoundationStyle.None) {
      if (string.IsNullOrWhiteSpace(raw)) return fallback;
      string cleaned = raw.Replace(" ", "").Trim();
      if (Enum.TryParse(cleaned, true, out PropFoundationStyle parsed) && Enum.IsDefined(typeof(PropFoundationStyle), parsed)) return parsed;
      return fallback;
    }

    public static PropFoundationShape ParseShape(string raw, PropFoundationShape fallback = PropFoundationShape.Box) {
      if (string.IsNullOrWhiteSpace(raw)) return fallback;
      string cleaned = raw.Replace(" ", "").Trim();
      if (Enum.TryParse(cleaned, true, out PropFoundationShape parsed) && Enum.IsDefined(typeof(PropFoundationShape), parsed)) return parsed;
      return fallback;
    }

    public static void GetStyleMaterialNames(PropFoundationStyle style, out string topMaterial, out string sideMaterial) {
      switch (style) {
        case PropFoundationStyle.DarkMetal:
          topMaterial = "envMatStct_asphalt_generic";
          sideMaterial = "envMatStct_darkMetal_generic";
          break;
        case PropFoundationStyle.Industrial:
          topMaterial = "envMatStct_darkMetal_generic";
          sideMaterial = "envMatStct_mediumMetal_generic";
          break;
        case PropFoundationStyle.Concrete:
        default:
          topMaterial = "envMatStct_asphalt_generic";
          sideMaterial = "envMatStct_concrete_generic";
          break;
      }
    }
  }

  public struct PropLocalFootprint {
    public float MinX;
    public float MaxX;
    public float MinZ;
    public float MaxZ;
    public float BearingY;

    public float Width => MaxX - MinX;
    public float Depth => MaxZ - MinZ;
    public Vector3 CenterOnBearing => new Vector3((MinX + MaxX) * 0.5f, BearingY, (MinZ + MaxZ) * 0.5f);

    public bool IsValid =>
      !float.IsNaN(MinX) && !float.IsNaN(MaxX) && !float.IsNaN(MinZ) && !float.IsNaN(MaxZ) && !float.IsNaN(BearingY) &&
      Width > 0.05f && Depth > 0.05f;
  }
}
