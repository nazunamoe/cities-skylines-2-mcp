import type { ToolAnnotations } from "@modelcontextprotocol/sdk/types.js";

/**
 * What each tool can do to the player's game, files and mods, so that MCP
 * clients can ask before the risky ones. Every tool must be in one list.
 */

/** Only reads. */
const READ_ONLY = `
  ping game_state city_overview demand screenshot budget city_services labor statistics get_taxes policies
  service_budgets find_prefabs check_import import_status get_asset_properties get_asset_subobjects get_asset_paths get_asset_text plan_asset_path
  paradox_mods_info publish_status list_buildings list_zones list_roads get_camera terrain gridmap zoning
  notifications inspect get_loan get_fees list_objects list_mods list_playsets list_saves list_maps tiles_info list_districts
  district_policies list_transit_stops production resources list_transit_lines list_map_tiles traffic vehicles
  road_graph prefab_info buildings_near line_policies line_vehicles popups wait_simulation grid_status
  district_detail tool_status
`;

/** Adds something, or changes a setting that can be set back. */
const CHANGES = `
  set_simulation run_simulation set_tax resource_tax set_policy set_service_budget set_fee set_loan
  set_district_policy set_line_policy set_line_vehicles set_camera editor_time dismiss_popups set_popups
  place_building editor_place_asset build_road connect_road build_grid cancel_grid upgrade_road
  set_junction_control place_roadside place_shoreline create_district rename_district place_transit_stop
  create_transit_line create_route build_asset_package launch_game activate_playset add_mods_to_playset
`;

/** Removes or overwrites something, drops unsaved progress, or cannot simply be taken back. */
const DESTRUCTIVE = `
  demolish zone_area replace_road replace_net specialized_area reshape_district delete_district
  delete_transit_line buy_map_tiles save_game new_game load_save quit_game import_asset deploy_asset deploy_assets set_asset_properties
  set_asset_subobjects set_asset_path set_asset_text set_asset_icon upload_assets set_mod_visibility set_mod_title
`;

/** Talks to Paradox Mods, not only to the game on this computer. */
const ONLINE = "paradox_mods_info upload_assets set_mod_visibility set_mod_title activate_playset add_mods_to_playset";

const names = (list: string) => list.trim().split(/\s+/).map((name) => `cs2_${name}`);
const online = new Set(names(ONLINE));
const annotations = new Map<string, ToolAnnotations>();
for (const [list, hints] of [
  [READ_ONLY, { readOnlyHint: true }],
  [CHANGES, { readOnlyHint: false, destructiveHint: false }],
  [DESTRUCTIVE, { readOnlyHint: false, destructiveHint: true }],
] as const) {
  for (const name of names(list)) {
    if (annotations.has(name)) throw new Error(`${name} is in two lists of tool-annotations.ts`);
    annotations.set(name, { ...hints, openWorldHint: online.has(name) });
  }
}

export function annotationsFor(name: string): ToolAnnotations {
  const found = annotations.get(name);
  if (!found) throw new Error(`${name} is missing in tool-annotations.ts`);
  return found;
}
