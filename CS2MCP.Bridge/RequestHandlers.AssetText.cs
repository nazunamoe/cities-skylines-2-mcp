using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Colossal.IO.AssetDatabase;
using Colossal.Localization;
using Game.Prefabs;
using Game.SceneFlow;
using Game.UI.Editor;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    /// <summary>
    /// The name and description players see for an asset, per language. Kept as the
    /// editor's inspector does: one locale file per language next to the asset,
    /// which packages and uploads include by themselves.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private const int kMaxNameLength = 100;
        private const int kMaxDescriptionLength = 4000;

        private static readonly MethodInfo kAddLocaleSource =
            typeof(LocalizationManager).GetMethod("AddSourceInternal", kAnyMember);

        private static LocalizationManager Localization => GameManager.instance.localizationManager;

        private static string[] NameKeys(PrefabBase prefab)
        {
            return prefab.Has<ServiceUpgrade>()
                ? new[] { $"Assets.NAME[{prefab.name}]", $"Assets.UPGRADE_NAME[{prefab.name}]" }
                : new[] { $"Assets.NAME[{prefab.name}]" };
        }

        private static string[] DescriptionKeys(PrefabBase prefab)
        {
            return prefab.Has<ServiceUpgrade>()
                ? new[] { $"Assets.DESCRIPTION[{prefab.name}]", $"Assets.UPGRADE_DESCRIPTION[{prefab.name}]" }
                : new[] { $"Assets.DESCRIPTION[{prefab.name}]" };
        }

        private static object ShownText(PrefabBase prefab)
        {
            LocalizationDictionary shown = Localization.activeDictionary;
            return new
            {
                locale = Localization.activeLocaleId,
                name = shown.TryGetValue(NameKeys(prefab)[0], out string name) ? name : null,
                description = shown.TryGetValue(DescriptionKeys(prefab)[0], out string description) ? description : null,
            };
        }

        private static SortedDictionary<string, object> StoredTexts(PrefabBase prefab)
        {
            var texts = new SortedDictionary<string, object>(StringComparer.Ordinal);
            if (!IsEditable(prefab))
            {
                return texts;
            }
            foreach (LocaleAsset asset in EditorPrefabUtils.GetLocaleAssets(prefab))
            {
                asset.data.entries.TryGetValue(NameKeys(prefab)[0], out string name);
                asset.data.entries.TryGetValue(DescriptionKeys(prefab)[0], out string description);
                if (name != null || description != null)
                {
                    texts[asset.localeId] = new { name, description };
                }
            }
            return texts;
        }

        private BridgeResponse GetAssetText(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || !TryFindAsset(request, false, out PrefabBase prefab, out error))
            {
                return error;
            }
            return BridgeResponse.Json(new
            {
                prefab = prefab.name,
                assetId = AssetId(prefab),
                editable = IsEditable(prefab),
                shown = ShownText(prefab),
                texts = StoredTexts(prefab),
                fallbackLocale = Localization.fallbackLocaleId,
                supportedLocales = Localization.GetSupportedLocales(),
                note = "shown: what the game displays in its current language; null means that players see an internal id. texts: only for own assets.",
            });
        }

        private BridgeResponse SetAssetText(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || TransitToolsBusy(out error)
                || !TryFindAsset(request, true, out PrefabBase prefab, out error))
            {
                return error;
            }
            JObject texts;
            try
            {
                request.Query.TryGetValue("texts", out string json);
                texts = JObject.Parse(json ?? string.Empty);
            }
            catch (JsonException e)
            {
                return BridgeResponse.Error(400, "texts must be a JSON object: " + e.Message);
            }
            request.TryGetBool("dryRun", out bool dryRun);
            string problem = ReadTexts(texts, out Dictionary<string, Dictionary<string, string>> wanted);
            if (problem != null)
            {
                return BridgeResponse.Error(400, problem + "; nothing was changed");
            }

            // Several assets can share a folder and so its locale files: keep the texts of the others.
            List<LocaleAsset> files = EditorPrefabUtils.GetLocaleAssets(prefab).ToList();
            var after = new Dictionary<string, Dictionary<string, string>>();
            foreach (LocaleAsset file in files)
            {
                if (!after.TryGetValue(file.localeId, out Dictionary<string, string> entries))
                {
                    after[file.localeId] = entries = new Dictionary<string, string>();
                }
                foreach (KeyValuePair<string, string> entry in file.data.entries)
                {
                    entries[entry.Key] = entry.Value;
                }
            }
            foreach (KeyValuePair<string, Dictionary<string, string>> locale in wanted)
            {
                if (!after.TryGetValue(locale.Key, out Dictionary<string, string> entries))
                {
                    after[locale.Key] = entries = new Dictionary<string, string>();
                }
                foreach (KeyValuePair<string, string> field in locale.Value)
                {
                    foreach (string key in field.Key == "name" ? NameKeys(prefab) : DescriptionKeys(prefab))
                    {
                        if (field.Value.Length == 0)
                        {
                            entries.Remove(key);
                        }
                        else
                        {
                            entries[key] = field.Value;
                        }
                    }
                }
            }
            var warnings = new List<string>();
            string fallback = Localization.fallbackLocaleId;
            string nameKey = NameKeys(prefab)[0];
            if (!after.TryGetValue(fallback, out Dictionary<string, string> fallbackEntries))
            {
                after[fallback] = fallbackEntries = new Dictionary<string, string>();
            }
            if (!fallbackEntries.ContainsKey(nameKey))
            {
                // As the editor does; players of a language without a text see the fallback language.
                foreach (string key in NameKeys(prefab))
                {
                    fallbackEntries[key] = prefab.name;
                }
                warnings.Add($"no {fallback} name: players of other languages see '{prefab.name}'");
            }

            if (!dryRun)
            {
                try
                {
                    WriteLocaleFiles(prefab, files, after);
                }
                catch (Exception e)
                {
                    Mod.Log.Warn($"writing the texts of {prefab.name} failed: {e}");
                    return BridgeResponse.Error(500, $"could not save the texts: {e.Message}; read them back with /editor/asset/text");
                }
                ForgetInspectorTexts(prefab);
                Mod.Log.Info($"changed the texts of {prefab.name}: {string.Join(", ", wanted.Keys)}");
            }
            return BridgeResponse.Json(new
            {
                prefab = prefab.name,
                assetId = AssetId(prefab),
                dryRun,
                saved = !dryRun,
                changedLocales = wanted.Keys.ToArray(),
                texts = after.Where(l => l.Value.ContainsKey(nameKey) || l.Value.ContainsKey(DescriptionKeys(prefab)[0]))
                    .ToDictionary(l => l.Key, l => new
                    {
                        name = l.Value.TryGetValue(nameKey, out string name) ? name : null,
                        description = l.Value.TryGetValue(DescriptionKeys(prefab)[0], out string description) ? description : null,
                    }),
                warnings,
            });
        }

        private static void WriteLocaleFiles(PrefabBase prefab, List<LocaleAsset> files, Dictionary<string, Dictionary<string, string>> texts)
        {
            // Replaced as a whole, as the editor does.
            foreach (LocaleAsset file in files)
            {
                Localization.RemoveSource(file.localeId, file);
                AssetDatabase.user.DeleteAsset(file);
            }
            foreach (KeyValuePair<string, Dictionary<string, string>> locale in texts.Where(l => l.Value.Count > 0))
            {
                LocaleAsset asset = prefab.asset.database.AddAsset<LocaleAsset>(
                    AssetDataPath.Create(prefab.asset.subPath, $"{prefab.asset.name}_{locale.Key}"));
                asset.SetData(new LocaleData(locale.Key, locale.Value, new Dictionary<string, int>()),
                    Localization.LocaleIdToSystemLanguage(locale.Key), Localization.GetLocalizedName(locale.Key));
                asset.Save();
                // The game only picks up new files at the next start. The public AddSource would keep
                // the file for good, even after it is deleted, so use what the game itself uses.
                Localization.RemoveSource(locale.Key, asset);
                kAddLocaleSource?.Invoke(Localization, new object[] { locale.Key, asset });
            }
        }

        /// <summary>The inspector writes back the texts it once read whenever the player saves the asset there.</summary>
        private void ForgetInspectorTexts(PrefabBase prefab)
        {
            try
            {
                InspectorPanelSystem inspector = World.GetExistingSystemManaged<InspectorPanelSystem>();
                var cache = typeof(InspectorPanelSystem).GetField("m_WipLocalization", kAnyMember)?.GetValue(inspector)
                    as System.Collections.IDictionary;
                cache?.Remove(prefab);
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"could not refresh the inspector: {e.Message}");
            }
        }

        /// <summary>Null when valid; otherwise what is wrong.</summary>
        private static string ReadTexts(JObject texts, out Dictionary<string, Dictionary<string, string>> wanted)
        {
            wanted = new Dictionary<string, Dictionary<string, string>>();
            if (texts.Count == 0)
            {
                return "texts must have at least one locale, e.g. {\"en-US\":{\"name\":\"...\"}}";
            }
            foreach (JProperty locale in texts.Properties())
            {
                if (!Localization.SupportsLocale(locale.Name))
                {
                    return $"unknown locale '{locale.Name}'; use one of: {string.Join(", ", Localization.GetSupportedLocales())}";
                }
                if (!(locale.Value is JObject fields) || fields.Count == 0)
                {
                    return $"{locale.Name} must be an object with name and/or description";
                }
                var values = new Dictionary<string, string>();
                foreach (JProperty field in fields.Properties())
                {
                    int limit = field.Name == "name" ? kMaxNameLength : field.Name == "description" ? kMaxDescriptionLength : 0;
                    if (limit == 0 || field.Value.Type != JTokenType.String)
                    {
                        return $"{locale.Name}.{field.Name} is not allowed: only the texts name and description are";
                    }
                    string value = ((string)field.Value).Trim();
                    if (value.Length > limit)
                    {
                        return $"{locale.Name}.{field.Name} is longer than {limit} characters";
                    }
                    values[field.Name] = value;
                }
                wanted[locale.Name] = values;
            }
            return null;
        }
    }
}
