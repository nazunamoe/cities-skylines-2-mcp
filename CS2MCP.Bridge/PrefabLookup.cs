using Game.Prefabs;
using Unity.Entities;

namespace CS2MCP
{
    internal static class PrefabLookup
    {
        /// <summary>
        /// The prefab of an entity, or null if it is missing. PrefabSystem.GetPrefab throws for the
        /// placeholder prefabs that a save gets for assets of mods that are not installed.
        /// </summary>
        public static T PrefabOrNull<T>(this PrefabSystem prefabs, Entity entity) where T : PrefabBase
        {
            return prefabs.TryGetPrefab(entity, out T prefab) ? prefab : null;
        }
    }
}
