using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.PSI.Common;
using Colossal.PSI.PdxSdk;
using Game.Modding;
using Game.SceneFlow;
using PlatformMod = Colossal.PSI.Common.Mod;

namespace CS2MCP
{
    /// <summary>
    /// Lists the code mods the game has loaded and the mods in the active
    /// Paradox Mods playset, so a test run can check its mod setup first.
    /// Works in the main menu, in a city and in the editor.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        // Below the bridge's 10 s limit, so the loaded mods are still reported.
        private const int kPlaysetTimeoutMs = 8000;

        private BridgeResponse ListMods(BridgeRequest request)
        {
            ModManager manager = GameManager.instance != null ? GameManager.instance.modManager : null;
            if (manager == null)
            {
                return BridgeResponse.Error(503, "mod manager unavailable");
            }

            var loaded = new List<object>();
            foreach (ModManager.ModInfo info in manager)
            {
                var meta = info.asset.GetMeta();
                loaded.Add(new
                {
                    name = string.IsNullOrEmpty(meta.displayName) ? info.name : meta.displayName,
                    assembly = info.name,
                    version = info.asset.version?.ToString(),
                    loaded = info.isLoaded,
                    local = info.asset.isLocal,
                    platformId = meta.platformID,
                    state = info.state.ToString(),
                    error = info.loadError,
                });
            }

            PdxSdkPlatform platform = PlatformManager.instance.modsBackends.OfType<PdxSdkPlatform>().FirstOrDefault();
            _ = CompleteModList(request, loaded, manager.isInitialized, manager.restartRequired, platform);
            // Completed asynchronously: the playset query must not block the game thread.
            return null;
        }

        private static async Task CompleteModList(BridgeRequest request, List<object> loaded, bool initialized,
            bool restartRequired, PdxSdkPlatform platform)
        {
            List<object> playset = null;
            string playsetError = null;
            try
            {
                if (platform == null)
                {
                    playsetError = "Paradox Mods is not available in this session";
                }
                else
                {
                    Task<HashSet<PlatformMod>> query = platform.GetModsInActivePlayset();
                    if (await Task.WhenAny(query, Task.Delay(kPlaysetTimeoutMs)).ConfigureAwait(false) != query)
                    {
                        playsetError = "Paradox Mods did not answer in time; retry shortly";
                    }
                    else
                    {
                        playset = (await query.ConfigureAwait(false) ?? new HashSet<PlatformMod>())
                            .OrderBy(m => m.displayName, StringComparer.OrdinalIgnoreCase)
                            .Select(m => (object)new { m.id, name = m.displayName, m.version, m.author })
                            .ToList();
                    }
                }
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"reading the active playset failed: {e}");
                playsetError = $"{e.GetType().Name}: {e.Message}";
            }

            try
            {
                request.Complete(BridgeResponse.Json(new
                {
                    modsInitialized = initialized,
                    restartRequired,
                    codeMods = loaded,
                    activePlayset = playset == null ? null : new { count = playset.Count, mods = playset },
                    playsetError,
                    note = "codeMods = code mods the game knows about in this session (loaded=false: not running, see state/error); " +
                           "a platformId matches the id of the same mod in activePlayset; " +
                           "activePlayset = everything in the Paradox Mods playset, including assets and maps. " +
                           "restartRequired=true: the mod setup changed and only takes full effect after restarting the game. " +
                           "The playset's name is not available.",
                }));
            }
            catch (Exception e)
            {
                request.Complete(BridgeResponse.Error(500, $"building the mod list failed: {e.GetType().Name}: {e.Message}"));
            }
        }
    }
}
