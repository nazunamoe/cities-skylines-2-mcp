using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.IO.AssetDatabase;
using Colossal.PSI.PdxSdk;
using Game;
using Game.SceneFlow;
using PDX.SDK.Contracts;
using PDX.SDK.Contracts.Enums;
using PDX.SDK.Contracts.Results;
using PDX.SDK.Contracts.Service.Mods.Models;
using PDX.SDK.Contracts.Service.Mods.Results;

namespace CS2MCP
{
    /// <summary>
    /// Lists the player's Paradox Mods playsets and activates one, the same way as the
    /// game's Paradox Mods window. Code mods that run already stay loaded until a restart.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        // A switch that never reports its end must not block quitting forever.
        private static readonly TimeSpan kPlaysetApplyLimit = TimeSpan.FromMinutes(10);
        private static DateTime? s_PlaysetApplyStart;

        /// <summary>
        /// After a switch the game unloads and loads the mods' assets over many frames, which the SDK's
        /// sync state does not show. Quitting meanwhile destroys systems that localization sources of
        /// mods still use: every unloaded asset then logs errors and the process hangs for many minutes.
        /// </summary>
        private static bool PlaysetApplying =>
            s_PlaysetApplyStart is DateTime start && DateTime.UtcNow - start < kPlaysetApplyLimit;

        private static bool BlockedByPlaysetSwitch(string path)
        {
            return PlaysetApplying
                && (path == "/game/quit" || path == "/game/load" || path == "/game/new" || path == "/game/playsets/set" || path == "/game/playsets/add");
        }

        private BridgeResponse ListPlaysets(BridgeRequest request)
        {
            PdxSdkPlatform platform = ParadoxMods;
            if (platform == null)
            {
                return BridgeResponse.Error(503, "Paradox Mods is not available in this session");
            }
            bool restartRequired = GameManager.instance?.modManager?.restartRequired ?? false;
            _ = AnswerPlaysets(request, async () => await DescribePlaysets(platform, restartRequired).ConfigureAwait(false));
            return null;
        }

        private BridgeResponse ActivatePlayset(BridgeRequest request)
        {
            return ChangePlayset(request, SwitchPlayset);
        }

        private BridgeResponse AddModsToPlayset(BridgeRequest request)
        {
            request.Query.TryGetValue("modIds", out string text);
            string[] modIds = (text ?? "").Split(',').Select(id => id.Trim()).Where(id => id.Length > 0).Distinct().ToArray();
            if (modIds.Length == 0 || modIds.Any(id => !id.All(char.IsDigit)))
            {
                return BridgeResponse.Error(400, "missing or invalid 'modIds' (Paradox Mods ids, separated by commas)");
            }
            return ChangePlayset(request, (platform, wanted) => SubscribeMods(platform, wanted, modIds));
        }

        private BridgeResponse ChangePlayset(BridgeRequest request, Func<PdxSdkPlatform, string, Task<object>> change)
        {
            if (!request.Query.TryGetValue("playset", out string wanted) || string.IsNullOrWhiteSpace(wanted))
            {
                return BridgeResponse.Error(400, "missing 'playset' (id or exact name, see /game/playsets)");
            }
            GameManager manager = GameManager.instance;
            if (manager == null || manager.isGameLoading || manager.gameMode != GameMode.MainMenu)
            {
                // Assets of the old playset are unloaded at once, also those an open city uses.
                return BridgeResponse.Error(409, "playsets can only be changed in the main menu, with nothing loading");
            }
            PdxSdkPlatform platform = ParadoxMods;
            if (platform == null)
            {
                return BridgeResponse.Error(503, "Paradox Mods is not available in this session");
            }
            if (platform.isSyncOnGoing)
            {
                return BridgeResponse.Error(409, "Paradox Mods is still syncing; retry when /game/playsets reports syncing=false");
            }
            _ = AnswerPlaysets(request, () => change(platform, wanted));
            return null;
        }

        private static Playset FindPlayset(List<Playset> all, string wanted)
        {
            List<Playset> matches = all.Where(p => p.Id == wanted).ToList();
            if (matches.Count == 0)
            {
                matches = all.Where(p => p.Name == wanted).ToList();
            }
            if (matches.Count != 1)
            {
                throw new InvalidOperationException(matches.Count == 0
                    ? $"no playset has the id or name '{wanted}'"
                    : $"{matches.Count} playsets are named '{wanted}'; pass the id");
            }
            return matches[0];
        }

        private static async Task<object> SubscribeMods(PdxSdkPlatform platform, string wanted, string[] modIds)
        {
            IContext context = SdkContext(platform);
            Playset playset = FindPlayset(await ReadPlaysets(context).ConfigureAwait(false), wanted);
            IModManagementResult result = await context.Mods.Management.SubscribeBulk(modIds, playset.Id).ConfigureAwait(false);
            if (((IPartialResult)result).Success != ResultStatus.Success)
            {
                throw new InvalidOperationException($"Paradox Mods did not add all mods: {((IPartialResult)result).Success}, {((IResult)result).Error}");
            }
            Mod.Log.Info($"added mods {string.Join(", ", modIds)} to playset '{playset.Name}'");
            List<Playset> after = await ReadPlaysets(context).ConfigureAwait(false);
            return new
            {
                before = Brief(playset),
                after = Brief(after.FirstOrDefault(p => p.Id == playset.Id)),
                modIds,
                active = playset.Id == context.Mods.Playsets.GetActivePlaysetId(),
                note = "mods that were in the playset already stay as they are; if it is active, poll /game/playsets until syncing=false and " +
                       "notDownloaded=0, then restart the game before opening a city",
            };
        }

        private static async Task<object> SwitchPlayset(PdxSdkPlatform platform, string wanted)
        {
            IContext context = SdkContext(platform);
            List<Playset> all = await ReadPlaysets(context).ConfigureAwait(false);
            Playset target = FindPlayset(all, wanted);

            string previousId = context.Mods.Playsets.GetActivePlaysetId();
            object previous = Brief(all.FirstOrDefault(p => p.Id == previousId));
            if (target.Id == previousId)
            {
                return new { changed = false, active = previous };
            }
            if (!(AssetDatabase<ParadoxMods>.instance.dataSource is ParadoxModsDataSource source))
            {
                throw new InvalidOperationException("the game's mod files are not available");
            }
            Action applied = null;
            applied = () =>
            {
                source.onAfterActivePlaysetOrModStatusChanged -= applied;
                s_PlaysetApplyStart = null;
                Mod.Log.Info("the playset switch has been applied");
            };
            s_PlaysetApplyStart = DateTime.UtcNow;
            source.onAfterActivePlaysetOrModStatusChanged += applied;
            IModResult result = await context.Mods.Playsets.ActivatePlayset(target.Id).ConfigureAwait(false);
            if (!result.Success)
            {
                source.onAfterActivePlaysetOrModStatusChanged -= applied;
                s_PlaysetApplyStart = null;
                throw new InvalidOperationException($"Paradox Mods refused the switch: {result.Error}");
            }
            Mod.Log.Info($"activated playset '{target.Name}', before: {previousId}");
            return new
            {
                changed = true,
                previous,
                active = Brief(target),
                restartNeeded = true,
                note = "poll /game/playsets until applying=false, syncing=false and notDownloaded=0, then restart the game before opening a city: " +
                       "code mods of the previous playset keep running until then",
            };
        }

        private static async Task<object> DescribePlaysets(PdxSdkPlatform platform, bool restartRequired)
        {
            IContext context = SdkContext(platform);
            List<Playset> all = await ReadPlaysets(context).ConfigureAwait(false);
            string activeId = context.Mods.Playsets.GetActivePlaysetId();
            IListModsInPlaysetResult mods = string.IsNullOrEmpty(activeId)
                ? null
                : await context.Mods.Playsets.GetActivePlaysetEnabledMods().ConfigureAwait(false);
            return new
            {
                activeId,
                playsets = all.Select(p => new { id = p.Id, name = p.Name, mods = p.ModsCount, active = p.Id == activeId }).ToArray(),
                applying = PlaysetApplying,
                syncing = platform.isSyncOnGoing,
                // null: unknown
                enabledMods = mods != null && mods.Success ? mods.Mods.Count() : (int?)null,
                notDownloaded = mods != null && mods.Success
                    ? mods.Mods.Count(m => string.IsNullOrEmpty(m.LocalData?.FolderAbsolutePath))
                    : (int?)null,
                modsError = mods != null && !mods.Success ? mods.Error?.ToString() : null,
                restartRequired,
            };
        }

        private static async Task<List<Playset>> ReadPlaysets(IContext context)
        {
            IListAllPlaysetsResult result = await context.Mods.Playsets.ListAllPlaysets().ConfigureAwait(false);
            if (!result.Success)
            {
                throw new InvalidOperationException($"the playsets could not be read: {result.Error}");
            }
            return result.AllPlaysets;
        }

        private static object Brief(Playset playset)
        {
            return playset == null ? null : new { id = playset.Id, name = playset.Name, mods = playset.ModsCount };
        }

        /// <summary>Completes the request when the SDK has answered, without blocking the game thread.</summary>
        private static async Task AnswerPlaysets(BridgeRequest request, Func<Task<object>> work)
        {
            try
            {
                request.Complete(BridgeResponse.Json(await work().ConfigureAwait(false)));
            }
            catch (InvalidOperationException e)
            {
                request.Complete(BridgeResponse.Error(409, e.Message));
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"playset request failed: {e}");
                request.Complete(BridgeResponse.Error(500, $"{e.GetType().Name}: {e.Message}"));
            }
        }
    }
}
