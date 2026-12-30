using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Colossal.AssetPipeline;
using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game.AssetPipeline;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Settings;
using Game.Tools;
using Game.UI.Editor;
using Unity.Entities;
using Unity.IO.LowLevel.Unsafe;

namespace CS2MCP
{
    /// <summary>
    /// Imports a model folder (FBX + textures) as an asset through the same
    /// entry point as the editor's own import panel,
    /// AssetImportPanel.ImportAssets, with the editor's import seed. An import
    /// takes many seconds, so it runs as one background job that is polled.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private const BindingFlags kAnyMember =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private sealed class ImportJob
        {
            public int Id;
            public AssetFolderCheck Source;
            public string Mode;
            public bool Overwrite;
            // Written last on the main thread and read first by the status request, so a finished job is complete.
            public volatile string State = "running";
            public string Error;
            public string PrefabType;
            public readonly Stopwatch Clock = Stopwatch.StartNew();
            public readonly List<string> Warnings = new List<string>();
            public readonly List<string> Errors = new List<string>();
        }

        private volatile ImportJob m_ImportJob;

        private bool IsImporting => m_ImportJob != null && m_ImportJob.State == "running";

        private static AssetFolderCheck CheckImportFolder(BridgeRequest request)
        {
            request.Query.TryGetValue("folder", out string folder);
            request.Query.TryGetValue("root", out string root);
            return AssetFolderCheck.Run(folder, root, SharedSettings.instance?.editor?.lastSelectedProjectRootDirectory);
        }

        private static string EditorImportSeed()
        {
            string seed = SharedSettings.instance?.editor?.importSeed ?? EditorSettings.CreateDefaultImportSeed();
            return string.IsNullOrWhiteSpace(seed) ? null : seed;
        }

        /// <summary>
        /// The writable asset that an earlier import of the same folder made.
        /// Must build the same path as AssetImportPanel.ImportAssets.
        /// </summary>
        private static bool TryFindImported(AssetFolderCheck source, out PrefabBase prefab)
        {
            AssetDataPath path = AssetImportPipeline.GetPath(EditorImportSeed(), source.AssetName,
                HashUtils.GetObjectName(source.AssetName, source.RelativePath), DataType.Prefab, AssetDatabase.user);
            foreach (Type type in new[] { typeof(BuildingPrefab), typeof(StaticObjectPrefab), typeof(BuildingExtensionPrefab) })
            {
                if (AssetImportPanel.ExistsAndIsWritable(path, type, out PrefabAsset asset))
                {
                    prefab = asset.GetInstance<PrefabBase>();
                    return prefab != null;
                }
            }
            prefab = null;
            return false;
        }

        private bool TryFindObjectPrefab(string name, out PrefabBase prefab)
        {
            return TryFindPrefabByName(BuildingPrefabQuery, name, out _, out prefab)
                || TryFindPrefabByName(PropPrefabQuery, name, out _, out prefab);
        }

        private BridgeResponse CheckAssetImport(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error))
            {
                return error;
            }
            AssetFolderCheck check = CheckImportFolder(request);
            string existing = "none";
            if (check.AssetName != null)
            {
                if (TryFindImported(check, out _))
                {
                    existing = "sameSource";
                }
                else if (TryFindObjectPrefab(check.AssetName, out _) || TryFindPrefabByName(TreePrefabQuery, check.AssetName, out _, out _))
                {
                    existing = "nameTaken";
                }
            }
            return BridgeResponse.Json(new
            {
                ok = check.Ok && existing != "nameTaken",
                folder = check.Folder,
                root = check.Root,
                assetName = check.AssetName,
                models = check.Models,
                textures = check.Textures,
                errors = check.Errors,
                warnings = check.Warnings,
                existing,
                note = "existing: sameSource = imported from this folder before, needs overwrite=true; " +
                       "nameTaken = another asset has this name, rename the folder; none = new asset. " +
                       "Only file layout and names are checked, not the model itself.",
            });
        }

        private BridgeResponse StartAssetImport(BridgeRequest request)
        {
            if (!TryGetEditor(out BridgeResponse error))
            {
                return error;
            }
            if (TransitToolsBusy(out error))
            {
                return error;
            }

            AssetFolderCheck check = CheckImportFolder(request);
            if (!check.Ok)
            {
                return BridgeResponse.Error(400, "cannot import: " + string.Join("; ", check.Errors));
            }

            request.Query.TryGetValue("kind", out string kind);
            request.Query.TryGetValue("template", out string templateName);
            request.TryGetBool("overwrite", out bool overwrite);
            if (string.IsNullOrEmpty(kind) == string.IsNullOrEmpty(templateName))
            {
                return BridgeResponse.Error(400, "provide either kind=prop|building or template=<prefab name>");
            }

            AssetImportPanel.Preset preset;
            PrefabBase template = null;
            string mode;
            if (!string.IsNullOrEmpty(templateName))
            {
                if (!TryFindObjectPrefab(templateName, out template) || !(template is ObjectGeometryPrefab))
                {
                    return BridgeResponse.Error(404, $"no building or prop prefab '{templateName}'; search via /prefabs?category=building|prop");
                }
                preset = AssetImportPanel.Preset.ExistingPrefab;
                if (AssetImportPanel.IsLocalizedObjectPreset(preset, template) || AssetImportPanel.IsAgingTreePreset(preset, template))
                {
                    return BridgeResponse.Error(400, "trees and localized objects are not supported as templates");
                }
                mode = "template " + template.name;
            }
            else if (kind == "prop" || kind == "building")
            {
                preset = kind == "prop" ? AssetImportPanel.Preset.StaticObject : AssetImportPanel.Preset.Building;
                mode = kind;
            }
            else
            {
                return BridgeResponse.Error(400, "kind must be 'prop' or 'building'");
            }

            if (TryFindImported(check, out PrefabBase existing))
            {
                if (!overwrite)
                {
                    return BridgeResponse.Error(409, $"'{check.AssetName}' was already imported from this folder; pass overwrite=true to replace its meshes and textures");
                }
                // As its own template the asset is updated in place: the game
                // replaces its meshes and keeps the properties set in the editor.
                preset = AssetImportPanel.Preset.ExistingPrefab;
                template = existing;
                mode = "update of the existing asset";
                CloseModelFiles(existing);
            }
            else if (TryFindObjectPrefab(check.AssetName, out _) || TryFindPrefabByName(TreePrefabQuery, check.AssetName, out _, out _))
            {
                return BridgeResponse.Error(409, $"another asset is already named '{check.AssetName}'; rename the folder and its files. " +
                    "If you imported this folder before, pass the root used then");
            }

            AssetImportPanel panel = World.GetExistingSystemManaged<AssetImportPanel>();
            FieldInfo panelImporting = typeof(AssetImportPanel).GetField("m_Importing", kAnyMember);
            if (panel != null && panelImporting?.GetValue(panel) is bool panelBusy && panelBusy)
            {
                return BridgeResponse.Error(409, "the editor's import panel is importing; retry when it has finished");
            }

            var job = new ImportJob
            {
                Id = (m_ImportJob?.Id ?? 0) + 1,
                Source = check,
                Mode = mode,
                Overwrite = existing != null,
            };
            job.Warnings.AddRange(check.Warnings);
            m_ImportJob = job;
            _ = RunAssetImport(job, preset, template, panel, panelImporting);
            return BridgeResponse.Json(DescribeImport(job));
        }

        /// <summary>
        /// Once an asset is in view, Unity keeps its model files open and the import
        /// cannot replace them: it would end as completed, with the old model.
        /// </summary>
        private static void CloseModelFiles(PrefabBase prefab)
        {
            if (!(prefab is ObjectGeometryPrefab owner) || owner.m_Meshes == null)
            {
                return;
            }
            foreach (RenderPrefab mesh in owner.m_Meshes.Select(info => info?.m_Mesh).OfType<RenderPrefab>())
            {
                RenderPrefab[] lods = mesh.TryGet(out LodProperties levels) && levels.m_LodMeshes != null
                    ? levels.m_LodMeshes : Array.Empty<RenderPrefab>();
                foreach (RenderPrefab model in lods.Prepend(mesh).Where(r => r != null && r.hasGeometryAsset))
                {
                    GeometryAsset geometry = model.geometryAsset;
                    AsyncReadManager.CloseCachedFileAsync(geometry.database.GetAsyncReadDescriptor(geometry.id).path).Complete();
                }
            }
        }

        private async Task RunAssetImport(ImportJob job, AssetImportPanel.Preset preset, PrefabBase template,
            AssetImportPanel panel, FieldInfo panelImporting)
        {
            // The pipeline first reads all files on this thread; answer the request before that.
            await Task.Yield();

            string pipelineLog = null;
            long pipelineOffset = 0;
            long modOffset = 0;
            try
            {
                pipelineLog = LogManager.GetLogger("AssetPipeline").logPath;
                pipelineOffset = LogLength(pipelineLog);
                modOffset = LogLength(Mod.Log.logPath);
                SetPanelImporting(panel, panelImporting, true);
                Mod.Log.Info($"importing {job.Source.Folder} ({job.Mode})");

                // Logs exceptions instead of throwing them, hence the check of the result below.
                AssetImportPanel.PrefabFactory factory = await AssetImportPanel.ImportAssets(
                    job.Source.Root, job.Source.Folder, EditorImportSeed(), preset, template, World, Mod.Log,
                    AssetImportPipeline.SettingsOverrides.CreateSnapshot());

                if (factory != null && factory.rootPrefabs.Count > 0 && TryFindImported(job.Source, out PrefabBase prefab))
                {
                    job.PrefabType = prefab.GetType().Name;
                    // The game ends an import with its placement tool active, which would block ours.
                    World.GetOrCreateSystemManaged<ToolSystem>().activeTool = World.GetOrCreateSystemManaged<DefaultToolSystem>();
                }
                else
                {
                    job.Error = "the game created no asset; see errors";
                }
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"asset import failed: {e}");
                job.Error = $"{e.GetType().Name}: {e.Message}";
            }
            finally
            {
                SetPanelImporting(panel, panelImporting, false);
                ReadLog(pipelineLog, pipelineOffset, job);
                ReadLog(Mod.Log.logPath, modOffset, job);
                job.Clock.Stop();
                job.State = job.Error == null ? "completed" : "failed";
                Mod.Log.Info($"import of {job.Source.AssetName} {job.State} after {job.Clock.Elapsed.TotalSeconds:F1}s");
            }
        }

        /// <summary>Keeps the panel's Import button disabled meanwhile: the pipeline runs one import at a time.</summary>
        private static void SetPanelImporting(AssetImportPanel panel, FieldInfo field, bool value)
        {
            try
            {
                if (panel != null)
                {
                    field?.SetValue(panel, value);
                }
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"could not update the import panel: {e.Message}");
            }
        }

        private static long LogLength(string path)
        {
            try
            {
                return !string.IsNullOrEmpty(path) && File.Exists(path) ? new FileInfo(path).Length : 0;
            }
            catch (IOException)
            {
                return 0;
            }
        }

        private static void ReadLog(string path, long offset, ImportJob job)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    stream.Seek(offset <= stream.Length ? offset : 0, SeekOrigin.Begin);
                    string log = reader.ReadToEnd();
                    lock (job)
                    {
                        AssetFolderCheck.ParseLog(log, job.Warnings, job.Errors);
                    }
                }
            }
            catch (Exception e)
            {
                lock (job)
                {
                    job.Warnings.Add($"could not read {path}: {e.Message}");
                }
            }
        }

        /// <summary>
        /// Progress of long jobs. These block the main thread for up to minutes, so
        /// this runs on the HTTP thread: it may read the job records only, never the game.
        /// </summary>
        public BridgeResponse AnswerOffMainThread(BridgeRequest request)
        {
            switch (request.Path)
            {
                case "/editor/import/status":
                    return AssetImportStatus();
                case "/editor/publish/status":
                    return PublishStatus();
                default:
                    return null;
            }
        }

        private BridgeResponse AssetImportStatus()
        {
            ImportJob job = m_ImportJob;
            return job == null
                ? BridgeResponse.Json(new { state = "none", note = "no import since the game started" })
                : BridgeResponse.Json(DescribeImport(job));
        }

        private static object DescribeImport(ImportJob job)
        {
            string state = job.State;
            bool completed = state == "completed";
            string[] errors;
            string[] warnings;
            lock (job)
            {
                errors = job.Errors.ToArray();
                warnings = job.Warnings.ToArray();
            }
            return new
            {
                id = job.Id,
                state,
                assetName = job.Source.AssetName,
                folder = job.Source.Folder,
                root = job.Source.Root,
                mode = job.Mode,
                overwrote = job.Overwrite,
                seconds = Math.Round(job.Clock.Elapsed.TotalSeconds, 1),
                progress = state == "running" ? ReadImportProgress() : null,
                prefab = completed ? job.Source.AssetName : null,
                prefabType = job.PrefabType,
                error = job.Error,
                errors,
                warnings,
                note = completed
                    ? "place it with /build/editor/place and check it with a screenshot; errors can remain even when an asset was created"
                    : null,
            };
        }

        /// <summary>Progress text the pipeline keeps privately; null if the game changed it.</summary>
        private static string ReadImportProgress()
        {
            object progress = typeof(AssetImportPipeline).GetField("s_Progress", kAnyMember)?.GetValue(null);
            Type type = progress?.GetType();
            string title = type?.GetField("title", kAnyMember)?.GetValue(progress) as string;
            string description = type?.GetField("description", kAnyMember)?.GetValue(progress) as string;
            string text = string.Join(" - ", new[] { title, description }.Where(s => !string.IsNullOrEmpty(s)));
            return text.Length > 0 ? text : null;
        }

        private bool TryGetEditor(out BridgeResponse error)
        {
            if (!TryGetCityOrEditor(out bool inEditor, out error) && inEditor)
            {
                return false;
            }
            error = inEditor ? null : BridgeResponse.Error(409, "the editor is not open; open it from the main menu");
            return inEditor;
        }
    }
}
