using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.IO.AssetDatabase;
using Game.Prefabs;
using Game.Objects;
using Unity.Collections;
using Unity.IO.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace CS2MCP
{
    /// <summary>Plans a walkway around an asset's own model; see <see cref="EntrancePath"/>.</summary>
    public sealed partial class RequestHandlers
    {
        private const int kMaxPlanLot = 60;

        private BridgeResponse PlanAssetPath(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || !TryFindAsset(request, false, out PrefabBase prefab, out error))
            {
                return error;
            }
            if (!(prefab is BuildingPrefab building))
            {
                return BridgeResponse.Error(400, "only buildings have a lot and an entrance");
            }
            if (!request.TryGetFloat("x", out float x) || !request.TryGetFloat("z", out float z)
                || float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(z) || float.IsInfinity(z))
            {
                return BridgeResponse.Error(400, "provide x and z of the entrance, in metres from the asset's origin");
            }
            double? facing = null;
            if (request.Query.ContainsKey("facing"))
            {
                if (!request.TryGetFloat("facing", out float degrees) || float.IsNaN(degrees) || float.IsInfinity(degrees))
                {
                    return BridgeResponse.Error(400, "facing must be a number of degrees");
                }
                facing = degrees;
            }
            if (!request.Query.TryGetValue("edge", out string edge))
            {
                edge = "front";
            }
            if (edge != "nearest" && !EntrancePath.Edges.Contains(edge))
            {
                return BridgeResponse.Error(400, "edge must be front, back, left, right or nearest");
            }
            int width = request.TryGetInt("lotWidth", out int w) ? w : building.m_LotWidth;
            int depth = request.TryGetInt("lotDepth", out int d) ? d : building.m_LotDepth;
            if (width < 1 || depth < 1 || width > kMaxPlanLot || depth > kMaxPlanLot)
            {
                return BridgeResponse.Error(400, $"the lot must be 1 to {kMaxPlanLot} cells wide and deep");
            }

            var plan = new EntrancePath(width, depth);
            float3 min = float.MaxValue, max = float.MinValue;
            try
            {
                int meshes = 0;
                foreach (ObjectMeshInfo info in building.m_Meshes ?? Array.Empty<ObjectMeshInfo>())
                {
                    if (info?.m_Mesh is RenderPrefab mesh && mesh.hasGeometryAsset && info.m_RequireState == ObjectState.None)
                    {
                        ReadGroundFloor(mesh.geometryAsset, info, plan, ref min, ref max);
                        meshes++;
                    }
                }
                if (meshes == 0)
                {
                    return BridgeResponse.Error(400, $"'{prefab.name}' has no model of its own to plan around");
                }
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"reading the model of {prefab.name} failed: {e}");
                return BridgeResponse.Error(500, "could not read the model: " + e.Message);
            }
            EntrancePath.Result result = plan.Plan(x, z, facing, edge, out string problem);
            if (result == null)
            {
                return BridgeResponse.Error(400, $"{problem}. Ground floor from above, 1 m per character, front (+z) at the bottom, +x at the left:\n"
                    + string.Join("\n", plan.Map(new[] { new EntrancePath.Point(x, z) })));
            }
            var warnings = new List<string>();
            if (min.x < width * -4f - 0.1f || max.x > width * 4f + 0.1f || min.z < depth * -4f - 0.1f || max.z > depth * 4f + 0.1f)
            {
                warnings.Add($"the model ({max.x - min.x:0.0} x {max.z - min.z:0.0} m) is larger than the {width}x{depth} lot ({width * 8} x {depth * 8} m)");
            }
            return BridgeResponse.Json(new
            {
                prefab = prefab.name,
                assetId = AssetId(prefab),
                lot = new { width, depth },
                points = result.Points.Select(p => new { x = p.X, z = p.Z }).ToArray(),
                edge = result.Edge,
                length = result.Length,
                wallClearance = result.WallClearance,
                map = plan.Map(result.Points),
                warnings,
                note = "nothing was changed; pass points to /editor/asset/subnets/set. map: 1 m per character, front (+z) at the bottom, " +
                       "+x at the left, # building, E entrance, * path. Sub-objects such as fences are not considered.",
            });
        }

        /// <summary>Reads a copy of the mesh file, since the game keeps no readable mesh.</summary>
        private static void ReadGroundFloor(GeometryAsset geometry, ObjectMeshInfo place, EntrancePath plan, ref float3 min, ref float3 max)
        {
            AsyncReadDescriptor file = geometry.database.GetAsyncReadDescriptor(geometry.id);
            var data = default(GeometryAsset.Data);
            var loading = default(GeometryAsset.Loading);
            try
            {
                GeometryAsset.LoadSync(file, GeometryAsset.Attribute.Position, ref data, ref loading);
                quaternion turn = math.lengthsq(place.m_Rotation.value) > 0f ? place.m_Rotation : quaternion.identity;
                var corners = new double[9];
                for (int m = 0; m < data.meshCount; m++)
                {
                    GeometryAsset.GetAttributeFormat(ref data, m, VertexAttribute.Position, out VertexAttributeFormat format, out int dimension);
                    if (format != VertexAttributeFormat.Float32 || dimension != 3)
                    {
                        throw new NotSupportedException($"positions are stored as {format} x {dimension}");
                    }
                    var vertices = new float3[GeometryAsset.GetVertexCount(ref data, m)];
                    NativeSlice<float3> stored = GeometryAsset.GetAttributeData(ref data, m, VertexAttribute.Position).SliceConvert<float3>();
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        vertices[i] = place.m_Position + math.mul(turn, stored[i]);
                        min = math.min(min, vertices[i]);
                        max = math.max(max, vertices[i]);
                    }
                    bool wide = GeometryAsset.GetIndexFormat(ref data, m) == IndexFormat.UInt32;
                    NativeArray<byte> raw = GeometryAsset.GetIndices(ref data, m);
                    NativeArray<uint> large = wide ? raw.Reinterpret<uint>(1) : default;
                    NativeArray<ushort> small = wide ? default : raw.Reinterpret<ushort>(1);
                    int count = GeometryAsset.GetIndicesCount(ref data, m);
                    for (int i = 0; i + 2 < count; i += 3)
                    {
                        float low = float.MaxValue, high = float.MinValue;
                        for (int k = 0; k < 3; k++)
                        {
                            float3 v = vertices[wide ? (int)large[i + k] : small[i + k]];
                            low = math.min(low, v.y);
                            high = math.max(high, v.y);
                            corners[k * 3] = v.x;
                            corners[k * 3 + 1] = v.y;
                            corners[k * 3 + 2] = v.z;
                        }
                        if (low < EntrancePath.High && high > EntrancePath.Low)
                        {
                            plan.AddTriangle(corners);
                        }
                    }
                }
            }
            finally
            {
                loading.Dispose();
                data.Dispose();
                // Unity keeps files open after reading, and an open file cannot be replaced by the next import.
                AsyncReadManager.CloseCachedFileAsync(file.path).Complete();
            }
        }
    }
}
