using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CS2MCP
{
    public static class AssetFolderCheckTests
    {
        public static int Run()
        {
            int checks = 0;
            Action<bool, string> check = (condition, message) =>
            {
                if (!condition) throw new Exception(message);
                checks++;
            };
            string root = Path.Combine(Path.GetTempPath(), "cs2mcp-" + Guid.NewGuid().ToString("N"));
            Action<string> file = relative =>
            {
                string path = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, "x");
            };
            try
            {
                foreach (string suffix in new[] { ".fbx", "_Win.fbx", "_LOD1.fbx", "_BaseColor.png", "_Normal.png", "_MaskMap.png" })
                {
                    file("props/Bench/Bench" + suffix);
                }
                string bench = Path.Combine(root, "props", "Bench");

                AssetFolderCheck r = AssetFolderCheck.Run(bench + "\\", null, null);
                check(r.Ok && r.Warnings.Count == 0, "a complete folder has no findings: " + string.Join("; ", r.Errors.Concat(r.Warnings)));
                check(r.AssetName == "Bench" && r.RelativePath == "Bench", "the parent is the default root");
                check(r.Models.Count == 3 && r.Textures.Count == 3, "models and textures are listed");

                r = AssetFolderCheck.Run(bench, null, root);
                check(r.RelativePath == "props/Bench" && r.AssetName == "Bench", "the editor's root is used when it contains the folder");
                r = AssetFolderCheck.Run(bench, null, root.ToUpperInvariant());
                check(r.Folder.StartsWith(r.Root + "/", StringComparison.Ordinal), "folder and root agree in case");
                r = AssetFolderCheck.Run(bench, null, root + "-other");
                check(r.Ok && r.RelativePath == "Bench", "an unrelated editor root is not used");
                check(!AssetFolderCheck.Run(bench, bench, null).Ok, "the root cannot be the folder itself");
                check(!AssetFolderCheck.Run(bench, root + "-other", null).Ok, "an explicit root must contain the folder");

                foreach (string bad in new[] { null, "", "Bench", "C:Bench", @"\\host\share\Bench", "//host/share", "C:\\", bench + "-missing" })
                {
                    check(!AssetFolderCheck.Run(bad, null, null).Ok, "must be refused: " + bad);
                }

                file("props/Bench/_check/preview.png");
                r = AssetFolderCheck.Run(bench, null, null);
                check(r.Ok && r.Warnings.Any(w => w.Contains("_check")), "an image subfolder is a warning");
                file("props/Bench/.old/Old.fbx");
                check(AssetFolderCheck.Run(bench, null, null).Ok, "dot folders are skipped, as in the game");
                file("props/Bench/parts/deep/Part.fbx");
                r = AssetFolderCheck.Run(bench, null, null);
                check(!r.Ok && r.Errors[0].Contains("parts/deep"), "a nested model is an error");
                check(!AssetFolderCheck.Run(Path.Combine(root, "props"), null, null).Ok, "a folder of assets is refused");

                file("Lamp/Model.fbx");
                file("Lamp/Lamp_BaseColor.jpg");
                r = AssetFolderCheck.Run(Path.Combine(root, "Lamp"), null, null);
                check(r.Ok && r.Warnings.Any(w => w.Contains("Lamp.fbx")), "a differently named model is a warning");
                check(r.Warnings.Any(w => w.Contains(".jpg")) && r.Warnings.Any(w => w.Contains("Lamp_BaseColor.png")), "JPG textures do not count");
                file("Man/Man.fbx");
                file("Man/CharacterDescriptor.json");
                check(!AssetFolderCheck.Run(Path.Combine(root, "Man"), null, null).Ok, "characters are refused");

                var warnings = new List<string>();
                var errors = new List<string>();
                AssetFolderCheck.ParseLog(
                    "[2026-12-28 20:06:46,545] [INFO]  Completed. Errors 0\r\n" +
                    "[2026-12-28 20:06:51,900] {Bench Mesh} [WARN]  Mesh was missing lights\r\n" +
                    "   Assets:\r\n" +
                    "[2026-12-28 20:06:52,000] [ERROR]  Error importing Bench.fbx. Skipped...\r\n" +
                    "System.Exception: bad mesh\r\n  at Foo\r\n", warnings, errors);
                check(warnings.Count == 1 && warnings[0] == "Mesh was missing lights", "warnings are read from the log");
                check(errors.Count == 1 && errors[0] == "Error importing Bench.fbx. Skipped... System.Exception: bad mesh", "errors keep their exception");
                AssetFolderCheck.ParseLog(null, warnings, errors);
                check(errors.Count == 1, "an empty log adds nothing");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            return checks;
        }
    }
}
