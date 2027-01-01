using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Colossal.IO.AssetDatabase;
using Colossal.PSI.Common;
using Colossal.PSI.PdxSdk;
using Colossal.UI;
using Game.AssetPipeline;
using Game.Prefabs;
using Game.UI.Editor;
using Game.UI.Menu;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PDX.SDK.Contracts;
using PDX.SDK.Contracts.Service.Mods.Enums;
using PDX.SDK.Contracts.Service.Mods.Interfaces;
using PDX.SDK.Contracts.Service.Mods.Models;
using PDX.SDK.Contracts.Service.Mods.Results;

namespace CS2MCP
{
    /// <summary>
    /// Asset icons, packages and uploads to Paradox Mods, through the same code
    /// as the editor's panels. The one difference: the game's upload panel sends
    /// no visibility, this always does, and it is private unless asked otherwise.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private static readonly string[] kImageExtensions = { ".png", ".jpg", ".jpeg" };
        private const long kMaxImageBytes = 20 * 1024 * 1024;

        private sealed class PublishJob
        {
            public int Id;
            public string Kind;
            // Written last on the main thread and read first by the status request, so a finished job is complete.
            public volatile string State = "running";
            public volatile string Step = "starting";
            public volatile string Error;
            public volatile object Result;
            public string[] Prefabs;
            public readonly Stopwatch Clock = Stopwatch.StartNew();
        }

        private volatile PublishJob m_PublishJob;

        private bool IsPublishing => m_PublishJob != null && m_PublishJob.State == "running";

        /// <summary>Null when it is an image file that can be used; otherwise what is wrong.</summary>
        private static string CheckImage(string file)
        {
            if (string.IsNullOrEmpty(file) || !Path.IsPathRooted(file))
            {
                return "must be an absolute path";
            }
            if (!kImageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
            {
                return "must be a .png or .jpg file";
            }
            var info = new FileInfo(file);
            if (!info.Exists)
            {
                return $"does not exist: {file}";
            }
            return info.Length > kMaxImageBytes ? "is larger than 20 MB" : null;
        }

        private static ImageAsset AddImage(ILocalAssetDatabase database, AssetDataPath path, string file)
        {
            ImageAsset image = database.AddAsset<ImageAsset>(path);
            using (Stream target = image.GetWriteStream())
            using (FileStream source = File.OpenRead(file))
            {
                source.CopyTo(target);
            }
            return image;
        }

        /// <summary>Sets the menu icon and, for signature buildings, the picture of the unlock message.</summary>
        private BridgeResponse SetAssetIcon(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || TransitToolsBusy(out error)
                || !TryFindAsset(request, true, out PrefabBase prefab, out error))
            {
                return error;
            }
            request.Query.TryGetValue("file", out string file);
            request.TryGetBool("dryRun", out bool dryRun);
            string problem = CheckImage(file);
            if (problem != null)
            {
                return BridgeResponse.Error(400, "file " + problem);
            }
            bool signature = prefab.Has<SignatureBuilding>();
            var fields = signature ? new[] { "UIObject.m_Icon", "SignatureBuilding.m_UnlockEventImage" } : new[] { "UIObject.m_Icon" };
            if (dryRun)
            {
                return BridgeResponse.Json(new { prefab = prefab.name, dryRun, saved = false, file, fields });
            }

            var edit = new AssetEdit(prefab);
            bool saved = false;
            try
            {
                // Named by content, as the editor does, so the same picture is stored once.
                string name = $"{prefab.name}_Icon_{ContentHash(file)}";
                ImageAsset image = AssetDatabase.user.GetAssets(SearchFilter<ImageAsset>.ByCondition(a => a.name == name)).FirstOrDefault()
                    ?? AddImage(AssetDatabase.user, AssetImportPipeline.GetPath(null, prefab.name, name + Path.GetExtension(file),
                        DataType.RawTexture, AssetDatabase.user, useExtension: true), file);
                string uri = image.ToGlobalUri();
                UIObject ui = prefab.AddOrGetComponent<UIObject>();
                edit.Set(ui, typeof(UIObject).GetField(nameof(UIObject.m_Icon)), uri);
                if (prefab.TryGetExactly(out SignatureBuilding signatureBuilding))
                {
                    edit.Set(signatureBuilding, typeof(SignatureBuilding).GetField(nameof(SignatureBuilding.m_UnlockEventImage)), uri);
                }
                SaveAsset(prefab);
                saved = true;
                World.GetExistingSystemManaged<EditorErrorPanelSystem>()?.OnPrefabModified();
                World.GetOrCreateSystemManaged<PrefabSystem>().UpdatePrefab(prefab);
                Mod.Log.Info($"set the icon of {prefab.name} to {image.path}");
                return BridgeResponse.Json(new { prefab = prefab.name, dryRun, saved, file, fields, uri, image = image.path });
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"setting the icon of {prefab.name} failed: {e}");
                return BridgeResponse.Error(500, $"could not set the icon: {e.Message}");
            }
            finally
            {
                if (!saved)
                {
                    edit.Rollback();
                }
            }
        }

        private static string ContentHash(string file)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            using (FileStream stream = File.OpenRead(file))
            {
                return BitConverter.ToString(md5.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private bool TryFindOwnAssets(BridgeRequest request, out List<PrefabBase> prefabs, out BridgeResponse error)
        {
            prefabs = new List<PrefabBase>();
            error = null;
            request.Query.TryGetValue("prefabs", out string raw);
            string[] names;
            try
            {
                names = JsonConvert.DeserializeObject<string[]>(raw ?? string.Empty);
            }
            catch (JsonException)
            {
                names = null;
            }
            if (names == null || names.Length == 0 || names.Length > 100 || names.Any(string.IsNullOrEmpty))
            {
                error = BridgeResponse.Error(400, "prefabs must be a JSON array of 1 to 100 asset names");
                return false;
            }
            List<PrefabBase> all = AllPrefabs().Distinct().Where(p => p is ObjectGeometryPrefab).ToList();
            foreach (string name in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                List<PrefabBase> found = all.Where(p => p.name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count != 1)
                {
                    error = BridgeResponse.Error(found.Count == 0 ? 404 : 409, $"{found.Count} buildings or props are named '{name}'");
                    return false;
                }
                if (!IsEditable(found[0]) || !(found[0].asset.database is AssetDatabase<User>))
                {
                    error = BridgeResponse.Error(403, $"'{name}' is not one of your own local assets");
                    return false;
                }
                prefabs.Add(found[0]);
            }
            return true;
        }

        private bool TryStartJob(string kind, List<PrefabBase> prefabs, out PublishJob job, out BridgeResponse error)
        {
            job = null;
            error = null;
            if (IsPublishing || IsImporting)
            {
                error = BridgeResponse.Error(409, "an import, package or upload is running; retry when it has finished");
                return false;
            }
            m_PublishJob = job = new PublishJob
            {
                Id = (m_PublishJob?.Id ?? 0) + 1,
                Kind = kind,
                Prefabs = prefabs.Select(p => p.name).ToArray(),
            };
            return true;
        }

        private async Task RunJob(PublishJob job, Func<Task> work)
        {
            await Task.Yield();
            try
            {
                Mod.Log.Info($"{job.Kind} of {string.Join(", ", job.Prefabs)} started");
                await work();
                job.State = "completed";
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"{job.Kind} failed: {e}");
                job.Error = e is InvalidOperationException ? e.Message : $"{e.GetType().Name}: {e.Message}";
                job.State = "failed";
            }
            finally
            {
                job.Clock.Stop();
                Mod.Log.Info($"{job.Kind} {job.State} after {job.Clock.Elapsed.TotalSeconds:F1}s");
            }
        }

        private BridgeResponse PublishStatus()
        {
            PublishJob job = m_PublishJob;
            return job == null
                ? BridgeResponse.Json(new { state = "none", note = "no package or upload since the game started" })
                : BridgeResponse.Json(DescribeJob(job));
        }

        private static object DescribeJob(PublishJob job)
        {
            string state = job.State;
            return new
            {
                id = job.Id,
                kind = job.Kind,
                state,
                step = job.Step,
                prefabs = job.Prefabs,
                seconds = Math.Round(job.Clock.Elapsed.TotalSeconds, 1),
                result = job.Result,
                error = job.Error,
            };
        }

        private static object DescribeContent(DependencyCollector collector)
        {
            return new
            {
                assets = collector.dependencies.Keys.Select(a => a.name).ToArray(),
                files = collector.CompileAllAssets().Select(a => $"{a.name} ({a.GetType().Name})").OrderBy(n => n).ToArray(),
                modDependencies = collector.modDependencies.ToArray(),
                dlcDependencies = collector.dlcDependencies.Select(d => PlatformManager.instance.GetDlcName(d)).ToArray(),
            };
        }

        /// <summary>Builds the package file (.cok) without uploading, to check that the assets can be packaged.</summary>
        private BridgeResponse BuildPackage(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || TransitToolsBusy(out error)
                || !TryFindOwnAssets(request, out List<PrefabBase> prefabs, out error))
            {
                return error;
            }
            request.Query.TryGetValue("copyTo", out string copyTo);
            request.TryGetBool("dryRun", out bool dryRun);
            if (!string.IsNullOrEmpty(copyTo) && (!Path.IsPathRooted(copyTo) || !Directory.Exists(copyTo)))
            {
                return BridgeResponse.Error(400, "copyTo must be the absolute path of an existing folder");
            }
            var collector = new DependencyCollector();
            collector.AddAssets(prefabs.Select(p => (AssetData)p.asset));
            if (dryRun)
            {
                return BridgeResponse.Json(new { dryRun, content = DescribeContent(collector) });
            }
            if (!TryStartJob("package", prefabs, out PublishJob job, out error))
            {
                return error;
            }
            _ = RunJob(job, async () =>
            {
                object content = DescribeContent(collector);
                job.Step = "packaging";
                PackageAsset package = await PackageHelper.CreatePackage(collector, (message, _) => job.Step = message ?? job.Step);
                if (package == null)
                {
                    throw new InvalidOperationException("the game could not build the package, see its Editor log");
                }
                string file = null;
                long size = new FileInfo(package.path).Length;
                try
                {
                    if (!string.IsNullOrEmpty(copyTo))
                    {
                        file = Path.Combine(copyTo, prefabs[0].name + ".cok");
                        File.Copy(package.path, file, overwrite: true);
                    }
                }
                finally
                {
                    // It contains the same assets again; as after an upload, only the originals stay in the game.
                    PackageHelper.DeletePackage(package);
                }
                job.Result = new { bytes = size, file, content };
            });
            return BridgeResponse.Json(DescribeJob(job));
        }

        private static PdxSdkPlatform ParadoxMods => PlatformManager.instance.GetPSI<PdxSdkPlatform>("PdxSdk");

        private static IContext SdkContext(PdxSdkPlatform platform)
        {
            return typeof(PdxSdkPlatform).GetField("m_SDKContext", kAnyMember)?.GetValue(platform) as IContext
                ?? throw new InvalidOperationException("the Paradox Mods connection is not available");
        }

        private sealed class UploadOptions
        {
            public string Title { get; set; }
            public string ShortDescription { get; set; }
            public string LongDescription { get; set; }
            public string Preview { get; set; }
            public string[] Screenshots { get; set; }
            public string[] Tags { get; set; }
            public string[] AiTags { get; set; }
            public string AiDisclosure { get; set; }
            public string Visibility { get; set; }
            public string ModId { get; set; }
            public string Version { get; set; }
            public string Changelog { get; set; }

            [JsonIgnore]
            public ModAccessControlLevelState? Access;

            public string Check()
            {
                if (string.IsNullOrWhiteSpace(Title) || Title.Length > 60)
                {
                    return "title must have 1 to 60 characters";
                }
                if (string.IsNullOrWhiteSpace(ShortDescription) || string.IsNullOrWhiteSpace(LongDescription))
                {
                    return "shortDescription and longDescription are required";
                }
                string problem = CheckImage(Preview);
                if (problem != null)
                {
                    return "preview " + problem;
                }
                Screenshots = Screenshots ?? Array.Empty<string>();
                foreach (string screenshot in Screenshots)
                {
                    problem = CheckImage(screenshot);
                    if (problem != null)
                    {
                        return "screenshot " + problem;
                    }
                }
                Tags = Tags ?? Array.Empty<string>();
                AiTags = AiTags ?? Array.Empty<string>();
                // An update without a visibility keeps the one the mod has.
                Visibility = Visibility ?? (string.IsNullOrEmpty(ModId) ? "private" : null);
                if (Visibility != null)
                {
                    if (!TryReadVisibility(Visibility, out ModAccessControlLevelState access))
                    {
                        return "visibility must be private, hidden, unlisted or public";
                    }
                    Access = access;
                }
                if (!string.IsNullOrEmpty(ModId) && (string.IsNullOrWhiteSpace(Version) || string.IsNullOrWhiteSpace(Changelog)))
                {
                    return "an update (modId) needs version and changelog";
                }
                return null;
            }
        }

        private static bool TryReadVisibility(string text, out ModAccessControlLevelState access)
        {
            return Enum.TryParse(text, ignoreCase: true, out access) && Enum.IsDefined(typeof(ModAccessControlLevelState), access)
                && access != ModAccessControlLevelState.Unknown && !char.IsDigit(text[0]);
        }

        /// <summary>
        /// The same request as "Change visibility" in the game's Paradox Mods window. A new mod
        /// always starts hidden (only its creator sees it), so this has to follow the upload.
        /// </summary>
        private static async Task ChangeVisibility(PublishJob job, string modId, ModAccessControlLevelState access)
        {
            IContext context = SdkContext(ParadoxMods);
            IModDetailsResult details = null;
            job.Step = "waiting for Paradox Mods to process the mod";
            for (int i = 0; i < 60; i++)
            {
                details = await context.Mods.GetDetails(modId);
                if (details.Success && details.Mod != null && details.Mod.State != ModState.Publishing)
                {
                    break;
                }
                await Task.Delay(5000);
            }
            if (details == null || !details.Success || details.Mod == null || details.Mod.State != ModState.Published)
            {
                throw new InvalidOperationException($"mod {modId} is not published yet, its visibility was not changed");
            }
            if (details.Mod.AccessControlLevelState == access)
            {
                return;
            }
            job.Step = "changing the visibility";
            IModPublishingResult result = await context.Mods.PublishMod(new ModStagingData
            {
                Id = modId,
                Version = details.Mod.LatestVersion ?? details.Mod.Version,
                MetaData = new ModStagingMetaData { AccessControlLevelState = access },
            });
            if (!result.Success)
            {
                throw new InvalidOperationException($"the visibility of mod {modId} is still "
                    + $"{details.Mod.AccessControlLevelState?.ToString().ToLowerInvariant()}: {result.Error?.Message}");
            }
            Mod.Log.Info($"visibility of mod {modId}: {details.Mod.AccessControlLevelState} -> {access}");
        }

        private BridgeResponse StartVisibilityChange(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error))
            {
                return error;
            }
            request.Query.TryGetValue("modId", out string modId);
            request.Query.TryGetValue("visibility", out string visibility);
            if (string.IsNullOrEmpty(modId) || !modId.All(char.IsDigit))
            {
                return BridgeResponse.Error(400, "modId must be the number of one of your mods");
            }
            if (string.IsNullOrEmpty(visibility) || !TryReadVisibility(visibility, out ModAccessControlLevelState access))
            {
                return BridgeResponse.Error(400, "visibility must be private, hidden, unlisted or public");
            }
            if (!TryStartJob("visibility change", new List<PrefabBase>(), out PublishJob job, out error))
            {
                return error;
            }
            _ = RunJob(job, async () =>
            {
                await ChangeVisibility(job, modId, access);
                job.Step = "checking the mod";
                job.Result = new { modId, asked = access.ToString().ToLowerInvariant(), online = await ReadMod(modId) };
            });
            return BridgeResponse.Json(DescribeJob(job));
        }

        /// <summary>Renames a published mod; its files, version and other texts stay as they are.</summary>
        private static async Task ChangeTitle(PublishJob job, string modId, string title)
        {
            job.Step = "checking your mods";
            List<IModsUploadSupport.ModInfo> mods = await ParadoxMods.ListAllModsByMe(Array.Empty<string>())
                ?? throw new InvalidOperationException("could not read your mods; nothing was changed");
            if (!mods.Any(m => m.m_PublishedID == modId))
            {
                throw new InvalidOperationException($"mod {modId} is not one of your mods");
            }
            IModsUploadSupport.ModInfo same = mods.FirstOrDefault(m => m.m_PublishedID != modId
                && string.Equals(m.m_DisplayName?.Trim(), title, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(same.m_PublishedID))
            {
                throw new InvalidOperationException($"you already have a mod with this title (id {same.m_PublishedID})");
            }
            IContext context = SdkContext(ParadoxMods);
            IModDetailsResult details = await context.Mods.GetDetails(modId);
            if (!details.Success || details.Mod == null || details.Mod.State != ModState.Published)
            {
                throw new InvalidOperationException($"mod {modId} is not published yet, its title was not changed");
            }
            if (details.Mod.DisplayName == title)
            {
                return;
            }
            job.Step = "changing the title";
            IModPublishingResult result = await context.Mods.PublishMod(new ModStagingData
            {
                Id = modId,
                Version = details.Mod.LatestVersion ?? details.Mod.Version,
                MetaData = new ModStagingMetaData { DisplayName = title },
            });
            if (!result.Success)
            {
                throw new InvalidOperationException($"the title of mod {modId} was not changed: {result.Error?.Message}");
            }
            Mod.Log.Info($"title of mod {modId}: {details.Mod.DisplayName} -> {title}");
        }

        private BridgeResponse StartTitleChange(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error))
            {
                return error;
            }
            request.Query.TryGetValue("modId", out string modId);
            request.Query.TryGetValue("title", out string title);
            title = title?.Trim();
            if (string.IsNullOrEmpty(modId) || !modId.All(char.IsDigit))
            {
                return BridgeResponse.Error(400, "modId must be the number of one of your mods");
            }
            if (string.IsNullOrEmpty(title))
            {
                return BridgeResponse.Error(400, "missing 'title'");
            }
            if (!TryStartJob("title change", new List<PrefabBase>(), out PublishJob job, out error))
            {
                return error;
            }
            _ = RunJob(job, async () =>
            {
                await ChangeTitle(job, modId, title);
                job.Step = "checking the mod";
                job.Result = new { modId, asked = title, online = await ReadMod(modId) };
            });
            return BridgeResponse.Json(DescribeJob(job));
        }

        /// <summary>Asks Paradox Mods for the tags and the player's mods, as opening the upload panel does.</summary>
        private static async Task<PdxAssetUploadHandle> OpenUpload(List<PrefabBase> prefabs)
        {
            PdxAssetUploadHandle handle = prefabs.Count == 0 ? new PdxAssetUploadHandle()
                : new PdxAssetUploadHandle(prefabs[0].asset, prefabs.Skip(1).Select(p => (AssetData)p.asset).ToArray());
            if (!PlatformManager.instance.hasConnectivity || !handle.LoggedIn())
            {
                throw new InvalidOperationException("not logged in to Paradox Mods; log in from the game's main menu");
            }
            await handle.SyncPlatformData();
            // The handle takes over the answers in a later frame.
            for (int i = 0; i < 50 && handle.availableTags.Length == 0; i++)
            {
                await Task.Delay(100);
            }
            if (handle.availableTags.Length == 0)
            {
                throw new InvalidOperationException("Paradox Mods returned no tags; retry later");
            }
            return handle;
        }

        /// <summary>Reads the account's upload data; changes nothing online.</summary>
        private BridgeResponse StartUploadInfo(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error))
            {
                return error;
            }
            var prefabs = new List<PrefabBase>();
            if (request.Query.ContainsKey("prefabs") && !TryFindOwnAssets(request, out prefabs, out error))
            {
                return error;
            }
            request.Query.TryGetValue("modId", out string modId);
            if (!TryStartJob("upload info", prefabs, out PublishJob job, out error))
            {
                return error;
            }
            _ = RunJob(job, async () =>
            {
                job.Step = "asking Paradox Mods";
                // An upload handle without an asset cannot be synchronized, so ask directly.
                PdxSdkPlatform platform = ParadoxMods;
                if (!PlatformManager.instance.hasConnectivity || platform == null || !platform.cachedLoggedIn)
                {
                    throw new InvalidOperationException("not logged in to Paradox Mods; log in from the game's main menu");
                }
                string[] automaticTags = prefabs.Count == 0 ? null : (await OpenUpload(prefabs)).tags.ToArray();
                IModsUploadSupport.GameTags tags = await platform.GetTags();
                IModsUploadSupport.SocialProfile profile = await platform.GetSocialProfile();
                List<IModsUploadSupport.ModInfo> mods = await platform.ListAllModsByMe(Array.Empty<string>());
                job.Result = new
                {
                    hasProfile = !string.IsNullOrEmpty(profile.m_Name),
                    automaticTags,
                    availableTags = tags.m_Tags.Select(t => t.m_Id).ToArray(),
                    aiTags = tags.m_AiDisclosureTags.Select(t => new { id = t.m_Id, name = t.m_DisplayName }).ToArray(),
                    aiPolicyUrl = tags.m_AiPolicyUrl,
                    myMods = mods?.Select(m => new { id = m.m_PublishedID, title = m.m_DisplayName }).ToArray(),
                    mod = string.IsNullOrEmpty(modId) ? null : await ReadMod(modId),
                };
            });
            return BridgeResponse.Json(DescribeJob(job));
        }

        private static async Task<object> ReadMod(string modId)
        {
            IModDetailsResult details = await SdkContext(ParadoxMods).Mods.GetDetails(modId);
            if (!details.Success || details.Mod == null)
            {
                return new { id = modId, found = false, error = details.Error?.Message };
            }
            return new
            {
                id = modId,
                found = true,
                title = details.Mod.DisplayName,
                visibility = details.Mod.AccessControlLevelState?.ToString().ToLowerInvariant(),
                state = details.Mod.State.ToString(),
                version = details.Mod.Version,
                userVersion = details.Mod.UserModVersion,
                shortDescription = details.Mod.ShortDescription,
                longDescription = details.Mod.LongDescription,
                tags = details.Mod.Tags?.Select(t => t.Id).ToArray(),
                disclosure = details.Mod.Disclosure,
                screenshots = details.Mod.Screenshots?.Count,
                thumbnail = !string.IsNullOrEmpty(details.Mod.ThumbnailUrl),
            };
        }

        private BridgeResponse StartUpload(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error) || TransitToolsBusy(out error)
                || !TryFindOwnAssets(request, out List<PrefabBase> prefabs, out error))
            {
                return error;
            }
            UploadOptions options;
            try
            {
                request.Query.TryGetValue("options", out string json);
                options = JsonConvert.DeserializeObject<UploadOptions>(json ?? "{}",
                    new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Error }) ?? new UploadOptions();
            }
            catch (JsonException e)
            {
                return BridgeResponse.Error(400, "options must be a JSON object: " + e.Message);
            }
            string problem = options.Check();
            if (problem != null)
            {
                return BridgeResponse.Error(400, problem);
            }
            request.TryGetBool("dryRun", out bool dryRun);
            if (!TryStartJob(dryRun ? "upload dry run" : "upload", prefabs, out PublishJob job, out error))
            {
                return error;
            }
            _ = RunJob(job, () => Upload(job, prefabs, options, dryRun));
            return BridgeResponse.Json(DescribeJob(job));
        }

        private static async Task Upload(PublishJob job, List<PrefabBase> prefabs, UploadOptions options, bool dryRun)
        {
            job.Step = "asking Paradox Mods";
            PdxAssetUploadHandle handle = await OpenUpload(prefabs);
            if (string.IsNullOrEmpty(handle.socialProfile.m_Name))
            {
                throw new InvalidOperationException("the Paradox account has no public profile name yet; create one in the game's Paradox Mods window");
            }
            bool update = !string.IsNullOrEmpty(options.ModId);
            List<IModsUploadSupport.ModInfo> mods = await ParadoxMods.ListAllModsByMe(Array.Empty<string>())
                ?? throw new InvalidOperationException("could not read your mods to check for a duplicate; nothing was uploaded");
            IModsUploadSupport.ModInfo same = mods
                .FirstOrDefault(m => string.Equals(m.m_DisplayName?.Trim(), options.Title.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!update && !string.IsNullOrEmpty(same.m_PublishedID))
            {
                throw new InvalidOperationException($"you already have a mod with this title (id {same.m_PublishedID}); pass modId to update it");
            }
            string[] unknown = options.Tags.Except(handle.availableTags.Select(t => t.m_Id)).ToArray();
            if (unknown.Length > 0)
            {
                throw new InvalidOperationException("unknown tags: " + string.Join(", ", unknown));
            }
            unknown = options.AiTags.Except(handle.availableAiDisclosureTags.Select(t => t.m_Id)).ToArray();
            if (unknown.Length > 0)
            {
                throw new InvalidOperationException("unknown aiTags: " + string.Join(", ", unknown) + "; available: "
                    + string.Join(", ", handle.availableAiDisclosureTags.Select(t => t.m_Id)));
            }
            foreach (string tag in options.Tags.Where(t => !handle.tags.Contains(t)))
            {
                handle.AddAdditionalTag(tag);
            }

            PdxSdkPlatform platform = ParadoxMods;
            IModStagingDataBuilder staging = null;
            if (update)
            {
                staging = await platform.GetStagingDataFromExistingMod(options.ModId);
                if (staging == null || staging.Id != options.ModId)
                {
                    throw new InvalidOperationException($"mod {options.ModId} could not be read; is it yours?");
                }
            }

            ILocalAssetDatabase images = AssetDatabase.GetTransient(0L);
            await AssetDatabase.global.RegisterDatabase(images);
            bool submitted = false;
            try
            {
                handle.ClearScreenshots();
                handle.SetPreview(AddImage(images, ImagePath(0, options.Preview), options.Preview));
                for (int i = 0; i < options.Screenshots.Length; i++)
                {
                    handle.AddScreenshot(AddImage(images, ImagePath(i + 1, options.Screenshots[i]), options.Screenshots[i]));
                }
                IModsUploadSupport.ModInfo info = handle.modInfo;
                info.m_DisplayName = options.Title;
                info.m_ShortDescription = options.ShortDescription;
                info.m_LongDescription = options.LongDescription;
                info.m_UserModVersion = options.Version ?? "1.0";
                info.m_Changelog = options.Changelog ?? string.Empty;
                info.m_SystemTags = options.AiTags;
                info.m_Disclosure = options.AiDisclosure ?? string.Empty;
                info.m_ExternalLinks = new List<IModsUploadSupport.ExternalLinkData>();
                if (update)
                {
                    info.m_PublishedID = options.ModId;
                }
                handle.modInfo = info;
                handle.updateExisting = update;

                object plan = new
                {
                    options.Title,
                    options.Visibility,
                    tags = handle.tags.Concat(handle.additionalTags).ToArray(),
                    options.AiTags,
                    options.AiDisclosure,
                    gameVersion = info.m_RecommendedGameVersion,
                    screenshots = handle.screenshots.Count,
                    modDependencies = info.m_ModDependencies.Select(d => d.m_Id).ToArray(),
                    dlcDependencies = info.m_DLCDependencies,
                    assets = handle.assets.Select(a => a.name).ToArray(),
                };
                if (dryRun)
                {
                    job.Result = new { dryRun, uploaded = false, plan };
                    return;
                }

                job.Step = "packaging";
                IModsUploadSupport.ModOperationResult result = await handle.BeginSubmit(keepIntermediateFiles: false);
                submitted = true;
                ThrowIfFailed(result, "preparing the upload");

                // From here on instead of handle.FinalizeSubmit, which sends no visibility:
                // the mod must never be public, not even until a second request.
                job.Step = "uploading";
                staging = (staging ?? await platform.GetStagingDataFromScratch())
                    .WithModMetaData(m =>
                    {
                        if (options.Access.HasValue)
                        {
                            m.WithAccessControlLevelState(options.Access.Value);
                        }
                    });
                if (options.Access.HasValue && staging.MetaData?.AccessControlLevelState != options.Access)
                {
                    throw new InvalidOperationException("the visibility could not be set; nothing was uploaded");
                }
                result = await platform.Publish(staging, handle.modInfo);
                ThrowIfFailed(result, "the upload");
                string id = result.m_ModInfo.m_PublishedID;
                Mod.Log.Info($"uploaded mod {id} ({options.Visibility})");
                job.Result = new { uploaded = true, modId = id, plan };

                try
                {
                    if (options.Access.HasValue)
                    {
                        await ChangeVisibility(job, id, options.Access.Value);
                    }
                    job.Step = "checking the uploaded mod";
                    job.Result = new { uploaded = true, modId = id, plan, online = await ReadMod(id) };
                }
                catch (Exception e)
                {
                    Mod.Log.Warn($"mod {id} was uploaded but its visibility could not be set or read back: {e.Message}");
                    job.Result = new { uploaded = true, modId = id, plan, warning = e.Message };
                }
            }
            finally
            {
                if (submitted)
                {
                    DeleteLeftovers(handle);
                }
                await AssetDatabase.global.UnregisterDatabase(images);
                images.MarkForDeletion();
                images.Dispose();
            }
        }

        private static AssetDataPath ImagePath(int index, string file)
        {
            return AssetDataPath.Create("CS2MCPUpload", $"{index}_{Path.GetFileName(file)}", hasExtension: true);
        }

        private static void ThrowIfFailed(IModsUploadSupport.ModOperationResult result, string step)
        {
            if (!result.m_Success)
            {
                throw new InvalidOperationException($"{step} failed: {string.Join("; ", result.m_Error.GetLines())}");
            }
        }

        /// <summary>What FinalizeSubmit does at its end: removes the package made for the upload and the upload folder.</summary>
        private static void DeleteLeftovers(PdxAssetUploadHandle handle)
        {
            try
            {
                System.Reflection.FieldInfo field = typeof(PdxAssetUploadHandle).GetField("m_PackageToDelete", kAnyMember);
                if (field?.GetValue(handle) is PackageAsset package)
                {
                    PackageHelper.DeletePackage(package);
                    field.SetValue(handle, null);
                }
                handle.Cleanup();
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"could not remove temporary upload files: {e.Message}");
            }
        }
    }
}
