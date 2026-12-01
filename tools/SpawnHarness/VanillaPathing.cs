using System;
using System.Collections.Generic;

namespace SpawnHarness;

public readonly struct Point : IEquatable<Point> {
  public readonly int X;
  public readonly int Z;
  public Point(int x, int z) { X = x; Z = z; }
  public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Z + b.Z);
  public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Z - b.Z);
  public bool Equals(Point other) => X == other.X && Z == other.Z;
  public override bool Equals(object obj) => obj is Point p && Equals(p);
  public override int GetHashCode() => HashCode.Combine(X, Z);
  public override string ToString() => $"({X},{Z})";
}

public struct Vec2 {
  public float X, Y;
  public Vec2(float x, float y) { X = x; Y = y; }
}

public struct Vec3 : IEquatable<Vec3> {
  public float X, Y, Z;
  public static readonly Vec3 Zero = new(0f, 0f, 0f);
  public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }

  public float SqrMagnitude => X * X + Y * Y + Z * Z;
  public float Magnitude => MathF.Sqrt(SqrMagnitude);
  public float FlatDistTo(Vec3 b) {
    float dx = X - b.X, dz = Z - b.Z;
    return MathF.Sqrt(dx * dx + dz * dz);
  }
  public float FlatSqrDistTo(Vec3 b) {
    float dx = X - b.X, dz = Z - b.Z;
    return dx * dx + dz * dz;
  }

  public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
  public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
  public static Vec3 operator *(Vec3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);
  public bool Equals(Vec3 o) => X == o.X && Y == o.Y && Z == o.Z;
  public override bool Equals(object obj) => obj is Vec3 v && Equals(v);
  public override int GetHashCode() => HashCode.Combine(X, Y, Z);
  public override string ToString() => $"({X:F1},{Y:F1},{Z:F1})";
}

public struct RectF {
  public float X, Y, Width, Height;
  public RectF(float x, float y, float w, float h) { X = x; Y = y; Width = w; Height = h; }
  public float XMin => X;
  public float XMax => X + Width;
  public float YMin => Y;
  public float YMax => Y + Height;
  public Vec2 Center => new(X + Width * 0.5f, Y + Height * 0.5f);
  public bool Contains(Vec2 p) => p.X >= XMin && p.X < XMax && p.Y >= YMin && p.Y < YMax;
  public bool Overlaps(RectF other) => other.XMax > XMin && other.XMin < XMax && other.YMax > YMin && other.YMin < YMax;

  public RectF GenerateUsableBoundary() {
    float mapBorderSize = 50f;
    float mapSize = 2048f;
    float halfMapWithoutBorder = (mapSize / 2f) - mapBorderSize; // 974
    RectF edgeOfMap = new(0f, 0f, mapSize - mapBorderSize * 2f, mapSize - mapBorderSize * 2f);
    RectF test = new(X + halfMapWithoutBorder, Y + halfMapWithoutBorder, Width, Height);
    if (!edgeOfMap.Overlaps(test)) return default;
    float x1 = MathF.Min(test.XMax, edgeOfMap.XMax);
    float x2 = MathF.Max(test.XMin, edgeOfMap.XMin);
    float y1 = MathF.Min(test.YMax, edgeOfMap.YMax);
    float y2 = MathF.Max(test.YMin, edgeOfMap.YMin);
    return new RectF(
      MathF.Min(x1, x2) - halfMapWithoutBorder,
      MathF.Min(y1, y2) - halfMapWithoutBorder,
      MathF.Max(0f, x1 - x2),
      MathF.Max(0f, y1 - y2)
    );
  }
}

public readonly struct HexPoint3 : IEquatable<HexPoint3> {
  public readonly int Q;
  public readonly int R;
  public readonly int Y;
  public HexPoint3(int q, int r, int y = 0) { Q = q; R = r; Y = y; }

  public HexPoint3 Step(int dir, int steps = 1) => dir switch {
    0 => new HexPoint3(Q, R - steps),
    1 => new HexPoint3(Q + steps, R - steps),
    2 => new HexPoint3(Q + steps, R),
    3 => new HexPoint3(Q, R + steps),
    4 => new HexPoint3(Q - steps, R + steps),
    5 => new HexPoint3(Q - steps, R),
    _ => throw new ArgumentException($"Invalid dir {dir}")
  };

  public static int Opposite(int d) => d switch {
    0 => 3, 1 => 4, 2 => 5, 3 => 0, 4 => 1, 5 => 2,
    _ => throw new ArgumentException($"Invalid dir {d}")
  };

  public bool Equals(HexPoint3 o) => Q == o.Q && R == o.R && Y == o.Y;
  public override bool Equals(object obj) => obj is HexPoint3 h && Equals(h);
  public override int GetHashCode() => ((17 * 31 + Q) * 31 + R) * 31 + Y;
  public static bool operator ==(HexPoint3 a, HexPoint3 b) => a.Equals(b);
  public static bool operator !=(HexPoint3 a, HexPoint3 b) => !a.Equals(b);
  public override string ToString() => $"[{Q},{R}]";
}

public sealed class HexGrid {
  public static readonly float SQRT_3 = MathF.Sqrt(3f);
  public static readonly float SQRT_3_OVER_2 = MathF.Sqrt(3f) / 2f;
  public float HexWidth { get; } = 24f;

  public Vec2 CartesianToHexAxial(Vec3 c) {
    float x = (c.X - c.Z / SQRT_3) / HexWidth;
    float y = c.Z * 2f / (SQRT_3 * HexWidth);
    return new Vec2(x, y);
  }

  public Vec3 HexAxialToCartesian(Vec2 axial) {
    float x = HexWidth * (axial.X + axial.Y / 2f);
    float z = HexWidth * SQRT_3_OVER_2 * axial.Y;
    return new Vec3(x, 0f, z);
  }

  public static Vec3 HexCubeRound(Vec3 c) {
    // Unity Mathf.Round uses round-to-even (MidpointRounding.ToEven)
    float rx = MathF.Round(c.X);
    float ry = MathF.Round(c.Y);
    float rz = MathF.Round(c.Z);
    float dx = MathF.Abs(rx - c.X);
    float dy = MathF.Abs(ry - c.Y);
    float dz = MathF.Abs(rz - c.Z);
    if (dx > dy && dx > dz) rx = -ry - rz;
    else if (dy > dz) ry = -rx - rz;
    else rz = -rx - ry;
    return new Vec3(rx, ry, rz);
  }

  public Vec2 HexAxialRound(Vec2 axial) {
    Vec3 cube = new(axial.X, -axial.X - axial.Y, axial.Y);
    Vec3 r = HexCubeRound(cube);
    return new Vec2(r.X, r.Z);
  }

  public HexPoint3 GetClosestHexPoint3OnGrid(Vec3 c) {
    Vec2 r = HexAxialRound(CartesianToHexAxial(c));
    return new HexPoint3((int)r.X, (int)r.Y);
  }

  public Vec3 HexPoint3ToCartesianWorld(HexPoint3 hex) => HexAxialToCartesian(new Vec2(hex.Q, hex.R));

  public Vec3 GetClosestHexLerpedPointOnGrid(MapData map, Vec3 pos) {
    Vec2 r = HexAxialRound(CartesianToHexAxial(pos));
    Vec3 snapped = HexAxialToCartesian(r);
    snapped.Y = map.GetLerpedHeightAt(snapped);
    return snapped;
  }

  public List<Vec3> GetGridPointsAroundPointWithinRadius(Vec3 cartesianPoint, int radius) {
    List<Vec3> list = new();
    Vec2 ax = CartesianToHexAxial(cartesianPoint);
    Vec3 center = HexCubeRound(new Vec3(ax.X, -ax.X - ax.Y, ax.Y));
    for (int i = -radius; i <= radius; i++) {
      for (int j = -radius; j <= radius; j++) {
        int k = -i - j;
        if (Math.Abs(k) <= radius) {
          list.Add(HexAxialToCartesian(new Vec2(center.X + i, center.Z + j)));
        }
      }
    }
    return list;
  }
}

public static class BresenhamLineUtil {
  public static List<Point> BresenhamLine(Point from, Point to, List<Point> scratch = null) {
    List<Point> list = scratch ?? new List<Point>(16);
    list.Clear();
    if (from.X == to.X && from.Z == to.Z) {
      list.Add(from);
      return list;
    }
    float dx = to.X - from.X;
    float dz = to.Z - from.Z;
    bool steep = MathF.Abs(dz) > MathF.Abs(dx);
    float err = 0f;
    if (steep) {
      float slope = MathF.Abs(dx / dz);
      int stepX = to.X > from.X ? 1 : -1;
      int stepZ = to.Z > from.Z ? 1 : -1;
      int curX = from.X;
      for (int z = from.Z; stepZ > 0 ? z <= to.Z : z >= to.Z; z += stepZ) {
        list.Add(new Point(curX, z));
        err += slope;
        while (err >= 0.5f) {
          curX += stepX;
          err -= 1f;
          list.Add(new Point(curX, z));
        }
      }
    } else {
      float slope = MathF.Abs(dz / dx);
      int stepZ = to.Z > from.Z ? 1 : -1;
      int stepX = to.X > from.X ? 1 : -1;
      int curZ = from.Z;
      for (int x = from.X; stepX > 0 ? x <= to.X : x >= to.X; x += stepX) {
        list.Add(new Point(x, curZ));
        err += slope;
        while (err >= 0.5f) {
          curZ += stepZ;
          err -= 1f;
          list.Add(new Point(x, curZ));
        }
      }
    }
    return list;
  }
}

public sealed class EncounterBoundary {
  public List<RectF> Rects { get; }
  public RectF SafeEnvelope { get; }
  public List<RectF> UsableRects { get; }
  public RectF UsableEnvelope { get; }

  public EncounterBoundary(List<RectF> rects) {
    Rects = rects;
    float minX = rects[0].XMin, maxX = rects[0].XMax, minZ = rects[0].YMin, maxZ = rects[0].YMax;
    for (int i = 1; i < rects.Count; i++) {
      minX = MathF.Min(minX, rects[i].XMin);
      maxX = MathF.Max(maxX, rects[i].XMax);
      minZ = MathF.Min(minZ, rects[i].YMin);
      maxZ = MathF.Max(maxZ, rects[i].YMax);
    }
    SafeEnvelope = new RectF(minX, minZ, maxX - minX, maxZ - minZ);
    UsableEnvelope = SafeEnvelope.GenerateUsableBoundary();
    UsableRects = new List<RectF>(rects.Count);
    for (int i = 0; i < rects.Count; i++) {
      RectF ur = rects[i].GenerateUsableBoundary();
      if (ur.Width > 0f && ur.Height > 0f) UsableRects.Add(ur);
    }
    if (UsableRects.Count == 0) UsableRects.Add(UsableEnvelope);
  }

  public bool IsInEncounterBounds(Vec3 pos) {
    Vec2 p = new(pos.X, pos.Z);
    for (int i = 0; i < Rects.Count; i++) {
      if (Rects[i].Contains(p)) return true;
    }
    return false;
  }

  // Exact vanilla buggy GetEncounterBoundaryRectBounds() for comparison tests!
  public RectF GetVanillaBuggyBounds() {
    float minX = 99999f, maxX = -99999f, minZ = 99999f, maxZ = -99999f;
    for (int i = 0; i < Rects.Count; i++) {
      minX = MathF.Min(minX, Rects[i].XMin);
      maxX = MathF.Max(maxX, Rects[i].XMax);
      minZ = MathF.Min(minX, Rects[i].YMin); // <--- VANILLA BUG: minX instead of minZ!
      maxZ = MathF.Max(maxZ, Rects[i].YMax);
    }
    return new RectF(minX, minZ, maxX - minX, maxZ - minZ);
  }
}

/// <summary>
/// Exact 1:1 port of BattleTech 1.9.1 PathNode + PathNodeGrid for Spider SDR-5V (pathingdef_light, Walking).
/// </summary>
public sealed class PathNode {
  public PathNode Parent;
  public Point Index;
  public Vec3 Position;
  public int Angle;
  public MapTerrainCell Cell;
  public int DepthInPath;
  public float CostToThisNode;
  public bool IsOpen;
  public bool IsClosed;
  public bool IsValidDestination;
}

public sealed class PathNodeGrid {
  // Exact Spider SDR-5V (pathingdef_light) + CombatGameConstants values
  public const float CapMinGrade = 0.1f;
  public const float CapMaxGrade = 0.8f;
  public const float CapMaxSteepness = 40.0f;
  public const float CapGradeMultiplier = 0.5f;
  public const float CapGradeMultMaxAsc = 99999.9f;
  public const float CapGradeMultMaxDesc = 99999.9f;
  public const float CapMoveCostNormal = 1.05f;
  public const float PathBlockerGradeMultiplier = 1.05f;
  public const float SpiderMaxWalkDistance = 210f;
  public const float CellDelta = 4f;
  public const float CellDeltaDiag = 4f * 1.414f;

  private static readonly Point IncX = new(1, 0);
  private static readonly Point DecX = new(-1, 0);
  private static readonly Point IncZ = new(0, 1);
  private static readonly Point DecZ = new(0, -1);

  private readonly MapData map;
  private readonly HexGrid hexGrid;
  private readonly EncounterBoundary boundary;
  private readonly List<Point> fbbScratch = new(32);

  public float OneXUnit { get; private set; }
  public float OneZUnit { get; private set; }
  private float oneUnitDiag;
  public float MaxGradeBlocker { get; private set; }
  public float MaxDistance { get; private set; }
  public int Width { get; private set; }
  public int Height { get; private set; }
  public Point Start { get; private set; }
  public Vec3 WorldPosOrigin { get; private set; }
  public PathNode StartNode { get; private set; }
  public List<PathNode> Open { get; } = new(512);
  private PathNode[,] nodes;
  private readonly PathNode[] neighbors = new PathNode[8];
  private bool originInBounds;

  public PathNodeGrid(MapData map, HexGrid hexGrid, EncounterBoundary boundary) {
    this.map = map;
    this.hexGrid = hexGrid;
    this.boundary = boundary;
    OneXUnit = hexGrid.HexWidth / 2f;
    OneZUnit = OneXUnit * MathF.Sqrt(3f) / 2f;
    oneUnitDiag = MathF.Sqrt(OneXUnit * OneXUnit + OneZUnit * OneZUnit);
    MaxGradeBlocker = CapMaxGrade * PathBlockerGradeMultiplier; // 0.84f
  }

  public void ResetPathGrid(Vec3 origin, float maxDistance = SpiderMaxWalkDistance) {
    MaxDistance = maxDistance;
    Width = (int)(maxDistance * 2f / OneXUnit) + 2;
    Height = (int)(maxDistance * 2f / OneZUnit) + 2;
    nodes = new PathNode[Width, Height];
    Start = new Point((int)MathF.Round(Width * 0.5f), (int)MathF.Round(Height * 0.5f));
    originInBounds = boundary.IsInEncounterBounds(origin);
    Vec3 snapped = hexGrid.HexPoint3ToCartesianWorld(hexGrid.GetClosestHexPoint3OnGrid(origin));
    snapped.Y = origin.Y;
    WorldPosOrigin = snapped;
    Open.Clear();
    StartNode = GetPathNode(Start.X, Start.Z, 0, null);
    StartNode.CostToThisNode = 0f;
    Open.Add(StartNode);
    StartNode.IsOpen = true;
  }

  private bool IsOutOfGrid(int x, int z) => x < 0 || x >= Width || z < 0 || z >= Height;

  private Vec3 GetPosFromIndex(int x, int z) => new(
    WorldPosOrigin.X + (x - Start.X) * OneXUnit,
    0f,
    WorldPosOrigin.Z + (z - Start.Z) * OneZUnit
  );

  private bool IsLegalWorldPathLocation(Vec3 pos) {
    int nx = (int)MathF.Round(pos.X / OneXUnit);
    int nz = (int)MathF.Round(pos.Z / OneZUnit);
    if (nz % 2 != 0) return false;
    bool oddRow = (nz % 4) != 0;
    if ((nx + (oddRow ? 1 : 0)) % 2 != 0) return false;
    return boundary.IsInEncounterBounds(pos);
  }

  private PathNode GetPathNode(int x, int z, int angle, PathNode from) {
    if (IsOutOfGrid(x, z)) return null;
    if (nodes[x, z] == null) {
      Vec3 pos = GetPosFromIndex(x, z);
      MapTerrainCell cell = map.GetCellAt(pos);
      if (cell == null) return null;
      pos.Y = cell.CachedHeight;
      nodes[x, z] = new PathNode {
        Parent = from,
        Index = new Point(x, z),
        Position = pos,
        Angle = angle,
        Cell = cell,
        CostToThisNode = from == null ? 0f : -999.9f,
        DepthInPath = from == null ? 0 : from.DepthInPath + 1,
        IsValidDestination = !originInBounds || IsLegalWorldPathLocation(pos)
      };
    }
    return nodes[x, z];
  }

  public PathNode GetValidPathNodeAt(Vec3 worldPos, float maxCost) {
    int x = (int)MathF.Round((worldPos.X - WorldPosOrigin.X) / OneXUnit) + Start.X;
    int z = (int)MathF.Round((worldPos.Z - WorldPosOrigin.Z) / OneZUnit) + Start.Z;
    return GetValidPathNodeAt(x, z, maxCost);
  }

  public PathNode GetValidPathNodeAt(int x, int z, float maxCost) {
    if (IsOutOfGrid(x, z)) return null;
    PathNode n = nodes[x, z];
    if (n != null && n.IsValidDestination && n.CostToThisNode > -0.01f && n.CostToThisNode < maxCost) {
      return n;
    }
    return null;
  }

  // Matches PathNodeGrid.GetClosestValidPathNode used by Pathing.UpdateFreePath -> HasPath
  public PathNode GetClosestValidPathNode(Vec3 pos, float maxCost) {
    Vec3 delta = pos - WorldPosOrigin;
    float mag = delta.Magnitude;
    if (mag > maxCost && mag > 0.0001f) {
      delta = delta * (maxCost / mag);
    }
    delta.Y = 0f;
    int cx = (int)MathF.Round(delta.X / OneXUnit) + Start.X;
    int cz = (int)MathF.Round(delta.Z / OneZUnit) + Start.Z;

    PathNode direct = GetValidPathNodeAt(pos, maxCost);
    if (direct != null) return direct;

    float bestScore = 99999.9f;
    PathNode best = null;
    for (int ring = 0; ring < Width / 2; ring++) {
      for (int j = 0; j <= ring * 2; j++) {
        for (int k = 0; k <= ring * 2; k++) {
          if (j != 0 && j != ring * 2 && k != 0 && k != ring * 2) continue;
          int gx = cx - ring + j;
          int gz = cz - ring + k;
          if (gx <= 0 || gx >= Width || gz <= 0 || gz >= Height) continue;
          PathNode cand = GetValidPathNodeAt(gx, gz, maxCost);
          if (cand != null && cand.CostToThisNode < bestScore) {
            float d = (cand.Position - pos).Magnitude;
            if (cand.CostToThisNode + d < bestScore) {
              bestScore = cand.CostToThisNode + d;
              best = cand;
            }
          }
        }
      }
      if (best != null) return best;
    }
    return null;
  }

  public bool HasLocalFreePath(Vec3 targetPos) {
    // Mirrors Pathing.UpdateFreePath -> PathNodeGrid.GetPathTo -> BuildPathFromEnd != null
    PathNode endNode = GetClosestValidPathNode(targetPos, MaxDistance);
    if (endNode == null) return false;
    if (endNode.Parent == null || (endNode.Index.X == Start.X && endNode.Index.Z == Start.Z)) return false;
    if ((endNode.Position - WorldPosOrigin).Magnitude < 1.0f) return false; // RotateInPlaceThreshold
    return true;
  }

  private static Point GetForwardDelta(int angle) => angle switch {
    0 => new Point(0, 1),
    1 => new Point(1, 1),
    2 => new Point(1, 0),
    3 => new Point(1, -1),
    4 => new Point(0, -1),
    5 => new Point(-1, -1),
    6 => new Point(-1, 0),
    7 => new Point(-1, 1),
    _ => new Point(0, 0)
  };

  public int UpdateBuild(int numThisFrame = 100) {
    int rem = numThisFrame;
    while (Open.Count > 0) {
      rem--;
      if (rem < 0) break;
      PathNode cur = Open[0];
      Open.RemoveAt(0);
      cur.IsOpen = false;
      if (cur.CostToThisNode < MaxDistance) {
        for (int i = 0; i < 8; i++) {
          Point d = GetForwardDelta(i);
          neighbors[i] = GetPathNode(cur.Index.X + d.X, cur.Index.Z + d.Z, i, cur);
        }
        for (int i = 0; i < 8; i++) {
          PathNode nb = neighbors[i];
          if (nb == null) continue;
          float newCost = cur.CostToThisNode + GetTerrainModifiedCost(cur, nb, MaxDistance - cur.CostToThisNode);
          if (!(nb.CostToThisNode > -1f) || !(nb.CostToThisNode < newCost)) {
            nb.Parent = cur;
            nb.CostToThisNode = newCost;
            nb.DepthInPath = cur.DepthInPath + 1;
            nb.Angle = i;
            if (!nb.IsOpen) {
              Open.Add(nb);
              nb.IsOpen = true;
              nb.IsClosed = false;
            }
          }
        }
      } else {
        if (cur.Parent != null) cur.Parent.IsClosed = true;
        nodes[cur.Index.X, cur.Index.Z] = null;
      }
    }
    return numThisFrame - rem;
  }

  public float FlatCostBetweenPathNodes(Point from, Point to) {
    int dx = Math.Abs(to.X - from.X);
    int dz = Math.Abs(to.Z - from.Z);
    if (dz == 0 && dx == 1) return OneXUnit;
    if (dx == 0 && dz == 1) return OneZUnit;
    if (dx == 1 && dz == 1) return oneUnitDiag;
    return 99999.9f;
  }

  private static float GetGradeModifier(float grade) {
    if (grade > CapMaxGrade) return CapGradeMultMaxAsc;
    if (grade > CapMinGrade) return 1f + grade * CapGradeMultiplier;
    if (grade < -CapMaxGrade) return CapGradeMultMaxDesc;
    return 1f;
  }

  private static float GetSteepnessMultiplier(float steepness, float grade) {
    if (steepness > CapMaxSteepness) {
      return grade > 0f ? CapGradeMultMaxAsc : CapGradeMultMaxDesc;
    }
    return 1f;
  }

  public float GetTerrainCost(MapTerrainCell cell) {
    if (cell == null) return CapMoveCostNormal;
    if (SplatMapInfo.IsImpassable(cell.TerrainMask)) return 99999.9f;
    DesignMaskInfo mask = map.GetPriorityDesignMask(cell);
    return mask != null ? mask.MoveCostMechLight : CapMoveCostNormal;
  }

  public float GetTerrainModifiedCost(PathNode from, PathNode to, float distAvailable) {
    float cost = FlatCostBetweenPathNodes(from.Index, to.Index);
    if (cost > distAvailable) return cost;
    float grade = (to.Position.Y - from.Position.Y) / cost;
    cost *= GetGradeModifier(grade) * GetTerrainCost(to.Cell);
    cost *= GetSteepnessMultiplier(to.Cell.CachedSteepness, grade);
    if (cost > distAvailable) return cost;
    if (FindBlockerReciprocal(from.Position, to.Position)) cost = 99999.9f;
    return cost;
  }

  public float GetTerrainModifiedCost(Vec3 from, Vec3 to) {
    MapTerrainCell toCell = map.GetCellAt(to);
    float flatDist = from.FlatDistTo(to);
    float grade = (to.Y - from.Y) / flatDist;
    float cost = flatDist * GetGradeModifier(grade) * GetTerrainCost(toCell);
    cost *= GetSteepnessMultiplier(toCell.CachedSteepness, grade);
    if (FindBlockerReciprocal(from, to)) cost = 99999.9f;
    return cost;
  }

  public static bool CheckForBlocker(float fromH, float toH, float maxGrade, float delta) {
    float grade = (toH - fromH) / delta;
    return grade > maxGrade || grade < -maxGrade;
  }

  public bool FindBlockerReciprocal(Vec3 from, Vec3 to) =>
    FindBlockerBetween(from, to) || FindBlockerBetween(to, from);

  public bool FindBlockerBetween(Vec3 from, Vec3 to) {
    Point idx1 = map.GetIndex(from);
    Point idx2 = map.GetIndex(to);
    // Note: vanilla has typo `!IsWithinBounds(idx1) || !IsWithinBounds(idx1)` - check both safely here
    if (!map.IsWithinBounds(idx1) || !map.IsWithinBounds(idx2)) return true;

    List<Point> line = BresenhamLineUtil.BresenhamLine(idx1, idx2, fbbScratch);
    if (line.Count < 3) return false;

    Point endPt = line[line.Count - 1];
    float endH = map.GetCellAt(endPt).CachedHeight;
    for (int i = -1; i <= 1; i++) {
      for (int j = -1; j <= 1; j++) {
        if (i == 0 && j == 0) continue;
        int nx = endPt.X + i;
        int nz = endPt.Z + j;
        if (map.IsWithinBounds(nx, nz)) {
          float nh = map.GetCellAt(nx, nz).CachedHeight;
          if (CheckForBlocker(endH, nh, MaxGradeBlocker, (i != 0 && j != 0) ? CellDeltaDiag : CellDelta)) {
            return true;
          }
        }
      }
    }

    float fromH = map.GetCellAt(line[0]).CachedHeight;
    for (int k = 1; k < line.Count; k++) {
      Point prev = line[k - 1];
      Point cur = line[k];
      float curH = map.GetCellAt(cur).CachedHeight;
      if (cur.Z == prev.Z) {
        if (CheckForBlocker(fromH, curH, MaxGradeBlocker, CellDelta)) return true;
        if (CheckForBlocker(fromH, map.GetCellAt(prev + IncZ).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
        if (CheckForBlocker(fromH, map.GetCellAt(prev + DecZ).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
      } else if (cur.X == prev.X) {
        if (CheckForBlocker(fromH, curH, MaxGradeBlocker, CellDelta)) return true;
        if (CheckForBlocker(fromH, map.GetCellAt(prev + DecX).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
        if (CheckForBlocker(fromH, map.GetCellAt(prev + IncX).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
      } else {
        if (CheckForBlocker(fromH, curH, MaxGradeBlocker, CellDeltaDiag)) return true;
        if (cur.X > prev.X) {
          if (CheckForBlocker(fromH, map.GetCellAt(prev + IncX).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
          if (cur.Z > prev.Z) {
            if (CheckForBlocker(fromH, map.GetCellAt(prev + IncZ).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
          } else if (cur.Z < prev.Z) {
            if (CheckForBlocker(fromH, map.GetCellAt(prev + DecZ).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
          }
        } else if (cur.X < prev.X) {
          if (CheckForBlocker(fromH, map.GetCellAt(prev + DecX).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
          if (cur.Z > prev.Z) {
            if (CheckForBlocker(fromH, map.GetCellAt(prev + IncZ).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
          } else if (cur.Z < prev.Z) {
            if (CheckForBlocker(fromH, map.GetCellAt(prev + DecZ).CachedHeight, MaxGradeBlocker, CellDelta)) return true;
          }
        }
      }
      fromH = curH;
    }
    return false;
  }
}

/// <summary>
/// Exact 1:1 port of vanilla BattleTech 1.9.1 DynamicLongRangePathfinder.FindPath.
/// </summary>
public static class VanillaLongRangePathfinder {
  public sealed class Pwc {
    public HexPoint3 Point;
    public float Cost;
    public float EstTotal;
    public Pwc(HexPoint3 p, float c, float e) { Point = p; Cost = c; EstTotal = e; }
  }

  public static List<HexPoint3> FindPath(
    HexPoint3 startHex,
    HexPoint3 snappedGoal,
    MapData map,
    HexGrid hexGrid,
    EncounterBoundary boundary,
    PathNodeGrid grid,
    float targetRadius,
    out int nodesPopped,
    int maxPops = 30000
  ) {
    nodesPopped = 0;
    Vec3 startWorld = hexGrid.HexPoint3ToCartesianWorld(startHex);
    bool keepInBounds = boundary.IsInEncounterBounds(startWorld);

    PriorityQueue<Pwc, float> heap = new();
    Dictionary<HexPoint3, float> bestCost = new(512);
    Dictionary<HexPoint3, Pwc> cameFrom = new(512);

    Vec3 goalWorld = hexGrid.HexPoint3ToCartesianWorld(snappedGoal);
    float bestGoalCost = float.MaxValue;
    bool found = false;
    Pwc bestGoalNode = null;

    Pwc startPwc = new(startHex, 0f, (goalWorld - startWorld).Magnitude);
    heap.Enqueue(startPwc, startPwc.EstTotal);
    bestCost[startHex] = 0f;
    cameFrom[startHex] = null;

    if (startHex == snappedGoal || startWorld.FlatDistTo(goalWorld) < targetRadius) {
      found = true;
      bestGoalCost = 0f;
      bestGoalNode = startPwc;
    }

    while (heap.Count > 0) {
      Pwc cur = heap.Dequeue();
      nodesPopped++;
      if (nodesPopped > maxPops) break;
      if (cur.EstTotal > bestGoalCost) continue;

      Vec3 curWorld = hexGrid.HexPoint3ToCartesianWorld(cur.Point);
      if (keepInBounds && !boundary.IsInEncounterBounds(curWorld)) continue;

      for (int k = 0; k < 6; k++) {
        HexPoint3 nbHex = cur.Point.Step(k);
        Vec3 nbWorld = hexGrid.HexPoint3ToCartesianWorld(nbHex);
        if (!map.IsWithinBounds(nbWorld) || grid.FindBlockerReciprocal(curWorld, nbWorld)) continue;

        // Note: vanilla passes y=0 world coords to GetTerrainModifiedCost!
        // That's why vanilla fails to detect grades across 24m hex steps except via FindBlockerReciprocal.
        float stepCost = grid.GetTerrainModifiedCost(curWorld, nbWorld);
        float newCost = cur.Cost + stepCost;
        if (newCost >= bestGoalCost) continue;
        if (bestCost.TryGetValue(nbHex, out float prevCost) && !(newCost < prevCost)) continue;

        bestCost[nbHex] = newCost;
        cameFrom[nbHex] = cur;

        if (nbHex == snappedGoal || (nbWorld - goalWorld).Magnitude < targetRadius) {
          if (newCost < bestGoalCost) {
            found = true;
            bestGoalCost = newCost;
            bestGoalNode = new Pwc(nbHex, newCost, 0f);
          }
        } else {
          float h = (goalWorld - nbWorld).Magnitude;
          heap.Enqueue(new Pwc(nbHex, newCost, newCost + h), newCost + h);
        }
      }
    }

    if (!found || bestGoalNode == null) return null;

    List<HexPoint3> result = new();
    HashSet<HexPoint3> seen = new();
    Pwc trace = bestGoalNode;
    result.Add(trace.Point);
    seen.Add(trace.Point);
    while (cameFrom.TryGetValue(trace.Point, out Pwc parent) && parent != null) {
      if (!seen.Add(parent.Point)) break;
      result.Add(parent.Point);
      trace = parent;
    }
    result.Reverse();

    // Vanilla danger trim
    while (result.Count > 0) {
      Vec3 wp = hexGrid.HexPoint3ToCartesianWorld(result[result.Count - 1]);
      MapTerrainCell cell = map.GetCellAt(wp);
      if (!SplatMapInfo.IsDropshipLandingZone(cell.TerrainMask)
          && !SplatMapInfo.IsDangerousLocation(cell.TerrainMask)
          && !SplatMapInfo.IsDropPodLandingZone(cell.TerrainMask)) {
        break;
      }
      result.RemoveAt(result.Count - 1);
    }

    return result;
  }
}
