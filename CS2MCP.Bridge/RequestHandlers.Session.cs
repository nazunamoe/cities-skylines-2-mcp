using System;
using System.Collections.Generic;
using System.Reflection;
using Game;
using Game.Assets;
using Game.SceneFlow;
using Game.UI.Menu;

namespace CS2MCP
{
    /// <summary>
    /// List maps / saves, start a new game, load a save.
    /// Uses the same MenuUISystem entry points as the main menu UI, so the game runs its
    /// normal flow. Cheat options (unlimited money, unlock all, unlock all map tiles) are
    /// always forced off for new games. A save that uses them is refused unless the caller
    /// passes allowCheats=true, and then keeps the options it was saved with.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private static readonly string[] kCheatOptions = { "unlimitedMoney", "unlockAll", "unlockMapTiles" };

        private MenuUISystem Menu => World.GetExistingSystemManaged<MenuUISystem>();

        private static T ReadBinding<T>(object owner, string field) where T : class
        {
            FieldInfo fi = owner.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance);
            object binding = fi?.GetValue(owner);
            PropertyInfo value = binding?.GetType().GetProperty("value", BindingFlags.Public | BindingFlags.Instance);
            return value?.GetValue(binding) as T;
        }

        private static object CallMenu(MenuUISystem menu, string name, params object[] args)
        {
            MethodInfo mi = typeof(MenuUISystem).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (mi == null)
            {
                throw new MissingMethodException("MenuUISystem." + name + " not found (game version changed?)");
            }
            return mi.Invoke(menu, args);
        }

        private BridgeResponse ListMaps()
        {
            MenuUISystem menu = Menu;
            if (menu == null)
            {
                return BridgeResponse.Error(503, "menu system unavailable");
            }
            List<MapInfo> maps = ReadBinding<List<MapInfo>>(menu, "m_MapsBinding");
            if (maps == null)
            {
                return BridgeResponse.Error(503, "map list not available (open the main menu first)");
            }
            var list = new List<object>();
            foreach (MapInfo m in maps)
            {
                list.Add(new
                {
                    id = m.id,
                    name = m.displayName,
                    theme = m.theme,
                    locked = m.locked,
                    area = m.area,
                    buildableLand = m.buildableLand,
                    surfaceWater = m.surfaceWaterAvailability,
                    groundWater = m.groundWaterAvailability,
                    latitude = m.latitude,
                    temperatureMin = m.temperatureRange.min,
                    temperatureMax = m.temperatureRange.max,
                    precipitation = m.precipitation,
                    cloudiness = m.cloudiness,
                    startingYear = m.startingYear,
                    connections = m.connections.ToString(),
                    resources = m.resources.ToString(),
                    contentPrerequisites = m.contentPrerequisites,
                });
            }
            return BridgeResponse.Json(new { count = list.Count, maps = list });
        }

        private BridgeResponse ListGameSaves()
        {
            MenuUISystem menu = Menu;
            if (menu == null)
            {
                return BridgeResponse.Error(503, "menu system unavailable");
            }
            List<SaveInfo> saves = ReadBinding<List<SaveInfo>>(menu, "m_SavesBinding");
            if (saves == null)
            {
                return BridgeResponse.Error(503, "save list not available");
            }
            var list = new List<object>();
            foreach (SaveInfo s in saves)
            {
                list.Add(new
                {
                    id = s.id,
                    name = s.displayName,
                    cityName = s.cityName,
                    mapName = s.mapName,
                    population = s.population,
                    money = s.money,
                    lastModified = s.lastModified.ToString("o"),
                    autoSave = s.autoSave,
                    gameMode = s.gameMode,
                    locked = s.locked,
                    options = s.options,
                });
            }
            return BridgeResponse.Json(new { count = list.Count, saves = list });
        }

        private BridgeResponse ListThemes()
        {
            MenuUISystem menu = Menu;
            if (menu == null)
            {
                return BridgeResponse.Error(503, "menu system unavailable");
            }
            return BridgeResponse.Json(new { themes = ThemeIds(menu) });
        }

        private static List<string> ThemeIds(MenuUISystem menu)
        {
            var list = new List<string>();
            var themes = CallMenu(menu, "GetThemes") as System.Collections.IEnumerable;
            foreach (MenuUISystem.ThemeInfo t in themes ?? new MenuUISystem.ThemeInfo[0])
            {
                list.Add(t.id);
            }
            return list;
        }

        private BridgeResponse NewGame(BridgeRequest request)
        {
            MenuUISystem menu = Menu;
            if (menu == null)
            {
                return BridgeResponse.Error(503, "menu system unavailable");
            }
            if (GameManager.instance == null || GameManager.instance.isGameLoading)
            {
                return BridgeResponse.Error(409, "game is loading");
            }
            if (!request.Query.TryGetValue("mapId", out string mapId) || string.IsNullOrEmpty(mapId))
            {
                return BridgeResponse.Error(400, "mapId is required (see /game/maps)");
            }
            if (TransitToolsBusy(out BridgeResponse busy))
            {
                return busy;
            }
            request.TryGetBool("discardUnsaved", out bool discardUnsaved);
            if (GameManager.instance.gameMode != GameMode.MainMenu && !discardUnsaved)
            {
                return BridgeResponse.Error(409,
                    "a city or the editor is open and unsaved changes would be lost; save first, then pass discardUnsaved=true");
            }
            MapInfo map = ReadBinding<List<MapInfo>>(menu, "m_MapsBinding")?.Find(m => m.id == mapId);
            if (map == null)
            {
                return BridgeResponse.Error(404, "map not found: " + mapId + " (see /game/maps)");
            }
            if (map.locked)
            {
                return BridgeResponse.Error(409, $"map '{map.displayName}' is locked, probably by a missing DLC");
            }
            request.Query.TryGetValue("cityName", out string cityName);
            request.Query.TryGetValue("theme", out string theme);
            List<string> themes = ThemeIds(menu);
            if (!string.IsNullOrEmpty(theme) && !themes.Contains(theme))
            {
                return BridgeResponse.Error(400, $"unknown theme '{theme}'; use one of: {string.Join(", ", themes)}");
            }
            request.Query.TryGetValue("gameMode", out string gameMode);
            request.TryGetBool("leftHandTraffic", out bool leftHand);
            request.TryGetBool("naturalDisasters", out bool disasters);

            var options = new Dictionary<string, bool>
            {
                ["leftHandTraffic"] = leftHand,
                ["naturalDisasters"] = disasters,
            };
            foreach (string cheat in kCheatOptions)
            {
                options[cheat] = false;
            }

            var args = new MenuUISystem.NewGameArgs
            {
                mapId = mapId,
                cityName = cityName,
                theme = theme,
                options = options,
                gameMode = gameMode,
            };
            CallMenu(menu, "SafeNewGame", args, true);
            return BridgeResponse.Json(new
            {
                starting = true,
                mapId,
                cityName,
                theme,
                options,
                note = "loading runs asynchronously; poll /state until cityLoaded=true and isLoading=false",
            });
        }

        private BridgeResponse LoadGameSave(BridgeRequest request)
        {
            MenuUISystem menu = Menu;
            if (menu == null)
            {
                return BridgeResponse.Error(503, "menu system unavailable");
            }
            if (GameManager.instance == null || GameManager.instance.isGameLoading)
            {
                return BridgeResponse.Error(409, "game is loading");
            }
            if (!request.Query.TryGetValue("saveId", out string saveId) || string.IsNullOrEmpty(saveId))
            {
                return BridgeResponse.Error(400, "saveId is required (see /game/saves)");
            }
            List<SaveInfo> saves = ReadBinding<List<SaveInfo>>(menu, "m_SavesBinding");
            SaveInfo save = saves?.Find(s => s.id == saveId);
            if (save == null)
            {
                return BridgeResponse.Error(404, "save not found: " + saveId);
            }
            request.TryGetBool("allowCheats", out bool allowCheats);
            var options = save.options != null ? new Dictionary<string, bool>(save.options) : new Dictionary<string, bool>();
            foreach (string cheat in kCheatOptions)
            {
                if (options.TryGetValue(cheat, out bool on) && on)
                {
                    if (allowCheats)
                    {
                        continue;
                    }
                    return BridgeResponse.Error(403, "save uses cheat option '" + cheat + "'; refusing to load without allowCheats=true");
                }
                options[cheat] = false;
            }
            var args = new MenuUISystem.LoadGameArgs
            {
                saveId = saveId,
                cityName = save.cityName,
                options = options,
                gameMode = save.gameMode,
            };
            CallMenu(menu, "SafeLoadGame", args, true);
            return BridgeResponse.Json(new
            {
                loading = true,
                saveId,
                name = save.displayName,
                cityName = save.cityName,
                note = "loading runs asynchronously; poll /state until cityLoaded=true and isLoading=false",
            });
        }
    }
}
