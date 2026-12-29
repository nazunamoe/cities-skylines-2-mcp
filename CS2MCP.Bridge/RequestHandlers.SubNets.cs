using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Game.UI.Editor;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Mathematics;

namespace CS2MCP
{
    /// <summary>
    /// Reads and edits the networks that belong to an asset (ObjectSubNets),
    /// such as the invisible path from a building's entrance to the road.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private BridgeResponse GetSubNets(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || !TryFindAsset(request, false, out PrefabBase prefab, out error))
            {
                return error;
            }
            request.Query.TryGetValue("query", out string query);
            ObjectSubNetInfo[] all = CurrentSubNets(prefab);
            var matches = all.Select((info, index) => (info, index))
                .Where(s => string.IsNullOrEmpty(query)
                    || (s.info.m_NetPrefab != null && s.info.m_NetPrefab.name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                .ToList();
            return BridgeResponse.Json(new
            {
                prefab = prefab.name,
                assetId = AssetId(prefab),
                editable = IsEditable(prefab),
                lotMeters = prefab is BuildingPrefab lot ? new { width = lot.m_LotWidth * 8, depth = lot.m_LotDepth * 8 } : null,
                total = all.Length,
                matches = matches.Count,
                subNets = matches.Take(200).Select(s => DescribeSubNet(s.info, s.index)).ToArray(),
                note = "one entry per segment; segments with the same node number are joined there. Meters from the asset's origin: " +
                       "+z is its front (road side), so the front edge of the lot is z = depth / 2.",
            });
        }

        private BridgeResponse SetSubNets(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || TransitToolsBusy(out error)
                || !TryFindAsset(request, true, out PrefabBase prefab, out error))
            {
                return error;
            }
            request.Query.TryGetValue("net", out string netName);
            request.Query.TryGetValue("points", out string pointsJson);
            request.Query.TryGetValue("remove", out string remove);
            request.TryGetBool("smooth", out bool smooth);
            request.TryGetBool("dryRun", out bool dryRun);
            bool adding = !string.IsNullOrEmpty(pointsJson);
            if (!adding && string.IsNullOrEmpty(remove))
            {
                return BridgeResponse.Error(400, "nothing to change; provide net and points, and/or remove");
            }

            ObjectSubNetInfo[] before = CurrentSubNets(prefab);
            List<ObjectSubNetInfo> after = before.ToList();
            int removed = string.IsNullOrEmpty(remove) ? 0
                : after.RemoveAll(s => s.m_NetPrefab != null && s.m_NetPrefab.name.Equals(remove, StringComparison.OrdinalIgnoreCase));
            if (removed == 0 && !adding)
            {
                return BridgeResponse.Error(404, $"the asset has no network '{remove}'");
            }
            var warnings = new List<string>();
            int firstNew = after.Count;
            if (adding)
            {
                string problem = string.IsNullOrEmpty(netName) ? "is required" : FindReference(typeof(NetPrefab), new JValue(netName), out _);
                if (problem != null)
                {
                    return BridgeResponse.Error(400, $"net {problem}; nothing was changed");
                }
                FindReference(typeof(NetPrefab), new JValue(netName), out PrefabBase net);
                problem = ReadPathPoints(pointsJson, out float3[] points);
                if (problem != null)
                {
                    return BridgeResponse.Error(400, $"points {problem}; nothing was changed");
                }
                if (prefab is BuildingPrefab building
                    && points.Any(p => math.abs(p.x) > building.m_LotWidth * 4f + 0.01f || math.abs(p.z) > building.m_LotDepth * 4f + 0.01f))
                {
                    warnings.Add($"the path leaves the {building.m_LotWidth}x{building.m_LotDepth} lot");
                }
                int node = after.Select(s => math.cmax(s.m_NodeIndex)).DefaultIfEmpty(-1).Max() + 1;
                for (int i = 0; i + 1 < points.Length; i++)
                {
                    after.Add(new ObjectSubNetInfo
                    {
                        m_NetPrefab = (NetPrefab)net,
                        m_BezierCurve = smooth
                            ? NetUtils.FitCurve(points[i], PathTangent(points, i), PathTangent(points, i + 1), points[i + 1])
                            : NetUtils.StraightCurve(points[i], points[i + 1]),
                        m_NodeIndex = new int2(node + i, node + i + 1),
                        m_ParentMesh = new int2(-1, -1),
                        m_Upgrades = Array.Empty<NetPieceRequirements>(),
                    });
                }
            }

            var edit = new AssetEdit(prefab);
            bool saved = false;
            try
            {
                if (!dryRun)
                {
                    if (after.Count == 0)
                    {
                        prefab.Remove<ObjectSubNets>();
                    }
                    else
                    {
                        ObjectSubNets component = prefab.AddOrGetComponent<ObjectSubNets>();
                        edit.Set(component, typeof(ObjectSubNets).GetField(nameof(ObjectSubNets.m_SubNets)), after.ToArray());
                    }
                    SaveAsset(prefab);
                    saved = true;
                    World.GetExistingSystemManaged<EditorErrorPanelSystem>()?.OnPrefabModified();
                    World.GetOrCreateSystemManaged<PrefabSystem>().UpdatePrefab(prefab);
                    Mod.Log.Info($"changed networks of {prefab.name}: {removed} removed, {after.Count - firstNew} added");
                }
                return BridgeResponse.Json(new
                {
                    prefab = prefab.name,
                    assetId = AssetId(prefab),
                    dryRun,
                    saved,
                    removed,
                    added = after.Skip(firstNew).Select((s, i) => DescribeSubNet(s, firstNew + i)).ToArray(),
                    totalBefore = before.Length,
                    totalAfter = after.Count,
                    warnings,
                    note = saved ? "saved to the asset file; the game applies it on the next frame" : "dry run: nothing was changed",
                });
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"changing networks of {prefab.name} failed: {e}");
                return BridgeResponse.Error(500, saved
                    ? $"the asset was saved but the game did not take it over: {e.Message}; restart the editor"
                    : $"could not save the asset: {e.Message}; the asset in memory was restored");
            }
            finally
            {
                if (!saved)
                {
                    edit.Rollback();
                }
            }
        }

        private static ObjectSubNetInfo[] CurrentSubNets(PrefabBase prefab)
        {
            return prefab.TryGetExactly(out ObjectSubNets component) && component.m_SubNets != null
                ? component.m_SubNets : Array.Empty<ObjectSubNetInfo>();
        }

        private static float3 PathTangent(float3[] points, int i)
        {
            return math.normalizesafe(points[math.min(i + 1, points.Length - 1)] - points[math.max(i - 1, 0)]);
        }

        /// <summary>Null when valid; otherwise what is wrong.</summary>
        private static string ReadPathPoints(string json, out float3[] points)
        {
            points = null;
            JArray array;
            try
            {
                array = JArray.Parse(json);
            }
            catch (JsonException e)
            {
                return "must be a JSON array: " + e.Message;
            }
            if (array.Count < 2 || array.Count > 50)
            {
                return "must have 2 to 50 points";
            }
            var result = new List<float3>();
            foreach (JToken token in array)
            {
                if (!(token is JObject item) || !TryNumber(item, "x", null, out float x) || !TryNumber(item, "z", null, out float z)
                    || !TryNumber(item, "y", 0f, out float y) || math.any(math.abs(new float3(x, y, z)) > 1000f))
                {
                    return "must be objects with numbers x, z and optionally y, within 1000 m";
                }
                var point = new float3(x, y, z);
                if (result.Count > 0 && math.distance(result[result.Count - 1], point) < 1f)
                {
                    return "must be at least 1 m apart";
                }
                result.Add(point);
            }
            points = result.ToArray();
            return null;
        }

        private static object DescribeSubNet(ObjectSubNetInfo info, int index)
        {
            Bezier4x3 c = info.m_BezierCurve;
            object Point(float3 p) => new { x = p.x, y = p.y, z = p.z };
            return new
            {
                index,
                net = info.m_NetPrefab != null ? info.m_NetPrefab.name : null,
                start = Point(c.a),
                end = Point(c.d),
                length = Math.Round(MathUtils.Length(c), 2),
                nodes = new[] { info.m_NodeIndex.x, info.m_NodeIndex.y },
                parentMesh = new[] { info.m_ParentMesh.x, info.m_ParentMesh.y },
            };
        }
    }
}
