using System;
using System.Collections.Generic;
using System.Linq;
using Game.Prefabs;
using Game.UI.Editor;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Mathematics;

namespace CS2MCP
{
    /// <summary>
    /// Reads and edits the sub-objects of an asset (ObjectSubObjects), such as
    /// the Pedestrian Spawn Location at a building's entrance. Saves like
    /// SetAssetProperties: completely or not at all.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private const int kMaxSubObjectChanges = 100;

        private BridgeResponse GetSubObjects(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || !TryFindAsset(request, false, out PrefabBase prefab, out error))
            {
                return error;
            }
            request.Query.TryGetValue("query", out string query);
            ObjectSubObjectInfo[] all = CurrentSubObjects(prefab);
            var matches = all.Select((info, index) => (info, index))
                .Where(s => string.IsNullOrEmpty(query)
                    || (s.info.m_Object != null && s.info.m_Object.name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                .ToList();
            return BridgeResponse.Json(new
            {
                prefab = prefab.name,
                assetId = AssetId(prefab),
                editable = IsEditable(prefab),
                total = all.Length,
                matches = matches.Count,
                subObjects = matches.Take(200).Select(s => DescribeSubObject(s.info, s.index)).ToArray(),
                note = "positions are meters from the asset's origin: +z is its front (road side), y is up. rotation is around y in degrees, " +
                       "0 faces +z and 90 faces +x. parentMesh -1 = stands on the ground.",
            });
        }

        private BridgeResponse SetSubObjects(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || TransitToolsBusy(out error)
                || !TryFindAsset(request, true, out PrefabBase prefab, out error))
            {
                return error;
            }
            JArray add;
            try
            {
                request.Query.TryGetValue("add", out string json);
                add = string.IsNullOrEmpty(json) ? new JArray() : JArray.Parse(json);
            }
            catch (JsonException e)
            {
                return BridgeResponse.Error(400, "add must be a JSON array: " + e.Message);
            }
            request.Query.TryGetValue("remove", out string remove);
            request.TryGetBool("dryRun", out bool dryRun);
            if (add.Count == 0 && string.IsNullOrEmpty(remove))
            {
                return BridgeResponse.Error(400, "nothing to change; provide add and/or remove");
            }
            if (add.Count > kMaxSubObjectChanges)
            {
                return BridgeResponse.Error(400, $"at most {kMaxSubObjectChanges} sub-objects per request");
            }

            ObjectSubObjectInfo[] before = CurrentSubObjects(prefab);
            List<ObjectSubObjectInfo> after = before.ToList();
            int removed = string.IsNullOrEmpty(remove) ? 0
                : after.RemoveAll(s => s.m_Object != null && s.m_Object.name.Equals(remove, StringComparison.OrdinalIgnoreCase));
            if (removed == 0 && add.Count == 0)
            {
                return BridgeResponse.Error(404, $"the asset has no sub-object '{remove}'");
            }
            var warnings = new List<string>();
            int firstNew = after.Count;
            foreach (JToken token in add)
            {
                string problem = ReadSubObject(prefab, token, warnings, out ObjectSubObjectInfo info);
                if (problem != null)
                {
                    return BridgeResponse.Error(400, $"add[{after.Count - firstNew}]: {problem}; nothing was changed");
                }
                after.Add(info);
            }

            var edit = new AssetEdit(prefab);
            bool saved = false;
            try
            {
                if (!dryRun)
                {
                    if (after.Count == 0)
                    {
                        prefab.Remove<ObjectSubObjects>();
                    }
                    else
                    {
                        ObjectSubObjects component = prefab.AddOrGetComponent<ObjectSubObjects>();
                        edit.Set(component, typeof(ObjectSubObjects).GetField(nameof(ObjectSubObjects.m_SubObjects)), after.ToArray());
                    }
                    SaveAsset(prefab);
                    saved = true;
                    World.GetExistingSystemManaged<EditorErrorPanelSystem>()?.OnPrefabModified();
                    World.GetOrCreateSystemManaged<PrefabSystem>().UpdatePrefab(prefab);
                    Mod.Log.Info($"changed sub-objects of {prefab.name}: {removed} removed, {add.Count} added");
                }
                return BridgeResponse.Json(new
                {
                    prefab = prefab.name,
                    assetId = AssetId(prefab),
                    dryRun,
                    saved,
                    removed,
                    added = after.Skip(firstNew).Select((s, i) => DescribeSubObject(s, firstNew + i)).ToArray(),
                    totalBefore = before.Length,
                    totalAfter = after.Count,
                    warnings,
                    note = saved ? "saved to the asset file; the game applies it on the next frame" : "dry run: nothing was changed",
                });
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"changing sub-objects of {prefab.name} failed: {e}");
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

        private static ObjectSubObjectInfo[] CurrentSubObjects(PrefabBase prefab)
        {
            return prefab.TryGetExactly(out ObjectSubObjects component) && component.m_SubObjects != null
                ? component.m_SubObjects : Array.Empty<ObjectSubObjectInfo>();
        }

        /// <summary>Null when valid; otherwise what is wrong.</summary>
        private string ReadSubObject(PrefabBase owner, JToken token, List<string> warnings, out ObjectSubObjectInfo info)
        {
            info = null;
            if (!(token is JObject item))
            {
                return "must be an object";
            }
            string unknown = item.Properties().Select(p => p.Name)
                .FirstOrDefault(n => !new[] { "object", "x", "y", "z", "rotation", "probability", "parentMesh", "group" }.Contains(n));
            if (unknown != null)
            {
                return $"unknown field '{unknown}'";
            }
            string name = item["object"]?.Type == JTokenType.String ? (string)item["object"] : null;
            if (string.IsNullOrEmpty(name))
            {
                return "object must be the name of an object prefab";
            }
            List<PrefabBase> objects = AllPrefabs().Where(p => p is ObjectPrefab).ToList();
            var found = objects.FirstOrDefault(p => p.name.Equals(name, StringComparison.OrdinalIgnoreCase)) as ObjectPrefab;
            if (found == null)
            {
                // Only the start of each word, so that a typo further on still matches.
                string[] words = name.Split(new[] { ' ', '_' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(w => w.Substring(0, Math.Min(4, w.Length))).ToArray();
                IEnumerable<string> similar = objects.Select(p => p.name).Distinct()
                    .Select(n => (n, hits: words.Count(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)))
                    .Where(m => m.hits > 0).OrderByDescending(m => m.hits).ThenBy(m => m.n).Take(20).Select(m => m.n);
                return $"no object prefab '{name}'; similar: {string.Join(", ", similar)}";
            }
            if (found == owner || found is BuildingPrefab)
            {
                return "a building cannot be a sub-object here";
            }

            if (!TryNumber(item, "x", null, out float x) || !TryNumber(item, "z", null, out float z)
                || !TryNumber(item, "y", 0f, out float y) || !TryNumber(item, "rotation", 0f, out float rotation)
                || math.any(math.abs(new float3(x, y, z)) > 1000f))
            {
                return "x and z are required; x, y, z and rotation must be numbers and positions within 1000 m";
            }
            if (!TryNumber(item, "probability", 100f, out float probability) || probability < 1f || probability > 100f)
            {
                return "probability must be from 1 to 100";
            }
            if (!TryNumber(item, "parentMesh", -1f, out float parentMesh) || parentMesh < -1f
                || !TryNumber(item, "group", 0f, out float group) || group < -1f)
            {
                return "parentMesh and group must be -1 or more";
            }
            if (owner is BuildingPrefab building
                && (math.abs(x) > building.m_LotWidth * 4f || math.abs(z) > building.m_LotDepth * 4f))
            {
                warnings.Add($"{found.name} at ({x}, {z}) is outside the {building.m_LotWidth}x{building.m_LotDepth} lot");
            }
            info = new ObjectSubObjectInfo
            {
                m_Object = found,
                m_Position = new float3(x, y, z),
                m_Rotation = quaternion.RotateY(math.radians(rotation)),
                m_ParentMesh = (int)parentMesh,
                m_GroupIndex = (int)group,
                m_Probability = (int)probability,
            };
            return null;
        }

        private static bool TryNumber(JObject item, string key, float? fallback, out float value)
        {
            value = fallback ?? 0f;
            JToken token = item[key];
            if (token == null)
            {
                return fallback.HasValue;
            }
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
            {
                return false;
            }
            value = (float)token;
            return math.isfinite(value);
        }

        private static object DescribeSubObject(ObjectSubObjectInfo info, int index)
        {
            float3 forward = math.mul(info.m_Rotation, new float3(0f, 0f, 1f));
            return new
            {
                index,
                @object = info.m_Object != null ? info.m_Object.name : null,
                x = info.m_Position.x,
                y = info.m_Position.y,
                z = info.m_Position.z,
                rotation = Math.Round(math.degrees(math.atan2(forward.x, forward.z)) + 360.0, 1) % 360.0,
                probability = info.m_Probability,
                parentMesh = info.m_ParentMesh,
                group = info.m_GroupIndex,
            };
        }
    }
}
