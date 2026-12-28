using System.Globalization;
using Game;
using Game.Prefabs;
using Game.Rendering;
using Game.SceneFlow;
using Unity.Entities;
using UnityEngine;

namespace CS2MCP
{
    /// <summary>
    /// Asset-editor support: mode checks for the endpoints that work both in a
    /// city and in the editor, static-object (prop) queries and placement in
    /// the editor scene. Placement goes through BridgeToolSystem as in a city,
    /// so the placed object is an ordinary editor object listed in Workspace.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private EntityQuery m_PropPrefabQuery;
        private bool m_PropPrefabQueryCreated;
        private EntityQuery m_PlacedPropQuery;
        private bool m_PlacedPropQueryCreated;

        /// <summary>Prefabs of static objects other than buildings, extensions and trees.</summary>
        private EntityQuery PropPrefabQuery
        {
            get
            {
                if (!m_PropPrefabQueryCreated)
                {
                    m_PropPrefabQuery = EntityManager.CreateEntityQuery(new EntityQueryDesc
                    {
                        All = new[]
                        {
                            ComponentType.ReadOnly<PrefabData>(),
                            ComponentType.ReadOnly<StaticObjectData>(),
                        },
                        None = new[]
                        {
                            ComponentType.ReadOnly<BuildingData>(),
                            ComponentType.ReadOnly<BuildingExtensionData>(),
                            ComponentType.ReadOnly<TreeData>(),
                            ComponentType.ReadOnly<NetObjectData>(),
                        },
                    });
                    m_PropPrefabQueryCreated = true;
                }
                return m_PropPrefabQuery;
            }
        }

        /// <summary>Placed standalone props; keep in step with IsStandaloneProp.</summary>
        private EntityQuery PlacedPropQuery
        {
            get
            {
                if (!m_PlacedPropQueryCreated)
                {
                    m_PlacedPropQuery = EntityManager.CreateEntityQuery(new EntityQueryDesc
                    {
                        All = new[]
                        {
                            ComponentType.ReadOnly<Game.Objects.Static>(),
                            ComponentType.ReadOnly<Game.Objects.Transform>(),
                            ComponentType.ReadOnly<PrefabRef>(),
                        },
                        None = new[]
                        {
                            ComponentType.ReadOnly<Game.Tools.Temp>(),
                            ComponentType.ReadOnly<Game.Common.Deleted>(),
                            ComponentType.ReadOnly<Game.Common.Owner>(),
                            ComponentType.ReadOnly<Game.Buildings.Building>(),
                            ComponentType.ReadOnly<Game.Objects.Tree>(),
                            ComponentType.ReadOnly<Game.Objects.Plant>(),
                            ComponentType.ReadOnly<Game.Objects.Attached>(),
                            ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                        },
                    });
                    m_PlacedPropQueryCreated = true;
                }
                return m_PlacedPropQuery;
            }
        }

        /// <summary>
        /// True for a prop that stands on its own. Building sub-objects, objects
        /// attached to roads (such as transit stops) and outside connections are
        /// excluded, so that demolishing can never remove those.
        /// </summary>
        private bool IsStandaloneProp(Entity entity)
        {
            return EntityManager.HasComponent<Game.Objects.Static>(entity)
                && EntityManager.HasComponent<Game.Objects.Transform>(entity)
                && !EntityManager.HasComponent<Game.Tools.Temp>(entity)
                && !EntityManager.HasComponent<Game.Common.Owner>(entity)
                && !EntityManager.HasComponent<Game.Objects.Attached>(entity)
                && !EntityManager.HasComponent<Game.Objects.OutsideConnection>(entity);
        }

        /// <summary>Like TryGetCity, but also accepts the editor, which has no city.</summary>
        private bool TryGetCityOrEditor(out bool inEditor, out BridgeResponse error)
        {
            GameManager manager = GameManager.instance;
            inEditor = manager != null && manager.gameMode == GameMode.Editor;
            if (!inEditor)
            {
                return TryGetCity(out _, out error);
            }
            if (manager.isGameLoading)
            {
                error = BridgeResponse.Error(409, "the editor is still loading, try again shortly");
                return false;
            }
            error = null;
            return true;
        }

        /// <summary>
        /// Place an asset in the editor scene. Without x and z it goes to the
        /// camera's look-at point.
        /// </summary>
        private BridgeResponse PlaceInEditor(BridgeRequest request)
        {
            if (!TryGetCityOrEditor(out bool inEditor, out BridgeResponse error) && inEditor)
            {
                return error;
            }
            if (!inEditor)
            {
                return BridgeResponse.Error(409, "the editor is not open; open it from the main menu, or use /build/place in a city");
            }

            bool hasX = request.Query.ContainsKey("x");
            bool hasZ = request.Query.ContainsKey("z");
            if (hasX != hasZ)
            {
                return BridgeResponse.Error(400, "provide both x and z, or neither to use the camera's look-at point");
            }
            if (!hasX)
            {
                IGameCameraController camera = World.GetOrCreateSystemManaged<CameraUpdateSystem>().activeCameraController;
                if (camera == null)
                {
                    return BridgeResponse.Error(503, "no active camera; provide x and z");
                }
                Vector3 pivot = camera.pivot;
                request.Query["x"] = pivot.x.ToString("R", CultureInfo.InvariantCulture);
                request.Query["z"] = pivot.z.ToString("R", CultureInfo.InvariantCulture);
            }
            return PlaceBuilding(request);
        }
    }
}
