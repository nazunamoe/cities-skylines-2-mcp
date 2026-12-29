using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.IO.AssetDatabase;
using Game.Economy;
using Game.Prefabs;
using Game.UI.Editor;
using Game.UI.Widgets;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace CS2MCP
{
    /// <summary>
    /// Reads and edits the components of the player's own assets, as the
    /// editor's inspector does: change the fields, save the asset file, then
    /// PrefabSystem.UpdatePrefab. A request is applied completely or not at all.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private static readonly Dictionary<string, string[]> kPropertyAliases =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["households"] = new[] { "BuildingProperties.m_ResidentialProperties" },
                ["spaceMultiplier"] = new[] { "BuildingProperties.m_SpaceMultiplier" },
                ["sells"] = new[] { "BuildingProperties.m_AllowedSold" },
                ["uses"] = new[] { "BuildingProperties.m_AllowedInput" },
                ["makes"] = new[] { "BuildingProperties.m_AllowedManufactured" },
                ["stores"] = new[] { "BuildingProperties.m_AllowedStored" },
                // Both write the same game value, so they are kept equal.
                ["xp"] = new[] { "SignatureBuilding.m_XPReward", "PlaceableObject.m_XPReward" },
                ["constructionCost"] = new[] { "PlaceableObject.m_ConstructionCost" },
                ["zone"] = new[] { "PlaceableZonedBuilding.m_ZoneType", "SpawnableBuilding.m_ZoneType" },
                ["level"] = new[] { "SpawnableBuilding.m_Level" },
                ["upkeep"] = new[] { "ServiceConsumption.m_Upkeep" },
                ["electricity"] = new[] { "ServiceConsumption.m_ElectricityConsumption" },
                ["water"] = new[] { "ServiceConsumption.m_WaterConsumption" },
                ["garbage"] = new[] { "ServiceConsumption.m_GarbageAccumulation" },
                ["uiGroup"] = new[] { "UIObject.m_Group" },
            };

        private static readonly HashSet<string> kNonNegativeFields = new HashSet<string>
        {
            "m_ResidentialProperties", "m_XPReward", "m_Upkeep", "m_ElectricityConsumption",
            "m_WaterConsumption", "m_GarbageAccumulation", "m_TelecomNeed",
        };

        private static readonly HashSet<string> kPositiveFields = new HashSet<string>
        {
            "m_SpaceMultiplier", "m_LotWidth", "m_LotDepth",
        };

        /// <summary>The state to return to when a request fails half-way or is a dry run.</summary>
        private sealed class AssetEdit
        {
            private readonly PrefabBase m_Prefab;
            private readonly List<ComponentBase> m_Components;
            private readonly List<(ComponentBase owner, FieldInfo field, object before)> m_Fields =
                new List<(ComponentBase, FieldInfo, object)>();
            private readonly HashSet<(ComponentBase, FieldInfo)> m_Requested = new HashSet<(ComponentBase, FieldInfo)>();

            public AssetEdit(PrefabBase prefab)
            {
                m_Prefab = prefab;
                m_Components = new List<ComponentBase>(prefab.components);
            }

            /// <summary>False when the request already set this field. Defaults of a conversion do not count.</summary>
            public bool Request(ComponentBase owner, FieldInfo field)
            {
                return m_Requested.Add((owner, field));
            }

            public void Set(ComponentBase owner, FieldInfo field, object value)
            {
                m_Fields.Add((owner, field, field.GetValue(owner)));
                field.SetValue(owner, value);
            }

            public void Rollback()
            {
                for (int i = m_Fields.Count - 1; i >= 0; i--)
                {
                    m_Fields[i].field.SetValue(m_Fields[i].owner, m_Fields[i].before);
                }
                m_Prefab.components.Clear();
                m_Prefab.components.AddRange(m_Components);
            }
        }

        private BridgeResponse GetAssetProperties(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || !TryFindAsset(request, false, out PrefabBase prefab, out error))
            {
                return error;
            }
            return BridgeResponse.Json(new
            {
                prefab = prefab.name,
                assetId = AssetId(prefab),
                type = prefab.GetType().Name,
                editable = IsEditable(prefab),
                file = prefab.asset?.path,
                properties = NamedProperties(prefab),
                components = AllComponents(prefab).Select(c => new
                {
                    name = c.GetType().Name,
                    active = c.active,
                    fields = EditorFields(c.GetType()).ToDictionary(f => f.Name, f => DescribeValue(f.GetValue(c))),
                }).ToArray(),
                effective = EffectiveValues(prefab),
                warnings = PropertyWarnings(prefab),
                note = "properties: short names usable in changes. effective: what the game uses now, including values taken from the zone.",
            });
        }

        private BridgeResponse SetAssetProperties(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || TransitToolsBusy(out error)
                || !TryFindAsset(request, true, out PrefabBase prefab, out error))
            {
                return error;
            }
            JObject changes;
            try
            {
                request.Query.TryGetValue("changes", out string json);
                changes = string.IsNullOrEmpty(json) ? new JObject() : JObject.Parse(json);
            }
            catch (JsonException e)
            {
                return BridgeResponse.Error(400, "changes must be a JSON object: " + e.Message);
            }
            request.TryGetBool("makeSignature", out bool makeSignature);
            request.TryGetBool("dryRun", out bool dryRun);
            if (changes.Count == 0 && !makeSignature)
            {
                return BridgeResponse.Error(400, "nothing to change; provide changes and/or makeSignature=true");
            }

            Dictionary<string, object> before = Flatten(prefab);
            var warnings = new List<string>();
            var edit = new AssetEdit(prefab);
            bool saved = false;
            try
            {
                string problem = makeSignature ? MakeSignature(prefab, edit, changes, warnings) : null;
                foreach (JProperty change in changes.Properties())
                {
                    problem = problem ?? ApplyChange(prefab, edit, change.Name, change.Value);
                }
                if (problem != null)
                {
                    return BridgeResponse.Error(400, problem + "; nothing was changed");
                }
                warnings.AddRange(PropertyWarnings(prefab));
                Dictionary<string, object> after = Flatten(prefab);
                var changed = before.Keys.Union(after.Keys)
                    .Select(key => new
                    {
                        property = key,
                        before = before.TryGetValue(key, out object b) ? b : "(absent)",
                        after = after.TryGetValue(key, out object a) ? a : "(absent)",
                    })
                    .Where(c => JsonConvert.SerializeObject(c.before) != JsonConvert.SerializeObject(c.after))
                    .ToArray();
                if (!dryRun && changed.Length > 0)
                {
                    SaveAsset(prefab);
                    saved = true;
                    World.GetExistingSystemManaged<EditorErrorPanelSystem>()?.OnPrefabModified();
                    World.GetOrCreateSystemManaged<PrefabSystem>().UpdatePrefab(prefab);
                    Mod.Log.Info($"changed asset {prefab.name}: {string.Join(", ", changed.Select(c => c.property))}");
                }
                return BridgeResponse.Json(new
                {
                    prefab = prefab.name,
                    assetId = AssetId(prefab),
                    dryRun,
                    saved,
                    changed,
                    warnings,
                    note = saved
                        ? "saved to the asset file; the game applies it on the next frame, check effective with /editor/asset"
                        : dryRun ? "dry run: nothing was changed" : "all values were already set",
                });
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"changing asset {prefab.name} failed: {e}");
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

        /// <summary>
        /// Saves the asset and throws if that failed: the game only logs such
        /// errors and may leave a truncated file, so the old file is put back.
        /// </summary>
        private static void SaveAsset(PrefabBase prefab)
        {
            PrefabAsset asset = prefab.asset;
            if (!ReferenceEquals(asset.GetInstance<PrefabBase>(), prefab))
            {
                throw new InvalidOperationException("the asset file is not linked to the loaded asset");
            }
            byte[] backup = File.ReadAllBytes(asset.path);
            asset.MarkDirty();
            asset.Save();
            // Only a completed save clears the flag.
            if (asset.isDirty)
            {
                File.WriteAllBytes(asset.path, backup);
                throw new IOException("the game could not write the file, see its AssetDatabase log; the old file was restored");
            }
        }

        /// <summary>Turns a zoned or plain building into a signature building, with its current properties.</summary>
        private string MakeSignature(PrefabBase prefab, AssetEdit edit, JObject changes, List<string> warnings)
        {
            if (!(prefab is BuildingPrefab))
            {
                return "only buildings can become signature buildings";
            }
            if (prefab.Has<SignatureBuilding>())
            {
                return "this is a signature building already";
            }
            if (prefab.Has<CityServiceBuilding>() || prefab.Has<ServiceObject>())
            {
                return "city service buildings cannot become signature buildings";
            }
            ZonePrefab zone = prefab.TryGetExactly(out SpawnableBuilding spawnable) ? spawnable.m_ZoneType
                : prefab.TryGetExactly(out PlaceableZonedBuilding placeable) ? placeable.m_ZoneType : null;
            JToken zoneChange = changes.GetValue("zone", StringComparison.OrdinalIgnoreCase);
            if (zoneChange != null)
            {
                string problem = FindReference(typeof(ZonePrefab), zoneChange, out PrefabBase found);
                if (problem != null)
                {
                    return "zone " + problem;
                }
                zone = (ZonePrefab)found;
            }
            if (zone == null)
            {
                return "a signature building needs a zone; add zone to changes";
            }

            // Before the zone level goes away: it determines the number of households.
            EnsureBuildingProperties(prefab);
            prefab.Remove<SpawnableBuilding>();
            PlaceableZonedBuilding zoned = prefab.AddOrGetComponent<PlaceableZonedBuilding>();
            if (zoneChange == null)
            {
                edit.Set(zoned, typeof(PlaceableZonedBuilding).GetField(nameof(PlaceableZonedBuilding.m_ZoneType)), zone);
            }
            prefab.AddOrGetComponent<Game.Prefabs.UniqueObject>();
            prefab.AddComponent<SignatureBuilding>();
            if (prefab.TryGetExactly(out PlaceableObject placeableObject))
            {
                edit.Set(placeableObject, typeof(PlaceableObject).GetField(nameof(PlaceableObject.m_XPReward)),
                    prefab.GetComponent<SignatureBuilding>().m_XPReward);
            }

            UIObject ui = prefab.AddOrGetComponent<UIObject>();
            if (changes.GetValue("uiGroup", StringComparison.OrdinalIgnoreCase) == null)
            {
                string groupName = "Signatures" + (zone.m_Office ? "Office" : zone.m_AreaType.ToString());
                if (FindReference(typeof(UIGroupPrefab), groupName, out PrefabBase group) == null)
                {
                    edit.Set(ui, typeof(UIObject).GetField(nameof(UIObject.m_Group)), group);
                }
                else
                {
                    warnings.Add($"no menu group '{groupName}'; set uiGroup so that the building appears among the signature buildings");
                }
            }
            return null;
        }

        /// <summary>
        /// Adds BuildingProperties with the values that the building has from its
        /// zone, since the component replaces all of them and not only one.
        /// </summary>
        private bool EnsureBuildingProperties(PrefabBase prefab)
        {
            if (prefab.Has<BuildingProperties>())
            {
                return true;
            }
            if (!TryGetPrefabData(prefab, out BuildingPropertyData data))
            {
                if (!(prefab is BuildingPrefab))
                {
                    return false;
                }
                data = new BuildingPropertyData { m_SpaceMultiplier = 1f, m_AllowedInput = EconomyUtils.GetAllResources() };
            }
            BuildingProperties properties = prefab.AddComponent<BuildingProperties>();
            properties.m_ResidentialProperties = data.m_ResidentialProperties;
            properties.m_SpaceMultiplier = data.m_SpaceMultiplier;
            properties.m_AllowedSold = ToEditorResources(data.m_AllowedSold);
            // An empty list means all resources here.
            properties.m_AllowedInput = data.m_AllowedInput == EconomyUtils.GetAllResources()
                ? Array.Empty<ResourceInEditor>() : ToEditorResources(data.m_AllowedInput);
            properties.m_AllowedManufactured = ToEditorResources(data.m_AllowedManufactured);
            properties.m_AllowedStored = ToEditorResources(data.m_AllowedStored);
            return true;
        }

        private static ResourceInEditor[] ToEditorResources(Resource resources)
        {
            return Enum.GetValues(typeof(ResourceInEditor)).Cast<ResourceInEditor>()
                .Where(r => r != ResourceInEditor.NoResource && r != ResourceInEditor.Count
                    && (EconomyUtils.GetResource(r) & resources) != Resource.NoResource)
                .ToArray();
        }

        private string ApplyChange(PrefabBase prefab, AssetEdit edit, string key, JToken value)
        {
            bool isAlias = kPropertyAliases.TryGetValue(key, out string[] targets);
            targets = targets ?? new[] { key };
            if (targets[0].StartsWith("BuildingProperties.", StringComparison.OrdinalIgnoreCase)
                && (prefab.Has<PlaceableZonedBuilding>() || prefab.Has<SpawnableBuilding>()))
            {
                EnsureBuildingProperties(prefab);
            }

            int applied = 0;
            foreach (string target in targets)
            {
                string[] parts = target.Split('.');
                if (parts.Length != 2)
                {
                    return $"unknown property '{key}'; use {string.Join(", ", kPropertyAliases.Keys)} or Component.field";
                }
                ComponentBase component = AllComponents(prefab)
                    .FirstOrDefault(c => c.GetType().Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
                if (component == null)
                {
                    if (isAlias && targets.Length > 1)
                    {
                        continue;
                    }
                    return $"cannot set '{key}': the asset has no {parts[0]} component";
                }
                FieldInfo field = EditorFields(component.GetType()).FirstOrDefault(f =>
                    f.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase)
                    || f.Name.Equals("m_" + parts[1], StringComparison.OrdinalIgnoreCase));
                if (field == null)
                {
                    return $"{component.GetType().Name} has no editable field '{parts[1]}'";
                }

                object converted;
                string problem;
                if (typeof(PrefabBase).IsAssignableFrom(field.FieldType))
                {
                    problem = FindReference(field.FieldType, value, out PrefabBase reference);
                    converted = reference;
                }
                else
                {
                    AssetFieldValue.TryConvert(field.FieldType, ToPlain(value), out converted, out problem);
                    problem = problem ?? CheckRange(field, converted);
                }
                if (problem != null)
                {
                    return $"{key} {problem}";
                }
                if (!edit.Request(component, field))
                {
                    return $"'{key}' sets {component.GetType().Name}.{field.Name} a second time";
                }
                edit.Set(component, field, converted);
                applied++;
            }
            return applied > 0 ? null : $"cannot set '{key}': the asset has none of {string.Join(", ", targets.Select(t => t.Split('.')[0]))}";
        }

        private static string CheckRange(FieldInfo field, object value)
        {
            if (value == null || value is string || !(value is IConvertible) || value is Enum || value is bool)
            {
                return null;
            }
            double number = Convert.ToDouble(value);
            if (kNonNegativeFields.Contains(field.Name) && number < 0)
            {
                return "must not be negative";
            }
            if (kPositiveFields.Contains(field.Name) && number <= 0)
            {
                return "must be greater than 0";
            }
            RangeAttribute range = field.GetCustomAttribute<RangeAttribute>();
            return range != null && (number < range.min || number > range.max)
                ? $"must be from {range.min} to {range.max}" : null;
        }

        private static object ToPlain(JToken token)
        {
            if (token is JArray array)
            {
                return array.Select(ToPlain).ToArray();
            }
            return token is JValue value ? value.Value : token;
        }

        /// <summary>Null when found; otherwise what is wrong with the name.</summary>
        private string FindReference(Type type, JToken value, out PrefabBase reference)
        {
            reference = null;
            if (value.Type != JTokenType.String)
            {
                return $"must be the name of a {type.Name}";
            }
            string name = (string)value;
            List<PrefabBase> all = AllPrefabs().Where(p => type.IsInstanceOfType(p)).ToList();
            reference = all.FirstOrDefault(p => p.name == name)
                ?? all.FirstOrDefault(p => p.name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (reference != null)
            {
                return null;
            }
            return $"names no {type.Name} '{name}'; available: {string.Join(", ", all.Select(p => p.name).OrderBy(n => n).Take(80))}";
        }

        private List<PrefabBase> AllPrefabs()
        {
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            var result = new List<PrefabBase>();
            using (EntityQuery query = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<PrefabData>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (prefabSystem.TryGetPrefab(entity, out PrefabBase prefab) && prefab != null)
                    {
                        result.Add(prefab);
                    }
                }
            }
            return result;
        }

        private bool TryFindAsset(BridgeRequest request, bool toEdit, out PrefabBase prefab, out BridgeResponse error)
        {
            prefab = null;
            error = null;
            request.Query.TryGetValue("prefab", out string name);
            request.Query.TryGetValue("assetId", out string id);
            if (string.IsNullOrEmpty(name))
            {
                error = BridgeResponse.Error(400, "provide prefab=<asset name>");
                return false;
            }
            // Meshes and other parts have names of their own, only objects count here.
            List<PrefabBase> matches = AllPrefabs().Distinct()
                .Where(p => p is ObjectGeometryPrefab && p.name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrEmpty(id))
            {
                matches = matches.Where(p => string.Equals(AssetId(p), id, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            if (matches.Count == 0)
            {
                error = BridgeResponse.Error(404, $"no object asset '{name}'" + (string.IsNullOrEmpty(id) ? "" : $" with assetId {id}"));
                return false;
            }
            if (matches.Count > 1)
            {
                error = BridgeResponse.Error(409, $"{matches.Count} assets are named '{name}'; pass assetId: " +
                    string.Join("; ", matches.Select(p => $"{AssetId(p) ?? "(none)"} ({(IsEditable(p) ? "editable" : "read-only")}, {p.asset?.path ?? "no file"})")));
                return false;
            }
            prefab = matches[0];
            if (toEdit && !IsEditable(prefab))
            {
                error = BridgeResponse.Error(403, $"'{prefab.name}' is read-only (built-in, subscribed, packaged or never saved); " +
                    "only your own local assets can be changed");
                return false;
            }
            return true;
        }

        private static bool IsEditable(PrefabBase prefab)
        {
            return prefab.asset != null && !prefab.isReadOnly;
        }

        private static string AssetId(PrefabBase prefab)
        {
            return prefab.asset?.id.guid.ToString();
        }

        /// <summary>The components and the prefab itself, which has fields such as the lot size.</summary>
        private static IEnumerable<ComponentBase> AllComponents(PrefabBase prefab)
        {
            return new ComponentBase[] { prefab }.Concat(prefab.components.Where(c => c != null));
        }

        /// <summary>The fields that the editor's inspector shows.</summary>
        private static IEnumerable<FieldInfo> EditorFields(Type type)
        {
            return type.GetFields(BindingFlags.Instance | BindingFlags.Public).Where(f =>
                f.DeclaringType != typeof(ComponentBase) && f.DeclaringType != typeof(PrefabBase)
                && !f.IsInitOnly && !f.IsNotSerialized
                && f.GetCustomAttribute<HideInInspector>() == null && f.GetCustomAttribute<HideInEditorAttribute>() == null);
        }

        private static object DescribeValue(object value)
        {
            if (value is PrefabBase prefab)
            {
                return prefab != null ? prefab.name : null;
            }
            if (value == null || AssetFieldValue.IsSupported(value.GetType()))
            {
                return value is Array names ? names.Cast<object>().Select(n => n.ToString()).ToArray()
                    : value is Enum ? value.ToString() : value;
            }
            return value is ICollection items ? $"({items.Count} entries, not editable here)" : $"({value.GetType().Name}, not editable here)";
        }

        private static Dictionary<string, object> Flatten(PrefabBase prefab)
        {
            var result = new Dictionary<string, object>();
            foreach (ComponentBase component in AllComponents(prefab))
            {
                string name = component.GetType().Name;
                result[name] = component.active ? "active" : "inactive";
                foreach (FieldInfo field in EditorFields(component.GetType()))
                {
                    result[name + "." + field.Name] = DescribeValue(field.GetValue(component));
                }
            }
            return result;
        }

        private static Dictionary<string, object> NamedProperties(PrefabBase prefab)
        {
            Dictionary<string, object> values = Flatten(prefab);
            var result = new Dictionary<string, object>();
            foreach (KeyValuePair<string, string[]> alias in kPropertyAliases)
            {
                string target = alias.Value.FirstOrDefault(values.ContainsKey);
                if (target != null)
                {
                    result[alias.Key] = values[target];
                }
            }
            return result;
        }

        private object EffectiveValues(PrefabBase prefab)
        {
            bool hasProperties = TryGetPrefabData(prefab, out BuildingPropertyData properties);
            bool hasPlaceable = TryGetPrefabData(prefab, out PlaceableObjectData placeable);
            return new
            {
                households = hasProperties ? properties.m_ResidentialProperties : (int?)null,
                spaceMultiplier = hasProperties ? properties.m_SpaceMultiplier : (float?)null,
                sells = hasProperties ? ToEditorResources(properties.m_AllowedSold).Select(r => r.ToString()).ToArray() : null,
                makes = hasProperties ? ToEditorResources(properties.m_AllowedManufactured).Select(r => r.ToString()).ToArray() : null,
                stores = hasProperties ? ToEditorResources(properties.m_AllowedStored).Select(r => r.ToString()).ToArray() : null,
                xp = hasPlaceable ? placeable.m_XPReward : (int?)null,
                constructionCost = hasPlaceable ? placeable.m_ConstructionCost : (uint?)null,
            };
        }

        private bool TryGetPrefabData<T>(PrefabBase prefab, out T data) where T : unmanaged, IComponentData
        {
            data = default;
            if (!World.GetOrCreateSystemManaged<PrefabSystem>().TryGetEntity(prefab, out Entity entity)
                || !EntityManager.HasComponent<T>(entity))
            {
                return false;
            }
            data = EntityManager.GetComponentData<T>(entity);
            return true;
        }

        private static List<string> PropertyWarnings(PrefabBase prefab)
        {
            var warnings = new List<string>();
            ZonePrefab zone = prefab.TryGetExactly(out PlaceableZonedBuilding zoned) ? zoned.m_ZoneType
                : prefab.TryGetExactly(out SpawnableBuilding spawnable) ? spawnable.m_ZoneType : null;
            if (zone == null || !prefab.TryGetExactly(out BuildingProperties properties))
            {
                return warnings;
            }
            bool residentialZone = zone.m_AreaType == Game.Zones.AreaType.Residential;
            if (properties.m_ResidentialProperties > 0 && !residentialZone)
            {
                warnings.Add($"has households but its zone is '{zone.name}'; set zone to a residential zone");
            }
            if (properties.m_ResidentialProperties == 0 && residentialZone)
            {
                warnings.Add($"is in the residential zone '{zone.name}' but has no households");
            }
            if (properties.m_ResidentialProperties > 0 && properties.m_AllowedManufactured?.Length > 0)
            {
                warnings.Add("has households and also makes " + string.Join(", ", properties.m_AllowedManufactured) + "; set makes to [] for housing only");
            }
            return warnings;
        }
    }
}
