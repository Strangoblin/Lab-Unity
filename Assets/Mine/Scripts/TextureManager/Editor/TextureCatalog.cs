using UnityEngine;
using UnityEditor;
using Mine.RampBaker;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Object = UnityEngine.Object;

namespace Mine.TextureManager
{
    /// <summary>One entry per main asset under Assets. No scene, material or dependency traversal.</summary>
    internal sealed class TextureCatalog
    {
        internal enum Filter { All, LUT, Tex2D, Tex3D, Cube, Array, RT, Ramp }
        private const string LutLabel = "LUT";
        private static readonly Regex LutName = new(@"(?:^|[^A-Za-z]|(?<=[a-z])(?=L))(?i:lut)(?:$|[^a-z])");

        internal readonly string Guid;
        internal readonly string Path;
        internal readonly string Name;
        internal readonly Filter Kind;
        internal readonly bool NamedLut;
        internal readonly bool LabelledLut;
        internal bool IsLut => NamedLut || LabelledLut;

        private TextureCatalog(string guid, string path, Filter kind)
        {
            Guid = guid;
            Path = path;
            Kind = kind;
            Name = System.IO.Path.GetFileNameWithoutExtension(path);
            if (kind == Filter.Ramp) return;
            NamedLut = LutName.IsMatch(Name) || path.EndsWith(".cube", StringComparison.OrdinalIgnoreCase);
            LabelledLut = AssetDatabase.GetLabels(new GUID(guid)).Any(IsLutLabel);
        }

        internal static List<TextureCatalog> Scan()
        {
            var result = new List<TextureCatalog>();
            foreach (string guid in AssetDatabase.FindAssets("t:Texture t:ColorRampAsset", new[] { "Assets" }).Distinct())
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var type = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (type == null) continue;
                Filter kind;
                if (type == typeof(ColorRampAsset)) kind = Filter.Ramp;
                else if (typeof(RenderTexture).IsAssignableFrom(type)) kind = Filter.RT;
                else if (type == typeof(Texture2DArray) || type == typeof(CubemapArray)) kind = Filter.Array;
                else if (type == typeof(Cubemap)) kind = Filter.Cube;
                else if (type == typeof(Texture3D)) kind = Filter.Tex3D;
                else if (typeof(Texture2D).IsAssignableFrom(type)) kind = Filter.Tex2D;
                else continue;
                result.Add(new TextureCatalog(guid, path, kind));
            }
            return result.OrderByDescending(item => item.IsLut)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Path).ToList();
        }

        internal bool Matches(Filter filter) => filter == Filter.All || filter == Kind || filter == Filter.LUT && IsLut;

        internal bool MatchesScope(string search, HashSet<string> files, string[] folders)
        {
            if (files.Count + folders.Length != 0 && !files.Contains(Guid) &&
                !folders.Any(folder => Path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))) return false;
            return Path.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static string Dimensions(Texture texture)
        {
            int depth = texture switch
            {
                Texture3D volume => volume.depth,
                Texture2DArray array => array.depth,
                CubemapArray cubes => cubes.cubemapCount,
                RenderTexture rt => rt.volumeDepth,
                _ => 1
            };
            return $"{texture.width} × {texture.height}" + (depth > 1 ? $" × {depth}" : "");
        }

        // ════════════════════════════════════════════════════════════
        //  File operations — recheck identity at the time of the action
        // ════════════════════════════════════════════════════════════

        private Object RequireAsset(bool editable)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(Path);
            if (!asset || AssetDatabase.AssetPathToGUID(Path) != Guid || !(asset is Texture or ColorRampAsset))
                throw new InvalidOperationException("The asset changed. Refresh the catalog.");
            if (editable && !AssetDatabase.IsOpenForEdit(asset))
                throw new InvalidOperationException("Asset is read-only: " + Path);
            return asset;
        }

        private static bool IsLutLabel(string value) => string.Equals(value, LutLabel, StringComparison.OrdinalIgnoreCase);

        internal string ToggleLabel()
        {
            var asset = RequireAsset(true);
            if (Kind == Filter.Ramp) throw new InvalidOperationException("Only textures can be tagged as LUTs.");
            var labels = AssetDatabase.GetLabels(asset).Where(label => !IsLutLabel(label)).ToList();
            if (!LabelledLut) labels.Add(LutLabel);
            AssetDatabase.SetLabels(asset, labels.ToArray());
            return Guid;
        }

        internal string Duplicate()
        {
            RequireAsset(false);
            string destination = AssetDatabase.GenerateUniqueAssetPath(Path);
            if (!AssetDatabase.CopyAsset(Path, destination))
                throw new IOException("Could not copy " + Path);
            return AssetDatabase.AssetPathToGUID(destination);
        }

        internal string Rename(string name)
        {
            RequireAsset(true);
            name = name.Trim();
            if (name == Name) return Guid;
            if (name.Length == 0 || name.StartsWith(".") || name.EndsWith(".") ||
                name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny("\\/:*?\"<>|".ToCharArray()) >= 0)
                throw new ArgumentException("Enter a valid file name without the extension.");
            string destination = Path.Substring(0, Path.LastIndexOf('/') + 1) + name + System.IO.Path.GetExtension(Path);
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("Path in use: " + destination);
            string error = AssetDatabase.RenameAsset(Path, name);
            if (!string.IsNullOrEmpty(error)) throw new IOException(error);
            return Guid;
        }

        internal string Trash()
        {
            var asset = RequireAsset(true);
            if (AssetDatabase.LoadAllAssetsAtPath(Path).Any(item => item != asset))
                throw new InvalidOperationException("This file contains sub-assets. Manage it in the Project window.");
            if (!EditorUtility.DisplayDialog("Move asset to Trash?",
                Path + "\n\nReferences are not checked. Links to this asset may break.", "Move to Trash", "Cancel"))
                return Guid;
            if (!AssetDatabase.MoveAssetToTrash(Path)) throw new IOException("Could not trash " + Path);
            return null;
        }
    }
}
