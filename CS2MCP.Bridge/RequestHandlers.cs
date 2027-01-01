using System;
using System.Collections.Generic;
using Game;
using Game.City;
using Game.SceneFlow;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using UnityEngine;

namespace CS2MCP
{
    /// <summary>
    /// Executes bridge requests. Every method here runs on the simulation main
    /// thread (called from BridgeSystem.OnUpdate), so direct ECS access is safe.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private readonly BridgeSystem m_System;

        public RequestHandlers(BridgeSystem system)
        {
            m_System = system;
        }

        private World World => m_System.World;
        private EntityManager EntityManager => m_System.EntityManager;

        /// <summary>
        /// Non-null while the sim has not ticked since load: unlock replay may
        /// be pending and 'locked' flags / tax ranges read from ECS can be stale.
        /// </summary>
        private string LockStalenessWarning => m_System.SimulationHasTickedSinceLoad
            ? null
            : "simulation has not run since this save was loaded; 'locked' flags and ranges may be STALE " +
              "(unlock processing is pending). Unpause briefly via /sim/control for accurate values.";

        /// <summary>
        /// Locked is an IEnableableComponent: unlocking DISABLES it rather than
        /// removing it, so HasComponent alone would misreport every unlockable
        /// prefab as locked. Both checks are required.
        /// </summary>
        private bool IsLocked(Entity prefabEntity)
        {
            return EntityManager.HasComponent<Game.Prefabs.Locked>(prefabEntity)
                && EntityManager.IsComponentEnabled<Game.Prefabs.Locked>(prefabEntity);
        }

        public BridgeResponse Handle(BridgeRequest request)
        {
            if (BlockedByPlaysetSwitch(request.Path))
            {
                return BridgeResponse.Error(409, "the game is still applying a playset switch; retry when /game/playsets reports applying=false");
            }
            switch (request.Path)
            {
                case "/state":
                    return GetState();
                case "/city/overview":
                    return GetCityOverview();
                case "/city/demand":
                    return GetDemand();
                case "/city/budget":
                    return GetBudget();
                case "/city/services":
                    return GetServices();
                case "/city/labor":
                    return GetLabor();
                case "/city/statistics":
                    return GetStatistics(request);
                case "/city/taxes":
                    return GetTaxes();
                case "/city/taxes/set":
                    return HandleSetTax(request);
                case "/city/taxes/resource":
                    return HandleResourceTax(request);
                case "/city/policies":
                    return GetPolicies();
                case "/city/policies/set":
                    return HandleSetPolicy(request);
                case "/city/service-budgets":
                    return GetServiceBudgets();
                case "/city/service-budgets/set":
                    return HandleSetServiceBudget(request);
                case "/prefabs":
                    return GetPrefabs(request);
                case "/build/place":
                    return PlaceBuilding(request);
                case "/build/road":
                    return BuildRoad(request);
                case "/build/upgrade":
                    return HandleUpgradeRoad(request);
                case "/build/junction":
                    return SetJunctionControl(request);
                case "/zones":
                    return GetZoneTypes();
                case "/build/zone":
                    return ZoneArea(request);
                case "/build/editor/place":
                    return PlaceInEditor(request);
                case "/build/editor/import":
                    return StartAssetImport(request);
                case "/editor/import/check":
                    return CheckAssetImport(request);
                case "/editor/asset":
                    return GetAssetProperties(request);
                case "/editor/asset/subnets":
                    return GetSubNets(request);
                case "/editor/asset/subnets/set":
                    return SetSubNets(request);
                case "/editor/asset/path/plan":
                    return PlanAssetPath(request);
                case "/editor/asset/text":
                    return GetAssetText(request);
                case "/editor/asset/text/set":
                    return SetAssetText(request);
                case "/editor/asset/icon/set":
                    return SetAssetIcon(request);
                case "/build/editor/package":
                    return BuildPackage(request);
                case "/build/editor/upload":
                    return StartUpload(request);
                case "/build/editor/upload/visibility":
                    return StartVisibilityChange(request);
                case "/build/editor/upload/title":
                    return StartTitleChange(request);
                case "/build/editor/upload/info":
                    return StartUploadInfo(request);
                case "/editor/asset/subobjects":
                    return GetSubObjects(request);
                case "/editor/asset/subobjects/set":
                    return SetSubObjects(request);
                case "/editor/asset/set":
                    return SetAssetProperties(request);
                case "/editor/time":
                    return GetEditorTime();
                case "/editor/time/set":
                    return SetEditorTime(request);
                case "/build/demolish":
                    return Demolish(request);
                case "/city/buildings":
                    return ListBuildings(request);
                case "/city/roads":
                    return ListRoads(request);
                case "/city/loan":
                    return GetLoan();
                case "/city/loan/set":
                    return SetLoan(request);
                case "/city/fees":
                    return GetFees();
                case "/city/fees/set":
                    return SetFee(request);
                case "/city/objects":
                    return ListObjects(request);
                case "/camera":
                    return GetCamera();
                case "/camera/set":
                    return SetCamera(request);
                case "/city/terrain":
                    return GetTerrain(request);
                case "/city/gridmap":
                    return GetGridMap(request);
                case "/city/zoning":
                    return GetZoning(request);
                case "/city/notifications":
                    return GetNotifications(request);
                case "/entity/inspect":
                    return InspectEntity(request);
                case "/sim/control":
                    return SimControl(request);
                case "/sim/run":
                    return SimRun(request);
                case "/ui/popups":
                    return GetPopups();
                case "/ui/popups/dismiss":
                    return DismissPopups();
                case "/ui/popups/set":
                    return SetPopups(request);
                case "/game/save":
                    return SaveGame(request);
                case "/game/maps":
                    return ListMaps();
                case "/game/mods":
                    return ListMods(request);
                case "/game/playsets":
                    return ListPlaysets(request);
                case "/game/playsets/add":
                    return AddModsToPlayset(request);
                case "/game/playsets/set":
                    return ActivatePlayset(request);
                case "/game/saves":
                    return ListGameSaves();
                case "/game/themes":
                    return ListThemes();
                case "/game/new":
                    return NewGame(request);
                case "/game/quit":
                    return QuitGame(request);
                case "/game/load":
                    return LoadGameSave(request);
                case "/city/tiles":
                    return GetTilesInfo();
                case "/districts":
                    return GetDistricts();
                case "/build/district":
                    return CreateDistrict(request);
                case "/district/policies":
                    return GetDistrictPolicies(request);
                case "/district/policies/set":
                    return SetDistrictPolicy(request);
                case "/city/zoning/cells":
                    return GetZoneCells(request);
                case "/city/mapdata":
                    return GetMapData();
                case "/infoviews":
                    return ListInfoviews();
                case "/screenshot":
                    return Screenshot(request);
                case "/transit/stops":
                    return ListTransitStops(request);
                case "/transit/stops/place":
                    return PlaceTransitStop(request);
                case "/transit/lines":
                    return ListTransitLines(request);
                case "/transit/lines/create":
                    return CreateTransitLine(request);
                case "/transit/lines/delete":
                    return DeleteTransitLine(request);
                case "/city/tiles/list":
                    return ListMapTiles(request);
                case "/city/tiles/buy":
                    return BuyMapTiles(request);
                case "/city/traffic":
                    return CityTraffic(request);
                case "/city/vehicles":
                    return VehicleCensus(request);
                case "/city/road-graph":
                    return RoadGraph(request);
                case "/build/road/replace":
                    return ReplaceRoad(request);
                case "/build/net/replace":
                    return ReplaceNet(request);
                case "/build/road/connect":
                    return ConnectRoad(request);
                case "/build/place/shoreline":
                    return PlaceShoreline(request);
                case "/build/place/roadside":
                    return PlaceRoadside(request);
                case "/city/buildings/near":
                    return BuildingsNear(request);
                case "/prefabs/info":
                    return PrefabInfo(request);
                case "/transit/lines/policies":
                    return ListLinePolicies(request);
                case "/transit/lines/policies/set":
                    return SetLinePolicy(request);
                case "/transit/lines/vehicles":
                    return ListLineVehicles(request);
                case "/transit/lines/vehicles/set":
                    return SetLineVehicles(request);
                case "/transit/routes/create":
                    return CreateRoute(request);
                case "/city/production":
                    return GetProduction(request);
                case "/city/resources":
                    return GetNaturalResources(request);
                case "/build/specialized-area/list":
                    return ListSpecializedAreas(request);
                case "/build/specialized-area":
                    return PlaceSpecializedArea(request);
                    case "/build/grid":
                        return BuildGrid(request);
                    case "/build/grid/status":
                        return GridStatus(request);
                    case "/build/grid/cancel":
                        return GridCancel(request);
                    case "/build/tools/status":
                        return ToolStatus(request);
                        case "/build/district/reshape":
                            return ReshapeDistrict(request);
                        case "/build/district/rename":
                            return RenameDistrict(request);
                        case "/build/district/delete":
                            return DeleteDistrict(request);
                        case "/districts/detail":
                            return DistrictDetail(request);
                default:
                    return BridgeResponse.Error(404,
                        $"unknown endpoint: {request.Path}; available: /ping /state /city/overview /city/demand " +
                        "/city/budget /city/services /city/labor /city/statistics /city/taxes /city/taxes/set " +
                        "/city/policies /city/policies/set /city/service-budgets /city/service-budgets/set " +
                        "/prefabs /build/place /build/demolish /city/buildings /sim/control /screenshot");
            }
        }

        private BridgeResponse GetState()
        {
            GameManager manager = GameManager.instance;
            bool inGame = manager != null && manager.gameMode == GameMode.Game;

            object simulation = null;
            string cityName = null;
            if (inGame)
            {
                SimulationSystem sim = World.GetOrCreateSystemManaged<SimulationSystem>();
                TimeSystem time = World.GetOrCreateSystemManaged<TimeSystem>();
                cityName = World.GetOrCreateSystemManaged<CityConfigurationSystem>().cityName;
                simulation = new
                {
                    paused = sim.selectedSpeed <= 0f,
                    selectedSpeed = sim.selectedSpeed,
                    effectiveSpeed = sim.smoothSpeed,
                    frameIndex = sim.frameIndex,
                    gameDateTime = SafeGameDateTime(time),
                    // "popup" = a blocking dialog holds speed at 0 (see /ui/popups), "unfocused" = window lost focus
                    forcedPause = ForcedPauseReason(),
                };
            }

            return BridgeResponse.Json(new
            {
                gameMode = manager != null ? manager.gameMode.ToString() : "Unknown",
                isLoading = manager != null && manager.isGameLoading,
                cityLoaded = inGame,
                cityName,
                simulation,
            });
        }

        private BridgeResponse GetCityOverview()
        {
            if (!TryGetCity(out Entity city, out BridgeResponse error))
            {
                return error;
            }

            CitySystem citySystem = World.GetOrCreateSystemManaged<CitySystem>();
            TimeSystem time = World.GetOrCreateSystemManaged<TimeSystem>();
            SimulationSystem sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            string cityName = World.GetOrCreateSystemManaged<CityConfigurationSystem>().cityName;

            Population population = EntityManager.HasComponent<Population>(city)
                ? EntityManager.GetComponentData<Population>(city)
                : default;

            return BridgeResponse.Json(new
            {
                cityName,
                population = population.m_Population,
                populationWithMoveIn = population.m_PopulationWithMoveIn,
                averageHappiness = population.m_AverageHappiness,
                averageHealth = population.m_AverageHealth,
                money = citySystem.moneyAmount,
                xp = citySystem.XP,
                gameYear = time.year,
                gameDateTime = SafeGameDateTime(time),
                simulationPaused = sim.selectedSpeed <= 0f,
                simulationSpeed = sim.selectedSpeed,
            });
        }

        private BridgeResponse GetDemand()
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }

            ResidentialDemandSystem residential = World.GetOrCreateSystemManaged<ResidentialDemandSystem>();
            CommercialDemandSystem commercial = World.GetOrCreateSystemManaged<CommercialDemandSystem>();
            IndustrialDemandSystem industrial = World.GetOrCreateSystemManaged<IndustrialDemandSystem>();

            JobHandle deps;
            Dictionary<string, int> lowFactors = ReadFactors(residential.GetLowDensityDemandFactors(out deps), deps);
            Dictionary<string, int> mediumFactors = ReadFactors(residential.GetMediumDensityDemandFactors(out deps), deps);
            Dictionary<string, int> highFactors = ReadFactors(residential.GetHighDensityDemandFactors(out deps), deps);
            Dictionary<string, int> commercialFactors = ReadFactors(commercial.GetDemandFactors(out deps), deps);
            Dictionary<string, int> industrialFactors = ReadFactors(industrial.GetIndustrialDemandFactors(out deps), deps);
            Dictionary<string, int> officeFactors = ReadFactors(industrial.GetOfficeDemandFactors(out deps), deps);

            return BridgeResponse.Json(new
            {
                note = "buildingDemand uses the game's internal 0-255 scale; companyDemand counters can exceed 255; " +
                       "factors are raw signed contributions (positive pushes demand up, negative down). " +
                       "Values only refresh while the simulation is running (unpause briefly for fresh numbers).",
                residential = new
                {
                    householdDemand = residential.householdDemand,
                    buildingDemand = new
                    {
                        lowDensity = residential.buildingDemand.x,
                        mediumDensity = residential.buildingDemand.y,
                        highDensity = residential.buildingDemand.z,
                    },
                    factors = new
                    {
                        lowDensity = lowFactors,
                        mediumDensity = mediumFactors,
                        highDensity = highFactors,
                    },
                },
                commercial = new
                {
                    companyDemand = commercial.companyDemand,
                    buildingDemand = commercial.buildingDemand,
                    factors = commercialFactors,
                },
                industrial = new
                {
                    companyDemand = industrial.industrialCompanyDemand,
                    buildingDemand = industrial.industrialBuildingDemand,
                    factors = industrialFactors,
                },
                office = new
                {
                    companyDemand = industrial.officeCompanyDemand,
                    buildingDemand = industrial.officeBuildingDemand,
                    factors = officeFactors,
                },
                storage = new
                {
                    companyDemand = industrial.storageCompanyDemand,
                    buildingDemand = industrial.storageBuildingDemand,
                },
            });
        }

        private BridgeResponse SimControl(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }

            SimulationSystem sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            bool changed = false;

            if (request.TryGetFloat("speed", out float speed))
            {
                sim.selectedSpeed = Mathf.Clamp(speed, 0f, 8f);
                changed = true;
            }
            if (request.TryGetBool("paused", out bool paused))
            {
                if (paused)
                {
                    sim.selectedSpeed = 0f;
                }
                else if (sim.selectedSpeed <= 0f)
                {
                    sim.selectedSpeed = 1f;
                }
                changed = true;
            }

            if (!changed)
            {
                return BridgeResponse.Error(400, "provide ?speed=0..8 and/or ?paused=true|false");
            }

            // Pausing by hand ends a timed run; otherwise its target frame would
            // pause the game again some time after it is resumed.
            bool timedRunCancelled = sim.selectedSpeed <= 0f && m_System.AutoPauseTargetFrame != 0;
            if (timedRunCancelled)
            {
                m_System.SetAutoPause(0);
            }

            return BridgeResponse.Json(new
            {
                paused = sim.selectedSpeed <= 0f,
                selectedSpeed = sim.selectedSpeed,
                timedRunCancelled,
            });
        }

        /// <summary>
        /// Returns null: the ScreenshotRunner coroutine completes the request
        /// itself at end-of-frame (the back buffer is unreadable mid-update).
        /// </summary>
        private BridgeResponse Screenshot(BridgeRequest request)
        {
            request.TryGetBool("clean", out bool clean);
            bool hasView = request.Query.TryGetValue("view", out string view);
            if (clean || hasView)
            {
                if (!TryResolveView(view, out Game.Prefabs.InfoviewPrefab prefab, out BridgeResponse viewError))
                {
                    return viewError;
                }
                Game.Tools.ToolSystem tools = World.GetExistingSystemManaged<Game.Tools.ToolSystem>();
                ScreenshotRunner.Ensure().CaptureClean(request, tools, prefab);
                return null;
            }
            ScreenshotRunner.Ensure().Capture(request);
            return null;
        }

        private bool TryGetCity(out Entity city, out BridgeResponse error)
        {
            city = Entity.Null;
            error = null;

            GameManager manager = GameManager.instance;
            if (manager == null || manager.gameMode != GameMode.Game)
            {
                error = BridgeResponse.Error(409, "no city loaded (in main menu or editor); load a save first");
                return false;
            }

            city = World.GetOrCreateSystemManaged<CitySystem>().City;
            if (city == Entity.Null)
            {
                error = BridgeResponse.Error(409, "city entity not initialized yet, try again shortly");
                return false;
            }
            return true;
        }

        private static string SafeGameDateTime(TimeSystem time)
        {
            try
            {
                return time.GetCurrentDateTime().ToString("yyyy-MM-dd HH:mm");
            }
            catch
            {
                return null;
            }
        }

        private static Dictionary<string, int> ReadFactors(NativeArray<int> factors, JobHandle deps)
        {
            deps.Complete();
            var result = new Dictionary<string, int>();
            if (!factors.IsCreated)
            {
                return result;
            }
            int count = Math.Min(factors.Length, (int)DemandFactor.Count);
            for (int i = 0; i < count; i++)
            {
                if (factors[i] != 0)
                {
                    result[((DemandFactor)i).ToString()] = factors[i];
                }
            }
            return result;
        }
    }
}
