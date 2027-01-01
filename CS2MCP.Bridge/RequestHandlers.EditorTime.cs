using System;
using Game.Simulation;

namespace CS2MCP
{
    /// <summary>
    /// Time of day in the editor or a city, set the way the editor's bottom bar does it:
    /// an override of PlanetarySystem that only changes the lighting. The clock of a city
    /// runs on as before. It is not saved and ends with the reset or the session.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private BridgeResponse GetEditorTime()
        {
            return TryGetCityOrEditor(out _, out BridgeResponse error)
                ? DescribeEditorTime(World.GetOrCreateSystemManaged<PlanetarySystem>())
                : error;
        }

        private BridgeResponse SetEditorTime(BridgeRequest request)
        {
            if (!TryGetCityOrEditor(out _, out BridgeResponse error))
            {
                return error;
            }
            PlanetarySystem planetary = World.GetOrCreateSystemManaged<PlanetarySystem>();
            request.TryGetBool("reset", out bool reset);
            bool hasHour = request.Query.ContainsKey("hour");
            if (reset == hasHour)
            {
                return BridgeResponse.Error(400, "provide either hour=<0 to below 24, e.g. 18.5> or reset=true");
            }
            if (reset)
            {
                planetary.overrideTime = false;
                return BridgeResponse.Json(new { overridden = false, note = "the real clock applies again from the next frame" });
            }
            // Written so that NaN is refused too.
            if (!request.TryGetFloat("hour", out float hour) || !(hour >= 0f && hour < 24f))
            {
                return BridgeResponse.Error(400, "hour must be a number from 0 to below 24, e.g. 18.5 for 18:30");
            }
            planetary.overrideTime = true;
            planetary.normalizedTime = hour / 24f;
            return DescribeEditorTime(planetary);
        }

        private static BridgeResponse DescribeEditorTime(PlanetarySystem planetary)
        {
            // Rounded, because 14:00 can be stored as 13:59:59.99.
            int minutes = (int)Math.Round(planetary.time * 60f) % (24 * 60);
            return BridgeResponse.Json(new
            {
                time = $"{minutes / 60:00}:{minutes % 60:00}",
                hour = Math.Round(minutes / 60.0, 3),
                overridden = planetary.overrideTime,
                note = "lighting only; the clock of a city does not change and nothing is saved",
            });
        }
    }
}
